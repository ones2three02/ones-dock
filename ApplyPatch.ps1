param(
    [string]$PatchZip = "",
    [string]$TargetDir = "",
    [string]$ExpectedSha256 = "",
    [switch]$Silent
)

$ErrorActionPreference = 'Stop'
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path

Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.Windows.Forms

$script:LogLines = New-Object System.Collections.Generic.List[string]
function Add-PatchLog([string]$line) {
    $ts = (Get-Date).ToString("yyyy-MM-dd HH:mm:ss.fff")
    $script:LogLines.Add("[$ts] $line")
    Write-Host $line
}

function Flush-PatchLog([string]$dir) {
    if (-not [string]::IsNullOrWhiteSpace($dir) -and (Test-Path -LiteralPath $dir)) {
        try {
            $logFile = Join-Path $dir "patch_last.log"
            [System.IO.File]::WriteAllLines($logFile, $script:LogLines.ToArray(), [System.Text.Encoding]::UTF8)
        } catch {}
    }
}

function Show-Notice([string]$msg, [bool]$isError = $false) {
    Add-PatchLog $msg
    if (-not $Silent) {
        $icon = if ($isError) { [System.Windows.Forms.MessageBoxIcon]::Error } else { [System.Windows.Forms.MessageBoxIcon]::Information }
        [System.Windows.Forms.MessageBox]::Show($msg, "LucDock Patch Updater", [System.Windows.Forms.MessageBoxButtons]::OK, $icon) | Out-Null
    }
}

function Get-LucDockExeVersion([string]$exeFile) {
    if ([string]::IsNullOrWhiteSpace($exeFile) -or -not (Test-Path -LiteralPath $exeFile)) { return "" }
    try {
        # Safe metadata-only version lookup (never execute Assembly.Load on untrusted binaries)
        $vi = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($exeFile)
        if ($vi) {
            if (-not [string]::IsNullOrWhiteSpace($vi.ProductVersion) -and $vi.ProductVersion -match '(\d+\.\d+\.\d+)') {
                return $Matches[1]
            }
            if (-not [string]::IsNullOrWhiteSpace($vi.FileVersion) -and $vi.FileVersion -match '(\d+\.\d+\.\d+)') {
                return $Matches[1]
            }
        }
        $bytes = [System.IO.File]::ReadAllBytes($exeFile)
        $txt = [System.Text.Encoding]::Unicode.GetString($bytes)
        $m = [regex]::Match($txt, '(?<!\d)(\d+\.\d+\.\d+)(?!\d)')
        if ($m.Success) { return $m.Groups[1].Value }
    } catch {}
    return ""
}

function Expand-ZipSafely([string]$zipPath, [string]$destDir) {
    if (-not (Test-Path -LiteralPath $destDir)) {
        New-Item -ItemType Directory -Path $destDir -Force | Out-Null
    }
    $fullDest = [System.IO.Path]::GetFullPath($destDir)
    if (-not $fullDest.EndsWith([System.IO.Path]::DirectorySeparatorChar)) {
        $fullDest += [System.IO.Path]::DirectorySeparatorChar
    }
    $archive = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
    try {
        foreach ($entry in $archive.Entries) {
            $relPath = $entry.FullName -replace '/', '\'
            $targetPath = [System.IO.Path]::GetFullPath((Join-Path $fullDest $relPath))
            if (-not $targetPath.StartsWith($fullDest, [System.StringComparison]::OrdinalIgnoreCase)) {
                throw ("Blocked unsafe zip entry path (Zip Slip): " + $entry.FullName)
            }
            if ([string]::IsNullOrEmpty($entry.Name)) {
                if (-not (Test-Path -LiteralPath $targetPath)) {
                    New-Item -ItemType Directory -Path $targetPath -Force | Out-Null
                }
            } else {
                $parentDir = Split-Path -Parent $targetPath
                if (-not (Test-Path -LiteralPath $parentDir)) {
                    New-Item -ItemType Directory -Path $parentDir -Force | Out-Null
                }
                [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $targetPath, $true)
            }
        }
    } finally {
        $archive.Dispose()
    }
}

function Resolve-InstalledLucDockDir([string]$fallbackDir) {
    # 1. Explicit -TargetDir argument
    if (-not [string]::IsNullOrWhiteSpace($TargetDir) -and (Test-Path -LiteralPath $TargetDir)) {
        return $TargetDir.TrimEnd('\', '/')
    }

    # 2. If script is ALREADY sitting inside a real installed LucDock directory (has apps.json or prefs.json, and NO patch_manifest.json)
    $hasUserData = (Test-Path -LiteralPath (Join-Path $fallbackDir "apps.json")) -or (Test-Path -LiteralPath (Join-Path $fallbackDir "prefs.json"))
    $isUnpackedPatch = Test-Path -LiteralPath (Join-Path $fallbackDir "patch_manifest.json")
    if ($hasUserData -and -not $isUnpackedPatch) {
        return $fallbackDir
    }

    # 3. Live running LucDock.exe (or legacy MacDock.exe) process executable directory (most accurate!)
    try {
        $procs = @()
        $procs += @(Get-Process -Name "LucDock" -ErrorAction SilentlyContinue)
        $procs += @(Get-Process -Name "MacDock" -ErrorAction SilentlyContinue)
        foreach ($p in $procs) {
            $mp = $null
            try { $mp = $p.MainModule.FileName } catch {}
            if ([string]::IsNullOrWhiteSpace($mp)) {
                try {
                    $wmi = Get-CimInstance Win32_Process -Filter ("ProcessId=" + $p.Id) -ErrorAction SilentlyContinue
                    if ($wmi -and $wmi.ExecutablePath) { $mp = $wmi.ExecutablePath }
                } catch {}
            }
            if (-not [string]::IsNullOrWhiteSpace($mp) -and (Test-Path -LiteralPath $mp)) {
                $d = Split-Path -Parent $mp
                if (-not ($d -ieq $fallbackDir -and $isUnpackedPatch)) {
                    Add-PatchLog ("Auto-detected install dir from running process: " + $d)
                    return $d
                }
            }
        }
    } catch {}

    # 4. Scheduled task LucDock_FastBoot (or legacy MacDock_FastBoot) Execute / WorkingDirectory
    foreach ($tn in @("LucDock_FastBoot", "MacDock_FastBoot")) {
        try {
            $task = Get-ScheduledTask -TaskName $tn -ErrorAction SilentlyContinue
            if ($task -and $task.Actions.Count -gt 0) {
                $act = $task.Actions[0]
                $cand = ""
                if (-not [string]::IsNullOrWhiteSpace($act.WorkingDirectory)) {
                    $cand = $act.WorkingDirectory.Trim().Trim('"')
                } elseif (-not [string]::IsNullOrWhiteSpace($act.Execute)) {
                    $cand = Split-Path -Parent ($act.Execute.Trim().Trim('"'))
                }
                if (-not [string]::IsNullOrWhiteSpace($cand) -and (Test-Path -LiteralPath $cand)) {
                    Add-PatchLog ("Auto-detected install dir from " + $tn + " task: " + $cand)
                    return $cand
                }
            }
        } catch {}
    }

    # 5. HKCU Run fallback
    foreach ($rk in @("LucDock_FastBoot", "MacDock_FastBoot")) {
        try {
            $prop = Get-ItemProperty -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name $rk -ErrorAction SilentlyContinue
            $runVal = if ($prop) { $prop.$rk } else { $null }
            if (-not [string]::IsNullOrWhiteSpace($runVal)) {
                $exe = $runVal.Trim().Trim('"')
                if (Test-Path -LiteralPath $exe) {
                    $d = Split-Path -Parent $exe
                    Add-PatchLog ("Auto-detected install dir from HKCU Run: " + $d)
                    return $d
                }
            }
        } catch {}
    }

    # 6. If running from an unpacked patch folder and auto-detect found nothing, ask user to pick their LucDock folder!
    if ($isUnpackedPatch -and -not $Silent) {
        $fbd = New-Object System.Windows.Forms.FolderBrowserDialog
        $fbd.Description = "Select your installed LucDock folder (containing LucDock.exe / prefs.json)"
        if ($fbd.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK -and -not [string]::IsNullOrWhiteSpace($fbd.SelectedPath)) {
            return $fbd.SelectedPath.TrimEnd('\', '/')
        }
        exit 0
    }

    return $fallbackDir
}

function Copy-FileWithRetry([string]$src, [string]$dst, [int]$maxRetries = 10) {
    $dstDir = Split-Path -Parent $dst
    if (-not (Test-Path -LiteralPath $dstDir)) {
        New-Item -ItemType Directory -Path $dstDir -Force | Out-Null
    }
    for ($attempt = 1; $attempt -le $maxRetries; $attempt++) {
        try {
            Copy-Item -LiteralPath $src -Destination $dst -Force
            try { Unblock-File -LiteralPath $dst -ErrorAction SilentlyContinue } catch {}
            return
        } catch {
            if ($attempt -eq $maxRetries) { throw }
            Start-Sleep -Milliseconds 300
        }
    }
}

Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class PatchPathUtil {
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetLongPathName(string shortPath, StringBuilder longPath, uint bufferLength);
    public static string ToLongPath(string path) {
        if (string.IsNullOrWhiteSpace(path)) return path;
        try {
            string full = System.IO.Path.GetFullPath(path);
            var sb = new StringBuilder(1024);
            uint len = GetLongPathName(full, sb, (uint)sb.Capacity);
            if (len > 0 && len < sb.Capacity) return sb.ToString();
            if (len >= sb.Capacity) {
                sb = new StringBuilder((int)len + 2);
                len = GetLongPathName(full, sb, (uint)sb.Capacity);
                if (len > 0 && len < sb.Capacity) return sb.ToString();
            }
            return full;
        } catch { return path; }
    }
}
"@ -ErrorAction SilentlyContinue

function Resolve-LongPath([string]$p) {
    if ([string]::IsNullOrWhiteSpace($p)) { return $p }
    return ([PatchPathUtil]::ToLongPath($p)).TrimEnd('\', '/')
}

$scriptDir = Resolve-LongPath $scriptDir
$baseDir = Resolve-LongPath (Resolve-InstalledLucDockDir $scriptDir)
Add-PatchLog ("ScriptDir=" + $scriptDir)
Add-PatchLog ("TargetBaseDir=" + $baseDir)

# Determine whether scriptDir itself IS an unpacked patch directory (user unzipped LucDock_Patch_*.zip and double-clicked bat!)
$useUnpackedScriptDir = $false
if ([string]::IsNullOrWhiteSpace($PatchZip) -and
    (Test-Path -LiteralPath (Join-Path $scriptDir "patch_manifest.json")) -and
    (Test-Path -LiteralPath (Join-Path $scriptDir "LucDock.exe")) -and
    (-not ($scriptDir.TrimEnd('\','/') -ieq $baseDir.TrimEnd('\','/')))) {
    $useUnpackedScriptDir = $true
    Add-PatchLog "Detected unpacked patch folder mode -> applying payload directly to installed LucDock dir."
}

# 1. Resolve patch zip when not in unpacked-folder mode
if (-not $useUnpackedScriptDir -and [string]::IsNullOrWhiteSpace($PatchZip)) {
    $auto = Get-ChildItem -LiteralPath $baseDir -Filter "LucDock_Patch*.zip" -File -ErrorAction SilentlyContinue |
            Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $auto -and -not ($scriptDir -ieq $baseDir)) {
        $auto = Get-ChildItem -LiteralPath $scriptDir -Filter "LucDock_Patch*.zip" -File -ErrorAction SilentlyContinue |
                Sort-Object LastWriteTime -Descending | Select-Object -First 1
    }
    if ($auto) {
        $PatchZip = $auto.FullName
    } else {
        $dlg = New-Object System.Windows.Forms.OpenFileDialog
        $dlg.Title = "Select LucDock Patch or Update Package (.zip)"
        $dlg.Filter = "LucDock Patch / Package (*.zip)|*.zip"
        $dlg.InitialDirectory = $baseDir
        if ($dlg.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) {
            $PatchZip = $dlg.FileName
        } else {
            exit 0
        }
    }
}

if (-not $useUnpackedScriptDir -and -not (Test-Path -LiteralPath $PatchZip)) {
    Show-Notice "Patch file not found:`n$PatchZip" $true
    Flush-PatchLog $baseDir
    exit 1
}

# 2. Prepare staging directory
$stageDir = Join-Path $env:TEMP ("LucDock_PatchStage_" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
$backupDir = Join-Path $baseDir ("patch_backup\" + (Get-Date -Format "yyyyMMdd_HHmmss"))

try {
    # Auto-detect companion .sha256 file when ExpectedSha256 is not explicitly supplied
    if (-not $useUnpackedScriptDir -and [string]::IsNullOrWhiteSpace($ExpectedSha256)) {
        $sidecarSha = $PatchZip + ".sha256"
        if (Test-Path -LiteralPath $sidecarSha) {
            $shaText = (Get-Content -LiteralPath $sidecarSha -Raw -Encoding UTF8).Trim()
            if ($shaText -match '([A-Fa-f0-9]{64})') {
                $ExpectedSha256 = $Matches[1]
                Add-PatchLog ("Loaded companion SHA-256 checksum from: " + $sidecarSha)
            } else {
                throw ("Invalid .sha256 sidecar format: " + $sidecarSha)
            }
        }
    }

    $srcRoot = ""
    if ($useUnpackedScriptDir) {
        $srcRoot = $scriptDir
    } else {
        if (-not [string]::IsNullOrWhiteSpace($ExpectedSha256)) {
            $actualHash = (Get-FileHash -LiteralPath $PatchZip -Algorithm SHA256).Hash
            if (-not ($actualHash -ieq $ExpectedSha256.Trim())) {
                throw ("Patch SHA-256 mismatch! Expected=" + $ExpectedSha256.Trim() + " Actual=" + $actualHash)
            }
            Add-PatchLog ("Verified patch SHA-256: " + $actualHash)
        } else {
            Add-PatchLog "WARNING: No ExpectedSha256 or .sha256 sidecar supplied; relying on manifest/whitelist validation."
        }
        Add-PatchLog ("Safely extracting patch zip: " + $PatchZip)
        Expand-ZipSafely $PatchZip $stageDir
        $srcRoot = Resolve-LongPath $stageDir
        $topItems = @(Get-ChildItem -LiteralPath $srcRoot)
        if ($topItems.Count -eq 1 -and $topItems[0].PSIsContainer) {
            $srcRoot = Resolve-LongPath $topItems[0].FullName
        }
    }
    $srcRoot = Resolve-LongPath $srcRoot

    # Optional manifest SHA-256 & product identity verification
    $manifestPath = Join-Path $srcRoot "patch_manifest.json"
    $manifestChecked = $false
    if (Test-Path -LiteralPath $manifestPath) {
        try {
            $mf = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
            if ($mf -and $mf.PSObject.Properties['product'] -and -not [string]::IsNullOrWhiteSpace([string]$mf.product)) {
                if ([string]$mf.product -ine "LucDock") {
                    throw ("Manifest product mismatch: expected LucDock, got " + [string]$mf.product)
                }
            }
            if ($mf -and $mf.PSObject.Properties['sha256'] -and $mf.sha256) {
                foreach ($prop in $mf.sha256.PSObject.Properties) {
                    $relCheck = ($prop.Name -replace '/', '\').TrimStart('\')
                    $checkFile = [System.IO.Path]::GetFullPath((Join-Path $srcRoot $relCheck))
                    $fullSrcRoot = [System.IO.Path]::GetFullPath($srcRoot)
                    if (-not $checkFile.StartsWith($fullSrcRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
                        throw ("Manifest path traversal blocked: " + $prop.Name)
                    }
                    if (-not (Test-Path -LiteralPath $checkFile)) {
                        throw ("Manifest integrity error: missing file " + $prop.Name)
                    }
                    $h = (Get-FileHash -LiteralPath $checkFile -Algorithm SHA256).Hash
                    if (-not ($h -ieq ([string]$prop.Value).Trim())) {
                        throw ("Manifest SHA-256 mismatch for " + $prop.Name)
                    }
                }
                $manifestChecked = $true
                Add-PatchLog "Verified patch_manifest.json file hashes."
            }
        } catch {
            throw
        }
    }

    # Strict payload validation: official patch packages MUST include compiled LucDock.exe (source-only zips are rejected to avoid fake updates)
    $hasExe = Test-Path -LiteralPath (Join-Path $srcRoot "LucDock.exe")
    if (-not $hasExe) {
        throw "Patch package must contain compiled LucDock.exe. Source-only packages are not supported for patching; run build.ps1 first to build a release package."
    }

    # Allowed root files & subdirectories whitelist to block untrusted binaries/scripts
    $allowedRootFiles = @(
        "lucdock.exe", "lucdock.cs", "controlpopups.cs", "widgetswindow.cs", "settingswindow.cs",
        "desktopshelfwindow.cs", "nativetraybridge.cs", "lyricsengine.cs", "localization.cs",
        "visualizerwindow.cs", "spotlightwindow.cs", "dwmglass.cs", "lucdock.csproj",
        "portablesetup.ps1", "portablerestore.ps1", "applypatch.ps1", "build.ps1",
        "readme.md", "license", "patch_manifest.json",
        "一键打补丁更新.bat", "在新电脑一键卸载还原.bat", "在新电脑一键安装.bat"
    )
    $allowedSubDirs = @("icons")
    $allowedIconExts = @(".png", ".ico", ".jpg", ".jpeg", ".webp", ".svg")

    $exePath = Join-Path $baseDir "LucDock.exe"
    $legacyExePath = Join-Path $baseDir "MacDock.exe"
    $hadOldLucExe = Test-Path -LiteralPath $exePath
    $hadOldLegacyExe = Test-Path -LiteralPath $legacyExePath
    $oldExeHash = if ($hadOldLucExe) { try { (Get-FileHash -LiteralPath $exePath -Algorithm SHA256).Hash } catch { "" } } else { "" }
    $oldVer = Get-LucDockExeVersion $exePath
    if ([string]::IsNullOrWhiteSpace($oldVer)) { $oldVer = Get-LucDockExeVersion $legacyExePath }
    $srcVer = Get-LucDockExeVersion (Join-Path $srcRoot "LucDock.exe")
    Add-PatchLog ("OldVersion=" + $oldVer + " -> IncomingVersion=" + $srcVer + " (ManifestChecked=" + $manifestChecked + ")")

    # 3. Protected user-data files/folders (NEVER overwritten or deleted!)
    $protectedFiles = @(
        "apps.json",
        "apps.json.before_reset.bak",
        "prefs.json",
        "prefs.json.before_reset.bak",
        "backup_local.json",
        "backup_local.prev.json",
        "backup_local.legacy.json",
        "backup_local.other_pc.json",
        "backup_local.corrupt.json",
        "backup_local.restored.json",
        "known_apps.json",
        "todos.json",
        "fridge_notes.json",
        "last_boot_ms.txt",
        "lucdock_diag.log",
        "lucdock_diag.log.old",
        "lucdock_diag.log.bak",
        "macdock_diag.log",
        "macdock_diag.log.bak",
        "patch_manifest.json",
        "patch_last.log"
    )
    $protectedDirs = @(
        "live_snapshot",
        "cache",
        "lyrics_cache",
        "patch_backup"
    )

    # Pre-build validated update plan BEFORE stopping processes or modifying disk
    $plannedOps = New-Object System.Collections.ArrayList
    foreach ($item in Get-ChildItem -LiteralPath $srcRoot -Recurse -File) {
        $itemLong = Resolve-LongPath $item.FullName
        $rel = $itemLong.Substring($srcRoot.Length).TrimStart('\', '/')
        $firstSeg = ($rel -split '[\\/]' | Select-Object -First 1).ToLowerInvariant()
        $fileNameLow = $item.Name.ToLowerInvariant()

        if ($protectedDirs -contains $firstSeg) { continue }
        if ($rel -notmatch '[\\/]' -and ($protectedFiles -contains $fileNameLow)) { continue }
        if ($firstSeg -eq "icons" -and $fileNameLow.StartsWith("custom_")) { continue }

        if ($rel -notmatch '[\\/]') {
            if ($allowedRootFiles -notcontains $fileNameLow) {
                throw ("Blocked unexpected file in patch root: " + $rel)
            }
        } else {
            if ($allowedSubDirs -notcontains $firstSeg) {
                throw ("Blocked unexpected directory in patch package: " + $rel)
            }
            $extLow = [System.IO.Path]::GetExtension($fileNameLow)
            if ($firstSeg -eq "icons" -and ($allowedIconExts -notcontains $extLow)) {
                throw ("Blocked unexpected asset file in icons/: " + $rel)
            }
        }
        [void]$plannedOps.Add([PSCustomObject]@{ Source = $item.FullName; RelPath = $rel; Dest = (Join-Path $baseDir $rel) })
    }
    if ($plannedOps.Count -eq 0) {
        throw "No eligible LucDock files to apply in this patch package."
    }

    # 4. Back up EVERY existing target file (including subdirectories!) before touching anything
    $backupFilesDir = Join-Path $backupDir "files"
    New-Item -ItemType Directory -Path $backupFilesDir -Force | Out-Null
    $backedUpRel = New-Object System.Collections.ArrayList
    $createdDest = New-Object System.Collections.ArrayList
    foreach ($op in $plannedOps) {
        if (Test-Path -LiteralPath $op.Dest) {
            $bkTarget = Join-Path $backupFilesDir $op.RelPath
            $bkParent = Split-Path -Parent $bkTarget
            if (-not (Test-Path -LiteralPath $bkParent)) { New-Item -ItemType Directory -Path $bkParent -Force | Out-Null }
            Copy-Item -LiteralPath $op.Dest -Destination $bkTarget -Force
            [void]$backedUpRel.Add($op.RelPath)
        } else {
            [void]$createdDest.Add($op.Dest)
        }
    }
    $filesTouched = $false

    function Invoke-PatchRollback([string]$reason) {
        Add-PatchLog ("ROLLBACK TRIGGERED: " + $reason)
        $cleanupErrors = New-Object System.Collections.ArrayList
        $restoreErrors = New-Object System.Collections.ArrayList
        $restarted = $false
        $restoredPid = 0
        try {
            Get-Process -Name "LucDock" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
            Get-Process -Name "MacDock" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
            Start-Sleep -Milliseconds 400
        } catch {}
        foreach ($newF in $createdDest) {
            try {
                if (Test-Path -LiteralPath $newF) {
                    Remove-Item -LiteralPath $newF -Force -ErrorAction Stop
                    if (Test-Path -LiteralPath $newF) {
                        [void]$cleanupErrors.Add("File still exists after cleanup: " + $newF)
                    }
                }
            } catch {
                $msg = "Cleanup failed for " + $newF + ": " + $_.Exception.Message
                Add-PatchLog $msg
                [void]$cleanupErrors.Add($msg)
            }
        }
        foreach ($rel in $backedUpRel) {
            $bkSrc = Join-Path $backupFilesDir $rel
            $origDst = Join-Path $baseDir $rel
            if (Test-Path -LiteralPath $bkSrc) {
                try {
                    Copy-FileWithRetry $bkSrc $origDst 6
                    if (-not (Test-Path -LiteralPath $origDst)) {
                        throw "Restored destination file is missing after copy."
                    }
                } catch {
                    $msg = "Rollback copy failed for " + $rel + ": " + $_.Exception.Message
                    Add-PatchLog $msg
                    [void]$restoreErrors.Add($msg)
                }
            } else {
                $msg = "Backup source missing for " + $rel
                Add-PatchLog $msg
                [void]$restoreErrors.Add($msg)
            }
        }
        $rbExe = if ($hadOldLucExe -and (Test-Path -LiteralPath $exePath)) { $exePath } elseif ($hadOldLegacyExe -and (Test-Path -LiteralPath $legacyExePath)) { $legacyExePath } else { "" }
        if (-not [string]::IsNullOrWhiteSpace($rbExe)) {
            try {
                $rbProc = Start-Process -FilePath $rbExe -WorkingDirectory $baseDir -PassThru -ErrorAction Stop
                if ($null -ne $rbProc) {
                    Start-Sleep -Milliseconds 1500
                    $rbCheck = Get-Process -Id $rbProc.Id -ErrorAction SilentlyContinue
                    if ($null -ne $rbCheck -and -not $rbCheck.HasExited) {
                        $restarted = $true
                        $restoredPid = $rbCheck.Id
                        Add-PatchLog ("Rollback relaunch verified alive (PID=" + $restoredPid + ").")
                    } else {
                        Add-PatchLog "Rollback relaunched previous executable, but it exited within 1.5s."
                    }
                }
            } catch {
                Add-PatchLog ("Rollback relaunch failed: " + $_.Exception.Message)
            }
        } elseif (-not $hadOldLucExe -and -not $hadOldLegacyExe) {
            $restarted = $true
        }
        $ok = ($cleanupErrors.Count -eq 0) -and ($restoreErrors.Count -eq 0) -and $restarted
        Add-PatchLog ("ROLLBACK SUMMARY: Success=" + $ok + ", RestoreErrors=" + $restoreErrors.Count + ", CleanupErrors=" + $cleanupErrors.Count + ", Restarted=" + $restarted)
        return [PSCustomObject]@{
            Success       = $ok
            CleanupErrors = @($cleanupErrors)
            RestoreErrors = @($restoreErrors)
            Restarted     = $restarted
            RestoredPid   = $restoredPid
        }
    }

    # 5. Cleanly exit ALL running LucDock / legacy MacDock processes & stop FastBoot tasks
    $running = @()
    $running += @(Get-Process -Name "LucDock" -ErrorAction SilentlyContinue)
    $running += @(Get-Process -Name "MacDock" -ErrorAction SilentlyContinue)
    if ($running.Count -gt 0) {
        Add-PatchLog ("Stopping " + $running.Count + " running dock process(es)...")
        if (Test-Path -LiteralPath $exePath) {
            try { Start-Process -FilePath $exePath -ArgumentList "--exit" -WindowStyle Hidden } catch {}
        }
        if (Test-Path -LiteralPath $legacyExePath) {
            try { Start-Process -FilePath $legacyExePath -ArgumentList "--exit" -WindowStyle Hidden } catch {}
        }
        $deadline = (Get-Date).AddSeconds(3.5)
        while ((Get-Date) -lt $deadline) {
            $left = @(Get-Process -Name "LucDock" -ErrorAction SilentlyContinue).Count + @(Get-Process -Name "MacDock" -ErrorAction SilentlyContinue).Count
            if ($left -eq 0) { break }
            Start-Sleep -Milliseconds 150
        }
        Get-Process -Name "LucDock" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
        Get-Process -Name "MacDock" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
        $killDeadline = (Get-Date).AddSeconds(3.0)
        while ((Get-Date) -lt $killDeadline) {
            $left = @(Get-Process -Name "LucDock" -ErrorAction SilentlyContinue).Count + @(Get-Process -Name "MacDock" -ErrorAction SilentlyContinue).Count
            if ($left -eq 0) { break }
            Start-Sleep -Milliseconds 150
        }
        Start-Sleep -Milliseconds 450
    }
    try { Stop-ScheduledTask -TaskName "LucDock_FastBoot" -ErrorAction SilentlyContinue } catch {}
    try { Stop-ScheduledTask -TaskName "MacDock_FastBoot" -ErrorAction SilentlyContinue } catch {}

    # 6. Copy validated program files with retry (atomic transaction: rollback on partial copy error!)
    $updatedCount = 0
    $filesTouched = $true
    foreach ($op in $plannedOps) {
        Copy-FileWithRetry $op.Source $op.Dest 10
        $updatedCount++
    }

    $newVer = Get-LucDockExeVersion $exePath
    $newExeHash = if (Test-Path -LiteralPath $exePath) { try { (Get-FileHash -LiteralPath $exePath -Algorithm SHA256).Hash } catch { "" } } else { "" }
    Add-PatchLog ("Copied " + $updatedCount + " file(s). DiskVersionAfterCopy=" + $newVer + ", ExeChanged=" + ($oldExeHash -ne $newExeHash))

    # 7. Launch patched LucDock with a patch-scoped ready EventWaitHandle (do NOT rely on MainWindowHandle since ShowInTaskbar=false)
    $readyEventName = "LucDock_PatchReady_" + ([Guid]::NewGuid().ToString("N"))
    $readyEvent = $null
    $startedProc = $null
    $healthyProc = $null
    $readySignaled = $false
    try {
        $readyEvent = [System.Threading.EventWaitHandle]::new($false, [System.Threading.EventResetMode]::ManualReset, $readyEventName)
        if (Test-Path -LiteralPath $exePath) {
            $startedProc = Start-Process -FilePath $exePath -ArgumentList ("--ready-event=" + $readyEventName) -WorkingDirectory $baseDir -PassThru
            Add-PatchLog ("Launched patched LucDock directly (PID=" + $startedProc.Id + ", ReadyEvent=" + $readyEventName + ").")
        }

        if ($null -ne $startedProc) {
            $waitDeadline = (Get-Date).AddSeconds(8.0)
            while ((Get-Date) -lt $waitDeadline) {
                $pNow = Get-Process -Id $startedProc.Id -ErrorAction SilentlyContinue
                if ($null -eq $pNow -or $pNow.HasExited) { break }
                if ($readyEvent.WaitOne(250)) {
                    $readySignaled = $true
                    break
                }
            }
            $pMid = Get-Process -Id $startedProc.Id -ErrorAction SilentlyContinue
            if ($null -ne $pMid -and -not $pMid.HasExited) {
                Start-Sleep -Milliseconds 1800
                $pFinal = Get-Process -Id $startedProc.Id -ErrorAction SilentlyContinue
                if ($null -ne $pFinal -and -not $pFinal.HasExited) {
                    if (-not $readySignaled -and $readyEvent.WaitOne(0)) { $readySignaled = $true }
                    $pathMatches = $true
                    try {
                        if ($pFinal.MainModule -and $pFinal.MainModule.FileName) {
                            $pathMatches = ($pFinal.MainModule.FileName -ieq $exePath)
                        }
                    } catch {}
                    if ($readySignaled -and $pathMatches) {
                        $healthyProc = $pFinal
                    } else {
                        Add-PatchLog ("Health check incomplete: readySignaled=" + $readySignaled + ", pathMatches=" + $pathMatches)
                    }
                }
            }
        }
    } finally {
        if ($null -ne $readyEvent) {
            try { $readyEvent.Dispose() } catch {}
        }
    }

    if ($null -eq $healthyProc) {
        if ($hadOldLucExe -or $hadOldLegacyExe) {
            $rbRes = Invoke-PatchRollback "Patched LucDock failed startup ready-signal health check."
            Flush-PatchLog $baseDir
            if ($rbRes.Success) {
                Show-Notice ("New build failed startup check and was automatically rolled back to the previous working version (PID: " + $rbRes.RestoredPid + ").`nSee patch_last.log for details.") $true
                exit 2
            } else {
                $rbSummary = "RestoreErrors=" + $rbRes.RestoreErrors.Count + ", CleanupErrors=" + $rbRes.CleanupErrors.Count + ", OldExeRestarted=" + $rbRes.Restarted
                Show-Notice ("New build failed startup check AND automatic rollback was incomplete (" + $rbSummary + ").`nManual backup files are preserved at:`n" + $backupFilesDir + "`nSee patch_last.log for details.") $true
                exit 3
            }
        } else {
            Flush-PatchLog $baseDir
            Show-Notice "New build failed startup health check (no previous executable available for rollback).`nSee patch_last.log for details." $true
            exit 2
        }
    }

    # 8. Health check PASSED -> safe to remove obsolete legacy files, migrate startup task & sync live_snapshot
    foreach ($obsolete in @("MacDock.exe", "MacDock.cs", "LiquidGlassEngine.cs")) {
        $op = Join-Path $baseDir $obsolete
        if (Test-Path -LiteralPath $op) { Remove-Item -LiteralPath $op -Force -ErrorAction SilentlyContinue }
    }

    try {
        $oldTask = Get-ScheduledTask -TaskName "MacDock_FastBoot" -ErrorAction SilentlyContinue
        if ($oldTask) {
            Unregister-ScheduledTask -TaskName "MacDock_FastBoot" -Confirm:$false -ErrorAction SilentlyContinue
            $userId = if ($env:USERDOMAIN) { "$env:USERDOMAIN\$env:USERNAME" } else { $env:USERNAME }
            $act = New-ScheduledTaskAction -Execute $exePath -WorkingDirectory $baseDir
            $trg = New-ScheduledTaskTrigger -AtLogOn -User $userId
            $prn = New-ScheduledTaskPrincipal -UserId $userId -LogonType Interactive -RunLevel Limited
            $stg = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Seconds 0) -Priority 4 -MultipleInstances IgnoreNew
            Unregister-ScheduledTask -TaskName "LucDock_FastBoot" -Confirm:$false -ErrorAction SilentlyContinue
            Register-ScheduledTask -TaskName "LucDock_FastBoot" -Action $act -Trigger $trg -Principal $prn -Settings $stg -Description 'Portable instant logon launcher for LucDock' -ErrorAction SilentlyContinue | Out-Null
            Add-PatchLog "Migrated MacDock_FastBoot scheduled task -> LucDock_FastBoot."
        }
        $runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
        if (Test-Path -LiteralPath $runKey) {
            $oldRun = Get-ItemProperty -LiteralPath $runKey -Name 'MacDock_FastBoot' -ErrorAction SilentlyContinue
            if ($oldRun) {
                Remove-ItemProperty -LiteralPath $runKey -Name 'MacDock_FastBoot' -ErrorAction SilentlyContinue
                Set-ItemProperty -LiteralPath $runKey -Name 'LucDock_FastBoot' -Value ('"' + $exePath + '"') -Type String -ErrorAction SilentlyContinue
            }
        }
    } catch {}

    # Keep only the latest 3 patch backups
    $bkRoot = Join-Path $baseDir "patch_backup"
    if (Test-Path -LiteralPath $bkRoot) {
        Get-ChildItem -LiteralPath $bkRoot -Directory | Sort-Object LastWriteTime -Descending |
            Select-Object -Skip 3 | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
    }

    # Sync live_snapshot so one-click Restore / Re-Apply tracks the verified patched version
    $snapDir = Join-Path $baseDir "live_snapshot"
    if (Test-Path -LiteralPath $snapDir) {
        foreach ($syncName in @("LucDock.exe", "ApplyPatch.ps1", "PortableSetup.ps1", "PortableRestore.ps1")) {
            $fp = Join-Path $baseDir $syncName
            if (Test-Path -LiteralPath $fp) {
                Copy-Item -LiteralPath $fp -Destination (Join-Path $snapDir $syncName) -Force -ErrorAction SilentlyContinue
            }
        }
    }

    $verLine = if (-not [string]::IsNullOrWhiteSpace($oldVer) -and -not [string]::IsNullOrWhiteSpace($newVer)) {
        "Version: v$oldVer -> v$newVer"
    } elseif (-not [string]::IsNullOrWhiteSpace($newVer)) {
        "Version: v$newVer"
    } else { "" }

    $pidInfo = if ($null -ne $healthyProc) { "PID: " + $healthyProc.Id } else { "" }
    Flush-PatchLog $baseDir
    Show-Notice ("LucDock patch applied successfully!`n" + $verLine + "  " + $pidInfo + "`nTarget folder: " + $baseDir + "`nUpdated files: " + $updatedCount + "`nAll your Dock apps, preferences & custom icons were preserved.") $false
}
catch {
    Add-PatchLog ("ERROR: " + $_.Exception.ToString())
    $rbNote = ""
    if ($filesTouched) {
        try {
            $rbRes = Invoke-PatchRollback ("Exception during file apply: " + $_.Exception.Message)
            if ($rbRes.Success) {
                $rbNote = "`nAutomatic rollback succeeded (previous version restored)."
            } else {
                $rbNote = "`nWARNING: Automatic rollback was incomplete (RestoreErrors=" + $rbRes.RestoreErrors.Count + ", CleanupErrors=" + $rbRes.CleanupErrors.Count + ", Restarted=" + $rbRes.Restarted + "). Backup preserved at: " + $backupFilesDir
            }
        } catch {
            $rbNote = "`nWARNING: Automatic rollback threw an exception: " + $_.Exception.Message
        }
    }
    Flush-PatchLog $baseDir
    Show-Notice ("Patch update failed: " + $_.Exception.Message + $rbNote + "`nTarget folder: " + $baseDir) $true
    exit 1
}
finally {
    if (Test-Path -LiteralPath $stageDir) {
        Remove-Item -LiteralPath $stageDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
