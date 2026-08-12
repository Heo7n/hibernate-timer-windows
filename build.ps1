$ErrorActionPreference = 'Stop'

$root = $PSScriptRoot
$sourceDirectory = Join-Path $root 'src'
$assetDirectory = Join-Path $root 'assets'
$outputDirectory = Join-Path $root 'dist'
$outputFile = Join-Path $outputDirectory 'HibernateTimer-Windows-v1.1.0.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'

if (-not (Test-Path -LiteralPath $compiler)) {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
if (-not (Test-Path -LiteralPath $compiler)) {
    throw '未找到 Windows 内置的 .NET Framework C# 编译器。'
}
$frameworkDirectory = Split-Path -Parent $compiler
$wpfDirectory = Join-Path $frameworkDirectory 'WPF'

New-Item -ItemType Directory -Force -Path $outputDirectory | Out-Null

& $compiler /nologo /target:winexe /platform:anycpu /optimize+ /utf8output /codepage:65001 `
    "/win32icon:$assetDirectory\hibernate-timer.ico" `
    "/win32manifest:$sourceDirectory\app.manifest" `
    "/reference:$frameworkDirectory\System.dll" `
    "/reference:$frameworkDirectory\System.Core.dll" `
    "/reference:$frameworkDirectory\Microsoft.CSharp.dll" `
    "/reference:$wpfDirectory\WindowsBase.dll" `
    "/reference:$wpfDirectory\PresentationCore.dll" `
    "/reference:$wpfDirectory\PresentationFramework.dll" `
    "/reference:$frameworkDirectory\System.Xaml.dll" `
    "/resource:$sourceDirectory\MainWindow.xaml,HibernateTimer.MainWindow.xaml" `
    "/resource:$assetDirectory\hibernate-timer.ico,HibernateTimer.Icon" `
    "/out:$outputFile" `
    "$sourceDirectory\App.cs" `
    "$sourceDirectory\Models.cs" `
    "$sourceDirectory\SchedulerManager.cs" `
    "$sourceDirectory\MainWindow.cs"

if ($LASTEXITCODE -ne 0) { throw "编译失败，退出码：$LASTEXITCODE" }

$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $outputFile).Hash
Write-Host "已生成：$outputFile"
Write-Host "SHA256：$hash"
