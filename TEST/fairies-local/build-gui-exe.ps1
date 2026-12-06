#requires -Version 7.0
<#
.SYNOPSIS
    构建 Fairies 本地预审 Avalonia GUI 的 EXE（Release / win-x64）。

.DESCRIPTION
    默认构建“自包含文件夹”版本：生成 FairiesLocalGui.Avalonia.exe 及同目录依赖，目标机器无需安装 .NET 11。
    加 -FrameworkDependent 构建框架依赖版本（体积小，但目标机器需装 .NET 11 运行时）；加 -SingleFile 生成单文件（体积较大）。
    默认输出：TEST/fairies-local/gui-avalonia/bin/Release/net11.0/win-x64/

.PARAMETER SelfContained
    自包含发布（默认行为，保留此开关用于显式指定）。

.PARAMETER FrameworkDependent
    框架依赖发布（需要目标机器安装 .NET 11 运行时）。

.PARAMETER SingleFile
    单文件发布（隐含自包含），生成一个 EXE；需可写的 DOTNET_BUNDLE_EXTRACT_BASE_DIR。

.PARAMETER PublishDir
    自定义输出目录；默认 gui-avalonia/bin/Release/net11.0/win-x64。

.EXAMPLE
    ./build-gui-exe.ps1

.EXAMPLE
    ./build-gui-exe.ps1 -FrameworkDependent

.EXAMPLE
    ./build-gui-exe.ps1 -SingleFile -PublishDir "C:\Temp\FairiesGui"
#>
[CmdletBinding()]
param(
    [switch]$SelfContained,
    [switch]$FrameworkDependent,
    [switch]$SingleFile,
    [string]$PublishDir
)

$ErrorActionPreference = 'Stop'

$project = Join-Path $PSScriptRoot 'gui-avalonia\FairiesLocalGui.Avalonia.csproj'
if (-not (Test-Path -LiteralPath $project)) {
    throw "找不到项目文件：$project"
}

if (-not $PublishDir) {
    $PublishDir = Join-Path $PSScriptRoot 'gui-avalonia\bin\Release\net11.0\win-x64'
}

$self = if ($FrameworkDependent -and -not $SelfContained -and -not $SingleFile) { 'false' } else { 'true' }
$single = if ($SingleFile) { 'true' } else { 'false' }
$singleProp = "-p:PublishSingleFile=$single"

$publishArgs = @(
    'publish', $project,
    '-c', 'Release',
    '-r', 'win-x64',
    '--self-contained', $self,
    $singleProp,
    '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-o', $PublishDir
)

Write-Host "[build-gui-exe] dotnet $($publishArgs -join ' ')"
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

$exe = Join-Path $PublishDir 'FairiesLocalGui.Avalonia.exe'
if (-not (Test-Path -LiteralPath $exe)) {
    throw "发布完成但未找到 EXE：$exe"
}

$sizeMb = [math]::Round((Get-Item -LiteralPath $exe).Length / 1MB, 2)
Write-Host "[build-gui-exe] 完成：$exe（$sizeMb MB，self-contained=$self，single-file=$single）"
Write-Host "[build-gui-exe] 双击 EXE 即可启动；也可用：pwsh -File TEST\fairies-local\run-gui.ps1 -Exe"