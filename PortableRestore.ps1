$ErrorActionPreference = 'SilentlyContinue'
Add-Type -AssemblyName PresentationFramework

$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$dockExe = Join-Path $here 'LucDock.exe'
$legacyExe = Join-Path $here 'MacDock.exe'
$backupPath = Join-Path $here 'backup_local.json'

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class RestoreDeskWin32 {
    public delegate bool EP(IntPtr h, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Auto)] public static extern IntPtr FindWindow(string c, string t);
    [DllImport("user32.dll", CharSet = CharSet.Auto)] public static extern IntPtr FindWindowEx(IntPtr p, IntPtr a, string c, string t);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EP p, IntPtr l);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("shell32.dll")] public static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

    public static void SetDesktopIconsVisible(bool wantVisible) {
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
        if (dv != IntPtr.Zero) {
            IntPtr lv = FindWindowEx(dv, IntPtr.Zero, "SysListView32", null);
            if (lv != IntPtr.Zero && IsWindowVisible(lv) != wantVisible) {
                SendMessage(dv, 0x0111, new IntPtr(0x7402), IntPtr.Zero);
            }
        }
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
    }
}
'@

if (Test-Path -LiteralPath $dockExe) {
    try {
        $restoreProc = Start-Process -FilePath $dockExe -ArgumentList '--restore' -WorkingDirectory $here -PassThru -ErrorAction SilentlyContinue
        if ($null -ne $restoreProc) {
            [void]$restoreProc.WaitForExit(5000)
            $restoreProc.Dispose()
        }
    } catch {}
} elseif (Test-Path -LiteralPath $legacyExe) {
    try {
        $restoreProc = Start-Process -FilePath $legacyExe -ArgumentList '--restore' -WorkingDirectory $here -PassThru -ErrorAction SilentlyContinue
        if ($null -ne $restoreProc) {
            [void]$restoreProc.WaitForExit(5000)
            $restoreProc.Dispose()
        }
    } catch {}
}
Stop-Process -Name LucDock -Force -ErrorAction SilentlyContinue
Stop-Process -Name MacDock -Force -ErrorAction SilentlyContinue
Unregister-ScheduledTask -TaskName 'LucDock_FastBoot' -Confirm:$false -ErrorAction SilentlyContinue
Unregister-ScheduledTask -TaskName 'MacDock_FastBoot' -Confirm:$false -ErrorAction SilentlyContinue
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
if (Test-Path -LiteralPath $runKey) {
    Remove-ItemProperty -LiteralPath $runKey -Name 'LucDock_FastBoot' -ErrorAction SilentlyContinue
    Remove-ItemProperty -LiteralPath $runKey -Name 'MacDock_FastBoot' -ErrorAction SilentlyContinue
}

$advPath = 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Advanced'
$serKey  = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Serialize'
$restoreHide = 0
if (Test-Path -LiteralPath $backupPath) {
    try {
        $b = Get-Content -LiteralPath $backupPath -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($null -ne $b) {
            if ($null -ne $b.HideIcons)      { $restoreHide = [int]$b.HideIcons; Set-ItemProperty -LiteralPath $advPath -Name 'HideIcons' -Value $restoreHide -Type DWord }
            if ($null -ne $b.UseCompactMode) { Set-ItemProperty -LiteralPath $advPath -Name 'UseCompactMode' -Value ([int]$b.UseCompactMode) -Type DWord }
            if ($null -ne $b.LaunchTo)       { Set-ItemProperty -LiteralPath $advPath -Name 'LaunchTo' -Value ([int]$b.LaunchTo) -Type DWord }
            if ($null -ne $b.HideFileExt)    { Set-ItemProperty -LiteralPath $advPath -Name 'HideFileExt' -Value ([int]$b.HideFileExt) -Type DWord }
            if ($null -ne $b.TaskbarAl)      { Set-ItemProperty -LiteralPath $advPath -Name 'TaskbarAl' -Value ([int]$b.TaskbarAl) -Type DWord }

            if ($b.PSObject.Properties['HadSerializeKey']) {
                if (-not [bool]$b.HadSerializeKey) {
                    if (Test-Path -LiteralPath $serKey) { Remove-Item -LiteralPath $serKey -Recurse -Force -ErrorAction SilentlyContinue }
                } elseif (Test-Path -LiteralPath $serKey) {
                    if ($null -ne $b.StartupDelayInMSec) { Set-ItemProperty -LiteralPath $serKey -Name 'StartupDelayInMSec' -Value ([int]$b.StartupDelayInMSec) -Type DWord }
                    else { Remove-ItemProperty -LiteralPath $serKey -Name 'StartupDelayInMSec' -ErrorAction SilentlyContinue }
                    if ($null -ne $b.WaitForIdleState) { Set-ItemProperty -LiteralPath $serKey -Name 'WaitForIdleState' -Value ([int]$b.WaitForIdleState) -Type DWord }
                    else { Remove-ItemProperty -LiteralPath $serKey -Name 'WaitForIdleState' -ErrorAction SilentlyContinue }
                }
            }
        }
    } catch {
        Set-ItemProperty -LiteralPath $advPath -Name 'HideIcons' -Value 0 -Type DWord
    }
} else {
    Set-ItemProperty -LiteralPath $advPath -Name 'HideIcons' -Value 0 -Type DWord
}

[RestoreDeskWin32]::SetDesktopIconsVisible($restoreHide -eq 0)

[System.Windows.MessageBox]::Show("已退出 LucDock 并完整恢复本机原始任务栏与桌面图标显示。", "还原完成", "OK", "Information") | Out-Null
