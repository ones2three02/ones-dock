# ==============================================================================
# LucDock PowerShell 运维脚本自动化回归测试（Windows CI / 本地沙箱）
# ==============================================================================
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem

$repoRoot = Split-Path -Parent $PSScriptRoot
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$tmpRoot = Join-Path $env:TEMP ("LucDock_ScriptReg_" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $tmpRoot -Force | Out-Null

function Assert-True([bool]$cond, [string]$msg) {
    if (-not $cond) { throw "ASSERTION FAILED: $msg" }
    Write-Host "[PASS] $msg" -ForegroundColor Green
}

function Build-TestExe([string]$csCode, [string]$outExe) {
    $src = [System.IO.Path]::ChangeExtension($outExe, ".cs")
    [System.IO.File]::WriteAllText($src, $csCode, (New-Object System.Text.UTF8Encoding($false)))
    & $csc /nologo /target:winexe /platform:x64 /out:$outExe $src
    if ($LASTEXITCODE -ne 0) { throw "Failed to compile mock exe: $outExe" }
}

try {
    # --------------------------------------------------------------------------
    # Test 1: PortableSetup.ps1 互斥参数 (-ReapplyOnly + -ResetConfig) 必须拒绝且不删原配置
    # --------------------------------------------------------------------------
    $t1Dir = Join-Path $tmpRoot "t1_mutex"
    New-Item -ItemType Directory -Path $t1Dir -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $repoRoot "PortableSetup.ps1") -Destination $t1Dir
    [System.IO.File]::WriteAllText((Join-Path $t1Dir "LucDock.exe"), "stub")
    [System.IO.File]::WriteAllText((Join-Path $t1Dir "prefs.json"), '{"Language":"en"}')
    [System.IO.File]::WriteAllText((Join-Path $t1Dir "apps.json"), '{"Dock":[],"Apps":[]}')

    $p1 = Start-Process -FilePath "powershell.exe" -ArgumentList @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", (Join-Path $t1Dir "PortableSetup.ps1"), "-NoPrompt", "-ReapplyOnly", "-ResetConfig") -PassThru -Wait -WindowStyle Hidden
    Assert-True ($p1.ExitCode -ne 0) "PortableSetup rejects mutually exclusive -ReapplyOnly -ResetConfig (exit=$($p1.ExitCode))"
    Assert-True (Test-Path -LiteralPath (Join-Path $t1Dir "prefs.json")) "Mutually exclusive rejection preserves prefs.json"
    Assert-True (Test-Path -LiteralPath (Join-Path $t1Dir "apps.json")) "Mutually exclusive rejection preserves apps.json"

    # --------------------------------------------------------------------------
    # Test 2: ApplyPatch.ps1 必须拒绝纯源码压缩包（不含 LucDock.exe）
    # --------------------------------------------------------------------------
    $t2Target = Join-Path $tmpRoot "t2_target"
    $t2Src = Join-Path $tmpRoot "t2_src"
    $t2Zip = Join-Path $tmpRoot "t2_source_only.zip"
    New-Item -ItemType Directory -Path $t2Target, $t2Src -Force | Out-Null
    [System.IO.File]::WriteAllText((Join-Path $t2Target "LucDock.exe"), "OLD_BIN")
    [System.IO.File]::WriteAllText((Join-Path $t2Src "LucDock.cs"), "// source only patch")
    [System.IO.Compression.ZipFile]::CreateFromDirectory($t2Src, $t2Zip)

    $p2 = Start-Process -FilePath "powershell.exe" -ArgumentList @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", (Join-Path $repoRoot "ApplyPatch.ps1"), "-PatchZip", $t2Zip, "-TargetDir", $t2Target, "-Silent") -PassThru -Wait -WindowStyle Hidden
    Assert-True ($p2.ExitCode -ne 0) "ApplyPatch rejects source-only zip without LucDock.exe (exit=$($p2.ExitCode))"
    Assert-True ((Get-Content -LiteralPath (Join-Path $t2Target "LucDock.exe") -Raw) -eq "OLD_BIN") "Rejected source-only patch does not touch existing LucDock.exe"

    # --------------------------------------------------------------------------
    # Prepare mock executables (windowless winexe, MainWindowHandle == 0!)
    # --------------------------------------------------------------------------
    $mockDir = Join-Path $tmpRoot "mocks"
    New-Item -ItemType Directory -Path $mockDir -Force | Out-Null

    # Stable old/new windowless process: signals --ready-event if passed, stays alive up to 25s
    $goodCs = @'
using System;
using System.Threading;
public static class MockDock {
    public static void Main(string[] args) {
        foreach (string a in args) {
            if (a == "--exit") return;
            if (a.StartsWith("--ready-event=")) {
                string evName = a.Substring(14);
                EventWaitHandle ev;
                if (EventWaitHandle.TryOpenExisting(evName, out ev) && ev != null) {
                    using (ev) ev.Set();
                }
            }
        }
        Thread.Sleep(25000);
    }
}
'@
    # Crashing new process: exits immediately without signaling ready event
    $badCs = @'
public static class MockCrashDock {
    public static int Main(string[] args) { return 42; }
}
'@
    $goodOldExe = Join-Path $mockDir "GoodOld.exe"
    $goodNewExe = Join-Path $mockDir "GoodNew.exe"
    $badNewExe = Join-Path $mockDir "BadNew.exe"
    Build-TestExe $goodCs $goodOldExe
    Build-TestExe ($goodCs.Replace("25000", "24000")) $goodNewExe
    Build-TestExe $badCs $badNewExe

    # --------------------------------------------------------------------------
    # Test 3 (BUG 01): 无主窗口(MainWindowHandle==0)但发送 --ready-event 的新版必须通过健康检查
    # --------------------------------------------------------------------------
    $t3Target = Join-Path $tmpRoot "t3_ready_pass"
    $t3Src = Join-Path $tmpRoot "t3_src"
    $t3Zip = Join-Path $tmpRoot "t3_good.zip"
    New-Item -ItemType Directory -Path $t3Target, $t3Src -Force | Out-Null
    Copy-Item -LiteralPath $goodOldExe -Destination (Join-Path $t3Target "LucDock.exe")
    Copy-Item -LiteralPath $goodNewExe -Destination (Join-Path $t3Src "LucDock.exe")
    [System.IO.Compression.ZipFile]::CreateFromDirectory($t3Src, $t3Zip)
    $expectedNewHash = (Get-FileHash -LiteralPath $goodNewExe -Algorithm SHA256).Hash

    try {
        $p3 = Start-Process -FilePath "powershell.exe" -ArgumentList @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", (Join-Path $repoRoot "ApplyPatch.ps1"), "-PatchZip", $t3Zip, "-TargetDir", $t3Target, "-Silent") -PassThru -Wait -WindowStyle Hidden
        if ($p3.ExitCode -ne 0 -and (Test-Path -LiteralPath (Join-Path $t3Target "patch_last.log"))) {
            Write-Host "--- t3 patch_last.log ---" -ForegroundColor Yellow
            Get-Content -LiteralPath (Join-Path $t3Target "patch_last.log") -Encoding UTF8 | ForEach-Object { Write-Host $_ }
        }
        Assert-True ($p3.ExitCode -eq 0) "ApplyPatch passes windowless LucDock.exe when --ready-event is signaled (exit=$($p3.ExitCode))"
        $actualNewHash = (Get-FileHash -LiteralPath (Join-Path $t3Target "LucDock.exe") -Algorithm SHA256).Hash
        Assert-True ($actualNewHash -eq $expectedNewHash) "Patched LucDock.exe matches incoming new build SHA-256"
    } finally {
        Get-Process -Name "LucDock" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
        Start-Sleep -Milliseconds 300
    }

    # --------------------------------------------------------------------------
    # Test 4 (Issue 9): 崩溃新版触发回滚，旧版 EXE 恢复并验证存活、新增文件清理干净
    # --------------------------------------------------------------------------
    $t4Target = Join-Path $tmpRoot "t4_rollback"
    $t4Src = Join-Path $tmpRoot "t4_src"
    $t4Zip = Join-Path $tmpRoot "t4_bad.zip"
    New-Item -ItemType Directory -Path $t4Target, $t4Src -Force | Out-Null
    Copy-Item -LiteralPath $goodOldExe -Destination (Join-Path $t4Target "LucDock.exe")
    $expectedOldHash = (Get-FileHash -LiteralPath $goodOldExe -Algorithm SHA256).Hash
    Copy-Item -LiteralPath $badNewExe -Destination (Join-Path $t4Src "LucDock.exe")
    [System.IO.File]::WriteAllText((Join-Path $t4Src "README.md"), "new file should be cleaned on rollback")
    [System.IO.Compression.ZipFile]::CreateFromDirectory($t4Src, $t4Zip)

    try {
        $p4 = Start-Process -FilePath "powershell.exe" -ArgumentList @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", (Join-Path $repoRoot "ApplyPatch.ps1"), "-PatchZip", $t4Zip, "-TargetDir", $t4Target, "-Silent") -PassThru -Wait -WindowStyle Hidden
        if ($p4.ExitCode -ne 2 -and (Test-Path -LiteralPath (Join-Path $t4Target "patch_last.log"))) {
            Write-Host "--- t4 patch_last.log ---" -ForegroundColor Yellow
            Get-Content -LiteralPath (Join-Path $t4Target "patch_last.log") -Encoding UTF8 | ForEach-Object { Write-Host $_ }
        }
        Assert-True ($p4.ExitCode -eq 2) "ApplyPatch rolls back crashing build and returns exit code 2 (actual=$($p4.ExitCode))"
        $restoredHash = (Get-FileHash -LiteralPath (Join-Path $t4Target "LucDock.exe") -Algorithm SHA256).Hash
        Assert-True ($restoredHash -eq $expectedOldHash) "Rollback restored exact previous LucDock.exe"
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $t4Target "README.md"))) "Rollback removed newly added file README.md"
        $rbLog = Get-Content -LiteralPath (Join-Path $t4Target "patch_last.log") -Raw -Encoding UTF8
        Assert-True ($rbLog -match "ROLLBACK SUMMARY: Success=True") "Rollback log confirms verified rollback summary"
    } finally {
        Get-Process -Name "LucDock" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
        Start-Sleep -Milliseconds 300
    }

    Write-Host "ALL SCRIPT REGRESSION TESTS PASSED." -ForegroundColor Cyan
}
finally {
    Get-Process -Name "LucDock" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 250
    if (Test-Path -LiteralPath $tmpRoot) {
        Remove-Item -LiteralPath $tmpRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
