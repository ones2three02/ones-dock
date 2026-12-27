param(
    [switch]$NoConfirm
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework

$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$dockExe = Join-Path $here 'LucDock.exe'
$legacyExe = Join-Path $here 'MacDock.exe'
$backupPath = Join-Path $here 'backup_local.json'

if (-not $NoConfirm) {
    $confirm = [System.Windows.MessageBox]::Show(
        "将退出 LucDock，移除开机自启，并还原 Windows 原生任务栏、桌面图标显示与安装前备份的资源管理器注册表项。`r`n（你的个人文件与本地配置 JSON 不会被删除）`r`n`r`n确定继续还原吗？",
        "确认还原 Windows 原始状态",
        [System.Windows.MessageBoxButton]::YesNo,
        [System.Windows.MessageBoxImage]::Warning
    )
    if ($confirm -ne [System.Windows.MessageBoxResult]::Yes) { exit 0 }
}

$restoreErrors = New-Object System.Collections.ArrayList
function Add-RestoreError([string]$step, $err) {
    $msg = if ($err -and $err.Exception) { $err.Exception.Message } else { [string]$err }
    [void]$restoreErrors.Add("${step}: $msg")
}

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class RestoreDeskWin32 {
    public delegate bool EP(IntPtr h, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Auto)] public static extern IntPtr FindWindow(string c, string t);
    [DllImport("user32.dll", CharSet = CharSet.Auto)] public static extern IntPtr FindWindowEx(IntPtr p, IntPtr a, string c, string t);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EP p, IntPtr l);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int nCmdShow);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("shell32.dll")] public static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);
    [DllImport("shell32.dll")] public static extern uint SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int left, top, right, bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct APPBARDATA {
        public int cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public int lParam;
    }

    public static bool SetDesktopIconsVisible(bool wantVisible) {
        IntPtr dv = IntPtr.Zero;
        IntPtr progman = FindWindow("Progman", null);
        if (progman != IntPtr.Zero) dv = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        if (dv == IntPtr.Zero) {
            EnumWindows((h, l) => {
                IntPtr d = FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (d != IntPtr.Zero) { dv = d; return false; }
                return true;
            }, IntPtr.Zero);
        }
        if (dv == IntPtr.Zero) return false;
        IntPtr lv = FindWindowEx(dv, IntPtr.Zero, "SysListView32", null);
        if (lv == IntPtr.Zero) return false;
        if (IsWindowVisible(lv) != wantVisible) {
            SendMessage(dv, 0x0111, new IntPtr(0x7402), IntPtr.Zero);
        }
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
        return IsWindowVisible(lv) == wantVisible;
    }

    public static void RestoreTaskbarState(bool autoHide) {
        IntPtr tray = FindWindow("Shell_TrayWnd", null);
        IntPtr sec = FindWindow("Shell_SecondaryTrayWnd", null);
        if (tray == IntPtr.Zero) return;
        ShowWindow(tray, 5); // SW_SHOW
        if (sec != IntPtr.Zero) ShowWindow(sec, 5);
        APPBARDATA abd = new APPBARDATA();
        abd.cbSize = Marshal.SizeOf(typeof(APPBARDATA));
        abd.hWnd = tray;
        abd.lParam = autoHide ? (0x1 | 0x2) : 0x2; // ABS_AUTOHIDE | ABS_ALWAYSONTOP or ABS_ALWAYSONTOP
        SHAppBarMessage(0x0000000A, ref abd); // ABM_SETSTATE
    }
}
'@

# 1. 尝试调用 LucDock --restore 优雅释放托盘桥接与任务栏
if (Test-Path -LiteralPath $dockExe) {
    try {
        $restoreProc = Start-Process -FilePath $dockExe -ArgumentList '--restore' -WorkingDirectory $here -PassThru
        if ($null -ne $restoreProc) {
            [void]$restoreProc.WaitForExit(5000)
            $restoreProc.Dispose()
        }
    } catch { Add-RestoreError "执行 LucDock --restore" $_ }
} elseif (Test-Path -LiteralPath $legacyExe) {
    try {
        $restoreProc = Start-Process -FilePath $legacyExe -ArgumentList '--restore' -WorkingDirectory $here -PassThru
        if ($null -ne $restoreProc) {
            [void]$restoreProc.WaitForExit(5000)
            $restoreProc.Dispose()
        }
    } catch { Add-RestoreError "执行 MacDock --restore" $_ }
}

foreach ($procName in @('LucDock', 'MacDock')) {
    try {
        $procs = @(Get-Process -Name $procName -ErrorAction SilentlyContinue)
        if ($procs.Count -gt 0) { $procs | Stop-Process -Force -ErrorAction Stop }
    } catch { Add-RestoreError "停止进程 $procName" $_ }
}

# 2. 清理开机自启计划任务与 Run 注册表项
foreach ($taskName in @('LucDock_FastBoot', 'MacDock_FastBoot')) {
    try {
        $t = Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
        if ($null -ne $t) { Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction Stop }
    } catch { Add-RestoreError "移除计划任务 $taskName" $_ }
}
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
if (Test-Path -LiteralPath $runKey) {
    foreach ($valName in @('LucDock_FastBoot', 'MacDock_FastBoot')) {
        try {
            $cur = Get-ItemProperty -LiteralPath $runKey -Name $valName -ErrorAction SilentlyContinue
            if ($null -ne $cur) { Remove-ItemProperty -LiteralPath $runKey -Name $valName -ErrorAction Stop }
        } catch { Add-RestoreError "清理自启注册表 $valName" $_ }
    }
}

# 3. 按备份精准恢复注册表（校验本机归属 + 仅恢复曾实际修改的项，不误删其他软件写入的 Serialize 值）
$advPath = 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Advanced'
$serKey  = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Serialize'
$restoreHide = 0
$restoreTaskbarAutoHide = $false
$backupLoaded = $false
$backupTrustedForThisMachine = $false

if (Test-Path -LiteralPath $backupPath) {
    try {
        $b = Get-Content -LiteralPath $backupPath -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($null -ne $b) {
            $backupLoaded = $true
            $hasId = ($b.PSObject.Properties['ComputerName']) -and (-not [string]::IsNullOrWhiteSpace([string]$b.ComputerName)) -and
                     ($b.PSObject.Properties['UserName']) -and (-not [string]::IsNullOrWhiteSpace([string]$b.UserName))
            $isOtherMachine = $hasId -and (($b.ComputerName -ne $env:COMPUTERNAME) -or ($b.UserName -ne $env:USERNAME))
            $isLegacyBackup = (-not $hasId) -and (($b.PSObject.Properties['HideIcons']) -or ($b.PSObject.Properties['UseCompactMode']) -or ($b.PSObject.Properties['TaskbarAl']))
            $backupTrustedForThisMachine = ($hasId -and (-not $isOtherMachine)) -or $isLegacyBackup

            if ($backupTrustedForThisMachine) {
                if ($b.PSObject.Properties['TaskbarAutoHide'] -and $null -ne $b.TaskbarAutoHide) {
                    $restoreTaskbarAutoHide = [bool]$b.TaskbarAutoHide
                } else {
                    $restoreTaskbarAutoHide = $false
                }
                if ($b.PSObject.Properties['HideIcons'] -and $null -ne $b.HideIcons) {
                    $restoreHide = [int]$b.HideIcons
                    Set-ItemProperty -LiteralPath $advPath -Name 'HideIcons' -Value $restoreHide -Type DWord -ErrorAction Stop
                }

                $shouldRestoreTweaks = $true
                if ($b.PSObject.Properties['AppliedExplorerTweaks'] -and $null -ne $b.AppliedExplorerTweaks) {
                    $shouldRestoreTweaks = [bool]$b.AppliedExplorerTweaks
                }
                if ($shouldRestoreTweaks) {
                    if ($b.PSObject.Properties['UseCompactMode'] -and $null -ne $b.UseCompactMode) { Set-ItemProperty -LiteralPath $advPath -Name 'UseCompactMode' -Value ([int]$b.UseCompactMode) -Type DWord -ErrorAction Stop }
                    if ($b.PSObject.Properties['LaunchTo'] -and $null -ne $b.LaunchTo)             { Set-ItemProperty -LiteralPath $advPath -Name 'LaunchTo' -Value ([int]$b.LaunchTo) -Type DWord -ErrorAction Stop }
                    if ($b.PSObject.Properties['HideFileExt'] -and $null -ne $b.HideFileExt)       { Set-ItemProperty -LiteralPath $advPath -Name 'HideFileExt' -Value ([int]$b.HideFileExt) -Type DWord -ErrorAction Stop }
                    if ($b.PSObject.Properties['TaskbarAl'] -and $null -ne $b.TaskbarAl)           { Set-ItemProperty -LiteralPath $advPath -Name 'TaskbarAl' -Value ([int]$b.TaskbarAl) -Type DWord -ErrorAction Stop }

                    if ($b.PSObject.Properties['HadSerializeKey'] -and (Test-Path -LiteralPath $serKey)) {
                        if ($b.PSObject.Properties['StartupDelayInMSec'] -and $null -ne $b.StartupDelayInMSec) {
                            Set-ItemProperty -LiteralPath $serKey -Name 'StartupDelayInMSec' -Value ([int]$b.StartupDelayInMSec) -Type DWord -ErrorAction Stop
                        } else {
                            if ($null -ne (Get-ItemProperty -LiteralPath $serKey -Name 'StartupDelayInMSec' -ErrorAction SilentlyContinue)) {
                                Remove-ItemProperty -LiteralPath $serKey -Name 'StartupDelayInMSec' -ErrorAction Stop
                            }
                        }
                        if ($b.PSObject.Properties['WaitForIdleState'] -and $null -ne $b.WaitForIdleState) {
                            Set-ItemProperty -LiteralPath $serKey -Name 'WaitForIdleState' -Value ([int]$b.WaitForIdleState) -Type DWord -ErrorAction Stop
                        } else {
                            if ($null -ne (Get-ItemProperty -LiteralPath $serKey -Name 'WaitForIdleState' -ErrorAction SilentlyContinue)) {
                                Remove-ItemProperty -LiteralPath $serKey -Name 'WaitForIdleState' -ErrorAction Stop
                            }
                        }
                        # 仅当原本不存在 Serialize 且当前没有任何其他值或子项时才安全删除空项
                        if (-not [bool]$b.HadSerializeKey) {
                            $item = Get-Item -LiteralPath $serKey -ErrorAction SilentlyContinue
                            if ($null -ne $item -and $item.ValueCount -eq 0 -and $item.SubKeyCount -eq 0) {
                                Remove-Item -LiteralPath $serKey -Force -ErrorAction Stop
                            }
                        }
                    }
                }
            } else {
                # 明确属于其他电脑/用户的快照：仅安全恢复桌面图标显示与非隐藏任务栏，避免用其他电脑的配置覆盖本机资源管理器注册表
                Set-ItemProperty -LiteralPath $advPath -Name 'HideIcons' -Value 0 -Type DWord -ErrorAction Stop
                Add-RestoreError "核验 backup_local.json 归属" "检测到来自其他电脑/用户的备份（$($b.ComputerName)\$($b.UserName)），已跳过资源管理器注册表覆盖，仅安全恢复任务栏、自启与桌面图标显示"
            }
        }
    } catch {
        Add-RestoreError "读取或恢复 backup_local.json" $_
        try { Set-ItemProperty -LiteralPath $advPath -Name 'HideIcons' -Value 0 -Type DWord -ErrorAction Stop } catch { Add-RestoreError "兜底恢复桌面图标注册表" $_ }
    }
} else {
    try { Set-ItemProperty -LiteralPath $advPath -Name 'HideIcons' -Value 0 -Type DWord -ErrorAction Stop } catch { Add-RestoreError "恢复桌面图标注册表" $_ }
}

# 4. 恢复任务栏原始自动隐藏状态与桌面图标可见性
try {
    [RestoreDeskWin32]::RestoreTaskbarState($restoreTaskbarAutoHide)
} catch { Add-RestoreError "恢复任务栏状态" $_ }

try {
    $deskOk = [RestoreDeskWin32]::SetDesktopIconsVisible($restoreHide -eq 0)
    if (-not $deskOk) {
        Add-RestoreError "刷新桌面图标显示" "未能在当前 Explorer 窗口中即时切换桌面图标，请注销或重启资源管理器确认"
    }
} catch { Add-RestoreError "刷新桌面图标显示" $_ }

# 5. 归档本次快照，避免下次重装继续沿用过期备份
if ($backupLoaded -and $restoreErrors.Count -eq 0 -and (Test-Path -LiteralPath $backupPath)) {
    try {
        Move-Item -LiteralPath $backupPath -Destination (Join-Path $here 'backup_local.restored.json') -Force -ErrorAction Stop
    } catch {}
}

if ($restoreErrors.Count -eq 0) {
    [System.Windows.MessageBox]::Show("已退出 LucDock 并完整恢复本机原始任务栏、自启动与桌面图标设置。", "还原完成", "OK", "Information") | Out-Null
} else {
    $detail = ($restoreErrors.ToArray() -join "`r`n• ")
    [System.Windows.MessageBox]::Show(
        "已执行还原流程，但以下项存在异常（请查看并酌情手动核对）：`r`n`r`n• $detail",
        "还原完成（含部分警告）",
        "OK",
        "Warning"
    ) | Out-Null
    exit 2
}
