# ==============================================================================
# LucDock 一键零依赖编译脚本（Windows .NET Framework 4.x csc.exe / C# 5）
# ==============================================================================
param(
    [string]$OutFile = "LucDock.exe",
    [switch]$NoWarnAsError
)

$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path

$csc   = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$wpf   = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF'
$fx    = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$wmDir = 'C:\Windows\System32\WinMetadata'

if (-not (Test-Path -LiteralPath $csc)) {
    throw "未找到 .NET Framework 4.x 编译器: $csc"
}

$cs = Get-ChildItem -LiteralPath $here -Filter '*.cs' -File | Sort-Object Name | ForEach-Object { $_.FullName }
if ($cs.Count -eq 0) {
    throw "当前目录未找到任何 .cs 源文件: $here"
}

$outPath = if ([System.IO.Path]::IsPathRooted($OutFile)) { $OutFile } else { Join-Path $here $OutFile }

$cscArgs = @(
    '/nologo',
    '/target:winexe',
    '/platform:x64',
    '/optimize+',
    '/warn:4',
    "/out:$outPath",
    "/r:$wpf\PresentationCore.dll",
    "/r:$wpf\PresentationFramework.dll",
    "/r:$wpf\WindowsBase.dll",
    "/r:$wpf\UIAutomationClient.dll",
    "/r:$wpf\UIAutomationTypes.dll",
    '/r:System.Xaml.dll',
    '/r:System.Drawing.dll',
    '/r:System.Windows.Forms.dll',
    '/r:System.Web.Extensions.dll',
    '/r:System.Core.dll',
    '/r:System.Net.Http.dll',
    '/r:System.Runtime.Serialization.dll',
    '/r:Microsoft.CSharp.dll',
    "/r:$wmDir\Windows.Foundation.winmd",
    "/r:$wmDir\Windows.Media.winmd",
    "/r:$wmDir\Windows.Storage.winmd",
    "/r:$fx\System.Runtime.dll",
    "/r:$fx\System.Runtime.WindowsRuntime.dll",
    "/r:$fx\System.Runtime.InteropServices.WindowsRuntime.dll"
)
if (-not $NoWarnAsError) {
    $cscArgs += '/warnaserror'
}
$cscArgs += $cs

Write-Host "正在编译 $($cs.Count) 个 C# 源文件 -> $outPath ..." -ForegroundColor Cyan
& $csc @cscArgs

if ($LASTEXITCODE -ne 0) {
    throw "csc.exe 编译失败（退出码 $LASTEXITCODE）"
}

Write-Host "编译成功: $outPath" -ForegroundColor Green
