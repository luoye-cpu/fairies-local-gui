#requires -Version 7.0
<#
.SYNOPSIS
    Fairies 本地预审一键驱动（pwsh7）。

.DESCRIPTION
    从本地 git 分支/工作区、或从 Forgejo 拉取某个「自己的 PR」，生成
    pr_review_wrapper.py 的 stdin JSON，并（可选）调用 LLM 审查，把 verdict JSON
    落盘、stderr 落日志。默认只在本地生成请求，配合 -DryRun 可完全不调用模型。

    -ListPrs 时只列出指定作者的 PR 列表（不审查、不调模型），输出 JSON 文件路径。

.EXAMPLE
    ./run-local-review.ps1 -Repo <path-to-ffmpeg> -Base master -Head feature -DryRun

.EXAMPLE
    # 列出自己的 open PR（不需要 -Repo）
    ./run-local-review.ps1 -ListPrs -Author <your-login> -State open

.EXAMPLE
    # 审查自己的 PR（-Repo 仅作为源码上下文）
    ./run-local-review.ps1 -Pr <pr-number> -Repo <path-to-ffmpeg> -DryRun

.EXAMPLE
    $env:OPENAI_API_KEY = '...'
    ./run-local-review.ps1 -Repo <path-to-ffmpeg> -Base master -Head feature -Model openai:<model-id>
#>
[CmdletBinding()]
param(
    [string]$Repo,
    [string]$Base = 'master',
    [string]$Head = 'HEAD',
    [switch]$Worktree,
    [int]$Pr,
    [string]$Author = '',
    [string]$ForgeRepo = 'FFmpeg/FFmpeg',
    [ValidateSet('open', 'all', 'closed')]
    [string]$State = 'open',
    [switch]$ListPrs,
    [string]$Model = '',
    [string]$OutDir = 't\fairies-local\reviews',
    [switch]$DryRun,
    [string]$ProjectFactsFile
)

$ErrorActionPreference = 'Stop'

$WorkspaceRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$LocalDir = $PSScriptRoot

function Write-Step([string]$Message) { Write-Host "[fairies-local] $Message" }

# 0) 参数校验
if ($Pr -and $ListPrs) { throw '-Pr 与 -ListPrs 不能同时使用。' }
if (($ListPrs -or $Pr) -and [string]::IsNullOrWhiteSpace($Author)) {
    throw '请用 -Author 指定你的 Forgejo 用户名。'
}
if (-not $ListPrs -and -not $DryRun -and [string]::IsNullOrWhiteSpace($Model)) {
    throw '请用 -Model 指定模型（如 openai:<model-id>）。'
}
if (-not $ListPrs -and -not $Repo) {
    throw '非 -ListPrs 模式必须提供 -Repo（本地 FFmpeg clone，供生成 request 与源码上下文）。'
}

# 1) 仓库路径校验（-ListPrs 不需要）
$repoPath = $null
if ($Repo) {
    if (-not (Test-Path -LiteralPath $Repo)) { throw "仓库路径不存在：$Repo" }
    $repoPath = (Resolve-Path -LiteralPath $Repo).Path
}

# 2) 把 Git 的 cmd 目录加入 PATH（本机 git 默认不在 PATH）
$gitCmd = 'C:\Program Files\Git\cmd'
if (Test-Path -LiteralPath $gitCmd) {
    $segments = $env:Path -split ';'
    if ($segments -notcontains $gitCmd) { $env:Path = "$gitCmd;$env:Path" }
}

# 3) 确保 venv 存在（t\fairies-local\venv），并装好 openai 及其无依赖 wheel
$venvPath = Join-Path $WorkspaceRoot 't\fairies-local\venv'
$venvPython = Join-Path $venvPath 'Scripts\python.exe'
if (-not (Test-Path -LiteralPath $venvPython)) {
    Write-Step "创建 venv：$venvPath"
    $sysPython = (Get-Command python -ErrorAction SilentlyContinue).Source
    if (-not $sysPython) { throw '找不到系统 Python（python 不在 PATH）；请先安装 Python 3.12。' }
    & $sysPython -m venv $venvPath
    if ($LASTEXITCODE -ne 0) { throw "venv 创建失败（exit $LASTEXITCODE）" }

    $cfg = Join-Path $venvPath 'pyvenv.cfg'
    if (Test-Path -LiteralPath $cfg) {
        (Get-Content -LiteralPath $cfg) `
            -replace '^\s*include-system-site-packages.*$', 'include-system-site-packages = true' `
            | Set-Content -LiteralPath $cfg
    }

    $wheelDir = Join-Path $WorkspaceRoot '_scratch\fairies-wheels'
    if (Test-Path -LiteralPath $wheelDir) {
        $wheels = @(Get-ChildItem -LiteralPath $wheelDir -Filter *.whl -ErrorAction SilentlyContinue |
            ForEach-Object { $_.FullName })
        if ($wheels.Count -gt 0) {
            Write-Step "安装 wheel（$($wheels.Count) 个，来源 $wheelDir）"
            & $venvPython -m pip install --no-index --no-deps --disable-pip-version-check --quiet @wheels
            if ($LASTEXITCODE -ne 0) { throw "pip 安装 wheel 失败（exit $LASTEXITCODE）" }
        }
    } else {
        Write-Warning "未找到 wheel 目录 $wheelDir；请手动安装 openai/distro/jiter/sniffio。"
    }
}

# 4) 输出目录
if ([System.IO.Path]::IsPathRooted($OutDir)) { $outDirPath = $OutDir }
else { $outDirPath = Join-Path $WorkspaceRoot $OutDir }
New-Item -ItemType Directory -Force -Path $outDirPath | Out-Null

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$localPr = Join-Path $LocalDir 'local_pr_review.py'

# 4a) 列表模式：只列自己的 PR，不审查、不调模型
if ($ListPrs) {
    $listPath = Join-Path $outDirPath "prs-$stamp.json"
    $listArgs = @(
        $localPr, '--list-prs',
        '--author', $Author,
        '--forge-repo', $ForgeRepo,
        '--state', $State,
        '--output', $listPath
    )
    Write-Step "列出 PR（author=$Author, state=$State）→ $listPath"
    & $venvPython @listArgs
    if ($LASTEXITCODE -ne 0) { throw "local_pr_review.py --list-prs 失败（exit $LASTEXITCODE）" }
    Write-Output $listPath
    exit 0
}

# 4b) 生成 request JSON（本地模式 / PR 模式共用 -repo）
$requestPath = Join-Path $outDirPath "request-$stamp.json"
$genArgs = @($localPr, '--repo', $repoPath, '--output', $requestPath)
if ($Pr) {
    $genArgs += @('--pr', $Pr, '--author', $Author, '--forge-repo', $ForgeRepo)
} else {
    $genArgs += @('--base', $Base, '--head', $Head)
    if ($Worktree) { $genArgs += '--worktree' }
}

Write-Step "生成 request JSON：$requestPath"
& $venvPython @genArgs
if ($LASTEXITCODE -ne 0) { throw "local_pr_review.py 失败（exit $LASTEXITCODE）" }

if ($DryRun) {
    Write-Step 'DryRun：已生成 request JSON，未调用模型。'
    Write-Output $requestPath
    exit 0
}

# 5) 调用本地入口（stdin=request，stdout=verdict，stderr=日志）
$entryPy = Join-Path $LocalDir 'local_review_entry.py'
$entryArgs = @($entryPy, '--repo-root', $repoPath, '--model', $Model)
if ($ProjectFactsFile) {
    if (-not (Test-Path -LiteralPath $ProjectFactsFile)) { throw "project facts 文件不存在：$ProjectFactsFile" }
    $entryArgs += @('--project-facts-file', (Resolve-Path -LiteralPath $ProjectFactsFile).Path)
}

$verdictPath = Join-Path $outDirPath "verdict-$stamp.json"
$logPath = Join-Path $outDirPath "review-$stamp.log"

Write-Step "调用审查（model=$Model）"
Get-Content -LiteralPath $requestPath -Raw -Encoding utf8 |
    & $venvPython @entryArgs 1> $verdictPath 2> $logPath
$code = $LASTEXITCODE
Write-Step "退出码：$code（verdict：$verdictPath，日志：$logPath）"
exit $code