#requires -Version 7.0
<#
.SYNOPSIS
    Fairies 本地预审 GUI 启动器（pwsh7）。默认启动正式版 Avalonia GUI。

.DESCRIPTION
    默认启动 TEST/fairies-local/gui-avalonia/FairiesLocalGui.Avalonia.csproj（正式 GUI，MIT）。
    加 -Wpf 则启动旧版 WPF GUI（TEST/fairies-local/gui/FairiesLocalGui.csproj）。

.PARAMETER Smoke
    给应用传 --smoke：加载后约 1.5 秒自动关闭，用于无头/冒烟验证。

.PARAMETER Wpf
    启动旧版 WPF GUI（默认是 Avalonia）。

.PARAMETER Exe
    直接启动已发布的 Avalonia EXE（不经过 dotnet run）。先用 build-gui-exe.ps1 构建。

.EXAMPLE
    ./run-gui.ps1

.EXAMPLE
    ./run-gui.ps1 -Smoke

.EXAMPLE
    ./run-gui.ps1 -Exe

.EXAMPLE
    ./run-gui.ps1 -Wpf -Smoke
#>
[CmdletBinding()]
param(
    [switch]$Smoke,
    [switch]$Wpf,
    [switch]$Exe
)

$ErrorActionPreference = 'Stop'

if ($Exe) {
    $candidates = @(
        (Join-Path $PSScriptRoot 'gui-avalonia\bin\Release\net11.0\win-x64\FairiesLocalGui.Avalonia.exe'),
        (Join-Path $PSScriptRoot 'gui-avalonia\bin\Release\net11.0\FairiesLocalGui.Avalonia.exe'),
        (Join-Path $PSScriptRoot 'gui-avalonia\bin\Debug\net11.0\FairiesLocalGui.Avalonia.exe')
    )
    $exePath = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (-not $exePath) {
        throw "找不到 Avalonia EXE，请先运行：pwsh -File TEST\fairies-local\build-gui-exe.ps1"
    }

    $exeArgs = @()
    if ($Smoke) {
        $exeArgs += '--smoke'
    }

    Write-Host "[run-gui] Avalonia（正式） → $exePath $($exeArgs -join ' ')"
    $psi = [System.Diagnostics.ProcessStartInfo]::new()
    $psi.FileName = $exePath
    $psi.UseShellExecute = $false
    foreach ($arg in $exeArgs) {
        [void]$psi.ArgumentList.Add($arg)
    }
    $proc = [System.Diagnostics.Process]::Start($psi)
    $proc.WaitForExit()
    exit $proc.ExitCode
}

if ($Wpf) {
    $project = Join-Path $PSScriptRoot 'gui\FairiesLocalGui.csproj'
    $label = 'WPF（旧版）'
} else {
    $project = Join-Path $PSScriptRoot 'gui-avalonia\FairiesLocalGui.Avalonia.csproj'
    $label = 'Avalonia（正式）'
}

if (-not (Test-Path -LiteralPath $project)) {
    throw "找不到项目文件：$project"
}

$dotnetArgs = @('run', '--project', $project)
if ($Smoke) {
    $dotnetArgs += @('--', '--smoke')
}

Write-Host "[run-gui] $label → dotnet $($dotnetArgs -join ' ')"
& dotnet @dotnetArgs
exit $LASTEXITCODE