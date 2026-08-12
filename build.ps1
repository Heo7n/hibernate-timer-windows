$ErrorActionPreference = 'Stop'

$root = $PSScriptRoot
$sourceDirectory = Join-Path $root 'src'
$assetDirectory = Join-Path $root 'assets'
$outputDirectory = Join-Path $root 'dist'
$outputFile = Join-Path $outputDirectory '定时休眠.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'

if (-not (Test-Path -LiteralPath $compiler)) {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
if (-not (Test-Path -LiteralPath $compiler)) {
    throw '未找到 Windows 内置的 .NET Framework C# 编译器。'
}

New-Item -ItemType Directory -Force -Path $outputDirectory | Out-Null

& $compiler /nologo /target:winexe /platform:anycpu /optimize+ `
    "/win32icon:$assetDirectory\hibernate-timer.ico" `
    /reference:System.Windows.Forms.dll `
    "/resource:$sourceDirectory\HibernateTimer.ps1,HibernateTimer.Script" `
    "/resource:$assetDirectory\hibernate-timer.ico,HibernateTimer.Icon" `
    "/out:$outputFile" `
    "$sourceDirectory\PortableLauncher.cs"

if ($LASTEXITCODE -ne 0) { throw "编译失败，退出码：$LASTEXITCODE" }

$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $outputFile).Hash
Write-Host "已生成：$outputFile"
Write-Host "SHA256：$hash"
