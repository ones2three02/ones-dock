param(
    [string]$PatchZip = "",
    [string]$TargetDir = "",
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
        $bytes = [System.IO.File]::ReadAllBytes($exeFile)
        $txt = [System.Text.Encoding]::Unicode.GetString($bytes)
        $m = [regex]::Match($txt, '(?<!\d)(\d+\.\d+\.\d+)(?!\d)')
        # Prefer explicit AppVersion via reflection in isolated read if possible
        try {
            $asm = [System.Reflection.Assembly]::Load($bytes)
            $pt = $asm.GetType("LucDockApp.Program")
            if (-not $pt) { $pt = $asm.GetType("MacDockApp.Program") }
            if ($pt) {
                $f = $pt.GetField("AppVersion")
                if ($f) {
                    $v = $f.GetValue($null)
                    if ($v) { return [string]$v }
                }
            }
        } catch {}
        if ($m.Success) { return $m.Groups[1].Value }
    } catch {}
    return ""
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

$baseDir = Resolve-InstalledLucDockDir $scriptDir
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
    $srcRoot = ""
    if ($useUnpackedScriptDir) {
        $srcRoot = $scriptDir
    } else {
        # Remove Mark-of-the-Web (Zone.Identifier) from downloaded zip so Win10 SmartScreen never stalls relaunch!
        try { Unblock-File -LiteralPath $PatchZip -ErrorAction SilentlyContinue } catch {}
        Add-PatchLog ("Extracting patch zip: " + $PatchZip)
        [System.IO.Compression.ZipFile]::ExtractToDirectory($PatchZip, $stageDir)
        $srcRoot = $stageDir
        $topItems = @(Get-ChildItem -LiteralPath $stageDir)
        if ($topItems.Count -eq 1 -and $topItems[0].PSIsContainer) {
            $srcRoot = $topItems[0].FullName
        }
    }

    # Unblock every file in staging
    foreach ($sf in Get-ChildItem -LiteralPath $srcRoot -Recurse -File -ErrorAction SilentlyContinue) {
        try { Unblock-File -LiteralPath $sf.FullName -ErrorAction SilentlyContinue } catch {}
    }

    # Validate package contains recognizable LucDock payload
    $hasExe = Test-Path -LiteralPath (Join-Path $srcRoot "LucDock.exe")
    $hasCs  = @(Get-ChildItem -LiteralPath $srcRoot -Filter "*.cs" -File -ErrorAction SilentlyContinue).Count -gt 0
    $hasPs1 = @(Get-ChildItem -LiteralPath $srcRoot -Filter "*.ps1" -File -ErrorAction SilentlyContinue).Count -gt 0
    if (-not $hasExe -and -not $hasCs -and -not $hasPs1) {
        throw "The selected package does not contain valid LucDock update files (LucDock.exe / .cs / .ps1)."
    }

    $exePath = Join-Path $baseDir "LucDock.exe"
    $legacyExePath = Join-Path $baseDir "MacDock.exe"
    $oldVer = Get-LucDockExeVersion $exePath
    if ([string]::IsNullOrWhiteSpace($oldVer)) { $oldVer = Get-LucDockExeVersion $legacyExePath }
    $srcVer = Get-LucDockExeVersion (Join-Path $srcRoot "LucDock.exe")
    Add-PatchLog ("OldVersion=" + $oldVer + " -> IncomingVersion=" + $srcVer)

    # 3. Protected user-data files/folders (NEVER overwritten or deleted!)
    $protectedFiles = @(
        "apps.json",
        "prefs.json",
        "backup_local.json",
        "known_apps.json",
        "todos.json",
        "fridge_notes.json",
        "last_boot_ms.txt",
        "lucdock_diag.log",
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

    # 4. Back up existing program files before touching anything
    New-Item -ItemType Directory -Path $backupDir -Force | Out-Null
    foreach ($f in Get-ChildItem -LiteralPath $baseDir -File -ErrorAction SilentlyContinue) {
        if ($protectedFiles -notcontains $f.Name.ToLowerInvariant()) {
            Copy-Item -LiteralPath $f.FullName -Destination (Join-Path $backupDir $f.Name) -Force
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

    # 6. Copy updated program files with retry (handles Win10 Defender brief scan lock!)
    $updatedCount = 0
    foreach ($item in Get-ChildItem -LiteralPath $srcRoot -Recurse -File) {
        $rel = $item.FullName.Substring($srcRoot.Length).TrimStart('\', '/')
        $firstSeg = ($rel -split '[\\/]' | Select-Object -First 1).ToLowerInvariant()
        $fileNameLow = $item.Name.ToLowerInvariant()

        if ($protectedDirs -contains $firstSeg) { continue }
        if ($rel -notmatch '[\\/]' -and ($protectedFiles -contains $fileNameLow)) { continue }

        # Do not overwrite user-imported custom_* icons in icons\
        if ($firstSeg -eq "icons" -and $fileNameLow.StartsWith("custom_")) { continue }

        $dest = Join-Path $baseDir $rel
        Copy-FileWithRetry $item.FullName $dest 10
        $updatedCount++
    }

    # Remove obsolete legacy binaries/files after upgrade to LucDock
    foreach ($obsolete in @("MacDock.exe", "MacDock.cs", "LiquidGlassEngine.cs")) {
        $op = Join-Path $baseDir $obsolete
        if (Test-Path -LiteralPath $op) { Remove-Item -LiteralPath $op -Force -ErrorAction SilentlyContinue }
    }

    # Migrate legacy MacDock_FastBoot startup task / Run key to LucDock_FastBoot seamlessly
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

    # Verify LucDock.exe on disk actually updated!
    $newVer = Get-LucDockExeVersion $exePath
    Add-PatchLog ("Copied " + $updatedCount + " file(s). DiskVersionAfterCopy=" + $newVer)

    # Keep only the latest 3 patch backups
    $bkRoot = Join-Path $baseDir "patch_backup"
    if (Test-Path -LiteralPath $bkRoot) {
        Get-ChildItem -LiteralPath $bkRoot -Directory | Sort-Object LastWriteTime -Descending |
            Select-Object -Skip 3 | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
    }

    # 7. Sync live_snapshot so one-click Restore / Re-Apply tracks the patched version
    $snapDir = Join-Path $baseDir "live_snapshot"
    if (Test-Path -LiteralPath $snapDir) {
        foreach ($syncName in @("LucDock.exe", "ApplyPatch.ps1", "ApplyBeautify.ps1", "RestoreAll.ps1")) {
            $fp = Join-Path $baseDir $syncName
            if (Test-Path -LiteralPath $fp) {
                Copy-Item -LiteralPath $fp -Destination (Join-Path $snapDir $syncName) -Force -ErrorAction SilentlyContinue
            }
        }
    }

    # 8. Relaunch LucDock reliably (Task Scheduler first ONLY if matching & ready, with MANDATORY Start-Process fallback!)
    $launchedViaTask = $false
    try {
        $task = Get-ScheduledTask -TaskName "LucDock_FastBoot" -ErrorAction SilentlyContinue
        if ($task -and $task.Actions.Count -gt 0) {
            $tExec = ($task.Actions[0].Execute).Trim().Trim('"')
            if ($tExec -ieq $exePath) {
                Start-ScheduledTask -TaskName "LucDock_FastBoot" -ErrorAction SilentlyContinue
                Start-Sleep -Milliseconds 1200
                if (@(Get-Process -Name "LucDock" -ErrorAction SilentlyContinue).Count -gt 0) {
                    $launchedViaTask = $true
                    Add-PatchLog "Relaunched via LucDock_FastBoot task."
                } else {
                    Add-PatchLog "LucDock_FastBoot did not spawn process within 1.2s; falling back to Start-Process."
                }
            }
        }
    } catch {}

    if (-not $launchedViaTask -and (Test-Path -LiteralPath $exePath)) {
        Start-Process -FilePath $exePath -WorkingDirectory $baseDir
        Add-PatchLog "Relaunched directly via Start-Process."
    }

    # 9. Generous 5-second startup health check (prevents Win10 Defender cold-scan false rollbacks!)
    $alive = @()
    $waitDeadline = (Get-Date).AddSeconds(5.0)
    while ((Get-Date) -lt $waitDeadline) {
        $alive = @(Get-Process -Name "LucDock" -ErrorAction SilentlyContinue)
        if ($alive.Count -gt 0) { break }
        Start-Sleep -Milliseconds 250
    }
    if ($alive.Count -gt 0) {
        # Ensure it stays alive for 1.2s (no immediate crash)
        Start-Sleep -Milliseconds 1200
        $alive = @(Get-Process -Name "LucDock" -ErrorAction SilentlyContinue)
    }

    if ($alive.Count -eq 0 -and ((Test-Path -LiteralPath (Join-Path $backupDir "LucDock.exe")) -or (Test-Path -LiteralPath (Join-Path $backupDir "MacDock.exe")))) {
        Add-PatchLog "HEALTH CHECK FAILED -> Rolling back to previous version!"
        foreach ($bk in Get-ChildItem -LiteralPath $backupDir -File -ErrorAction SilentlyContinue) {
            Copy-FileWithRetry $bk.FullName (Join-Path $baseDir $bk.Name) 6
        }
        $rbExe = if (Test-Path -LiteralPath $exePath) { $exePath } else { $legacyExePath }
        Start-Process -FilePath $rbExe -WorkingDirectory $baseDir
        Flush-PatchLog $baseDir
        Show-Notice "New build failed startup check and was automatically rolled back to the previous working version.`nSee patch_last.log for details." $true
        exit 2
    }

    $verLine = if (-not [string]::IsNullOrWhiteSpace($oldVer) -and -not [string]::IsNullOrWhiteSpace($newVer)) {
        "Version: v$oldVer -> v$newVer"
    } elseif (-not [string]::IsNullOrWhiteSpace($newVer)) {
        "Version: v$newVer"
    } else { "" }

    $pidInfo = if ($alive.Count -gt 0) { "PID: " + $alive[0].Id } else { "" }
    Flush-PatchLog $baseDir
    Show-Notice ("LucDock patch applied successfully!`n" + $verLine + "  " + $pidInfo + "`nTarget folder: " + $baseDir + "`nUpdated files: " + $updatedCount + "`nAll your Dock apps, preferences & custom icons were preserved.") $false
}
catch {
    Add-PatchLog ("ERROR: " + $_.Exception.ToString())
    Flush-PatchLog $baseDir
    Show-Notice ("Patch update failed: " + $_.Exception.Message + "`nTarget folder: " + $baseDir) $true
    exit 1
}
finally {
    if (Test-Path -LiteralPath $stageDir) {
        Remove-Item -LiteralPath $stageDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
