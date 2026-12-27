# ==============================================================================
# LucDock 新电脑一键安装与全盘零预设应用自动发现引擎（适用于任意 Windows 10/11 电脑）
# 核心特性：
#  1. 零预设特定软件名单：绝不检查新电脑里有没有作者电脑上的特定软件，而是直接全盘
#     识别该用户电脑里真实安装的全部软件（传统桌面应用 + 微软商店 MSIX/UWP + 绿色软件）！
#  2. 底栏（Dock）原生习惯无缝承接：自动读取用户自己原本固定在 Windows 任务栏的常用应用
#     （User Pinned\TaskBar），外加「此电脑」「回收站」，装完即是他最顺手的专属底栏！
#  3. 启动台（全部应用）全量无上限收录：通过 7 源联合发现 + 严格 PFN/EXE 智能去重 +
#     自动中文分类，把本机全部已装软件完整整理进启动台（零重复、零坏图标、零卸载项杂音）！
#  4. 即时无重启隐藏原生桌面图标 + 默认开启全新「桌面文件专区」，开机零延迟自启！
# ==============================================================================
param(
    [switch]$NoPrompt,
    [switch]$SkipExplorerTweaks,
    [switch]$ReapplyOnly,
    [switch]$ResetConfig
)
$ErrorActionPreference = 'SilentlyContinue'
Add-Type -AssemblyName PresentationFramework

$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$dockExe = Join-Path $here 'LucDock.exe'
$appsPath = Join-Path $here 'apps.json'
$prefsPath = Join-Path $here 'prefs.json'
$backupPath = Join-Path $here 'backup_local.json'

function Show-SetupMessage {
    param(
        [string]$Message,
        [string]$Title = "LucDock 安装提示",
        [string]$Icon = "Information"
    )
    if ($NoPrompt) {
        if ($Icon -eq 'Error') { Write-Error $Message } else { Write-Host $Message }
    } else {
        [System.Windows.MessageBox]::Show($Message, $Title, "OK", $Icon) | Out-Null
    }
}

if (-not (Test-Path -LiteralPath $dockExe)) {
    Show-SetupMessage -Message "找不到 LucDock.exe，请确保已完整解压整个压缩包后再运行。" -Title "安装提示" -Icon "Error"
    exit 1
}

if ($ReapplyOnly -and $ResetConfig) {
    Show-SetupMessage -Message "参数冲突：-ReapplyOnly（仅重应用并保留配置）与 -ResetConfig（重置全部配置）互斥，不能同时传入。" -Title "参数错误" -Icon "Error"
    exit 1
}

function Backup-JsonConfigVerified {
    param(
        [Parameter(Mandatory = $true)][string]$SourcePath,
        [Parameter(Mandatory = $true)][string]$BackupPath
    )
    if (-not (Test-Path -LiteralPath $SourcePath)) { return $true }
    $srcInfo = Get-Item -LiteralPath $SourcePath -ErrorAction Stop
    $srcRaw = [System.IO.File]::ReadAllText($SourcePath, [System.Text.Encoding]::UTF8)
    $srcJsonValid = $false
    try {
        $null = $srcRaw | ConvertFrom-Json
        $srcJsonValid = $true
    } catch {}

    Copy-Item -LiteralPath $SourcePath -Destination $BackupPath -Force -ErrorAction Stop
    if (-not (Test-Path -LiteralPath $BackupPath)) {
        throw "备份文件未创建: $BackupPath"
    }
    $bakInfo = Get-Item -LiteralPath $BackupPath -ErrorAction Stop
    if ($bakInfo.Length -ne $srcInfo.Length) {
        throw "备份文件大小校验失败（源=$($srcInfo.Length)B，备份=$($bakInfo.Length)B）: $BackupPath"
    }
    $bakRaw = [System.IO.File]::ReadAllText($BackupPath, [System.Text.Encoding]::UTF8)
    if ($srcJsonValid) {
        $null = $bakRaw | ConvertFrom-Json
    }
    return $true
}

if (-not $NoPrompt) {
    $hasExistingCfg = (Test-Path -LiteralPath $appsPath) -or (Test-Path -LiteralPath $prefsPath)
    $promptBody = if ($ReapplyOnly -or ($hasExistingCfg -and -not $ResetConfig)) {
        "将重新应用 LucDock 美化设置、刷新开机自启路径并隐藏原生桌面图标：`r`n`r`n• 保留你现有的 apps.json 与 prefs.json 全部个性化配置（不会覆盖 Dock 顺序、自定义图标或语言设置）`r`n• 隐藏原生桌面图标并刷新开机自启计划任务`r`n• 如需重新全盘扫描软件并重置默认配置，请传入 -ResetConfig 参数`r`n`r`n是否立即继续？"
    } else {
        "将在当前电脑部署并全自动识别你的全部已装软件：`r`n`r`n• 直接识别你电脑里的全部桌面软件、微软商店应用与绿色程序（零预设名单）`r`n• 自动承接你原本固定在 Windows 任务栏的常用应用到底部 Dock`r`n• 隐藏原生桌面图标并开启「桌面文件专区」（零文件删除，已自动备份至 backup_local.json 随时可还原）`r`n• 调整资源管理器偏好（显示扩展名、紧凑模式、此电脑默认打开、居中任务栏及启动延迟优化；传 -SkipExplorerTweaks 可跳过）`r`n• 配置零延迟开机自启与全刷新率 VSync 自适应（60–360Hz+）`r`n`r`n是否立即开始？"
    }
    $ans = [System.Windows.MessageBox]::Show(
        $promptBody,
        "LucDock 部署与美化设置",
        [System.Windows.MessageBoxButton]::YesNo,
        [System.Windows.MessageBoxImage]::Question
    )
    if ($ans -ne [System.Windows.MessageBoxResult]::Yes) { exit 0 }
}

# Win32 助手：即时控制桌面图标显隐（WM_COMMAND 0x7402）+ KnownFolder GUID 展开
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class PortableWin32 {
    public delegate bool EP(IntPtr h, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Auto)] public static extern IntPtr FindWindow(string c, string t);
    [DllImport("user32.dll", CharSet = CharSet.Auto)] public static extern IntPtr FindWindowEx(IntPtr p, IntPtr a, string c, string t);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EP p, IntPtr l);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("shell32.dll")] public static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);
    [DllImport("shell32.dll")] public static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint flags, IntPtr tok, out IntPtr ppsz);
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

    public static bool IsTaskbarAutoHide() {
        try {
            APPBARDATA abd = new APPBARDATA();
            abd.cbSize = Marshal.SizeOf(typeof(APPBARDATA));
            abd.hWnd = FindWindow("Shell_TrayWnd", null);
            uint state = SHAppBarMessage(0x00000004, ref abd); // ABM_GETSTATE
            return (state & 0x1) != 0; // ABS_AUTOHIDE
        } catch { return false; }
    }

    public static IntPtr FindDesktopDefView() {
        IntPtr progman = FindWindow("Progman", null);
        if (progman != IntPtr.Zero) {
            IntPtr dv = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (dv != IntPtr.Zero) return dv;
        }
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, l) => {
            IntPtr dv = FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (dv != IntPtr.Zero) { found = dv; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    public static bool SetDesktopIconsHidden(bool wantHidden) {
        IntPtr dv = FindDesktopDefView();
        if (dv == IntPtr.Zero) return false;
        IntPtr lv = FindWindowEx(dv, IntPtr.Zero, "SysListView32", null);
        if (lv == IntPtr.Zero) return false;
        bool isVis = IsWindowVisible(lv);
        if ((wantHidden && isVis) || (!wantHidden && !isVis)) {
            SendMessage(dv, 0x0111, new IntPtr(0x7402), IntPtr.Zero);
        }
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
        return IsWindowVisible(lv) == (!wantHidden);
    }

    public static string ExpandKnownFolder(string raw) {
        if (string.IsNullOrWhiteSpace(raw)) return raw;
        string s = raw.Trim().Trim('"');
        if (s.Length > 38 && s[0] == '{' && s.IndexOf('}') == 37) {
            try {
                Guid g = new Guid(s.Substring(0, 38));
                IntPtr ptr;
                if (SHGetKnownFolderPath(g, 0, IntPtr.Zero, out ptr) == 0 && ptr != IntPtr.Zero) {
                    try {
                        string dir = Marshal.PtrToStringUni(ptr);
                        string rest = s.Substring(38).TrimStart('\\', '/');
                        return string.IsNullOrEmpty(rest) ? dir : System.IO.Path.Combine(dir, rest);
                    } finally { Marshal.FreeCoTaskMem(ptr); }
                }
            } catch {}
        }
        return s;
    }
}
'@

# 1. 保存/迁移/增量补录本机原始桌面与任务栏快照
#    - 情况 A（本机已有快照）：保留初始 HideIcons/TaskbarAutoHide；若之前跳过资源管理器偏好而本次首次启用，修改前补录真实原值
#    - 情况 B（旧版无 ComputerName/UserName 快照）：绝不用当前已美化状态覆盖，保留原始字段并迁移补齐归属信息
#    - 情况 C（明确属于其他电脑/用户的快照）：归档后重新捕获本机初始状态
$advPath = 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Advanced'
$serKey  = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Serialize'
$applyExplorerTweaks = (-not $SkipExplorerTweaks) -and (-not $ReapplyOnly)
$advCur = Get-ItemProperty -LiteralPath $advPath -ErrorAction SilentlyContinue
$hadSerKey = Test-Path -LiteralPath $serKey
$serCur = if ($hadSerKey) { Get-ItemProperty -LiteralPath $serKey -ErrorAction SilentlyContinue } else { $null }
$utf8NoBomInit = New-Object System.Text.UTF8Encoding($false)

$backupAction = 'create'
$existingBak = $null
if (Test-Path -LiteralPath $backupPath) {
    try {
        $existingBak = Get-Content -LiteralPath $backupPath -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($null -eq $existingBak) {
            $backupAction = 'create'
        } else {
            $hasIdentity = ($existingBak.PSObject.Properties['ComputerName']) -and (-not [string]::IsNullOrWhiteSpace([string]$existingBak.ComputerName)) -and
                           ($existingBak.PSObject.Properties['UserName']) -and (-not [string]::IsNullOrWhiteSpace([string]$existingBak.UserName))
            if (-not $hasIdentity) {
                $hasLegacyFields = ($existingBak.PSObject.Properties['HideIcons']) -or ($existingBak.PSObject.Properties['UseCompactMode']) -or ($existingBak.PSObject.Properties['TaskbarAl'])
                if ($hasLegacyFields) {
                    $backupAction = 'migrate_legacy'
                } else {
                    $backupAction = 'create'
                }
            } elseif (($existingBak.ComputerName -eq $env:COMPUTERNAME) -and ($existingBak.UserName -eq $env:USERNAME)) {
                $backupAction = 'keep_or_upgrade'
            } else {
                Copy-Item -LiteralPath $backupPath -Destination (Join-Path $here 'backup_local.other_pc.json') -Force -ErrorAction SilentlyContinue
                $backupAction = 'create'
            }
        }
    } catch {
        Copy-Item -LiteralPath $backupPath -Destination (Join-Path $here 'backup_local.corrupt.json') -Force -ErrorAction SilentlyContinue
        $backupAction = 'create'
    }
}

if ($backupAction -eq 'migrate_legacy') {
    $legacyBakCopy = Join-Path $here 'backup_local.legacy.json'
    if (-not (Test-Path -LiteralPath $legacyBakCopy)) {
        Copy-Item -LiteralPath $backupPath -Destination $legacyBakCopy -Force -ErrorAction SilentlyContinue
    }
    $legacyAppliedTweaks = $true
    if ($existingBak.PSObject.Properties['AppliedExplorerTweaks'] -and $null -ne $existingBak.AppliedExplorerTweaks) {
        $legacyAppliedTweaks = [bool]$existingBak.AppliedExplorerTweaks
    }
    $migratedAppliedTweaks = $legacyAppliedTweaks -or $applyExplorerTweaks
    $migratedTaskbarAutoHide = if ($existingBak.PSObject.Properties['TaskbarAutoHide'] -and $null -ne $existingBak.TaskbarAutoHide) {
        [bool]$existingBak.TaskbarAutoHide
    } else {
        # 旧版快照未记录任务栏自动隐藏原值；绝不抓取当前已被旧版 LucDock 开启的自动隐藏状态
        $false
    }
    $migrated = [ordered]@{
        SchemaVersion         = 2
        ComputerName          = $env:COMPUTERNAME
        UserName              = $env:USERNAME
        CapturedAtUtc         = (Get-Date).ToUniversalTime().ToString('o')
        LegacyMigrated        = $true
        AppliedExplorerTweaks = [bool]$migratedAppliedTweaks
        TaskbarAutoHide       = [bool]$migratedTaskbarAutoHide
        HideIcons             = if ($existingBak.PSObject.Properties['HideIcons'] -and $null -ne $existingBak.HideIcons) { [int]$existingBak.HideIcons } else { 0 }
        UseCompactMode        = if ($existingBak.PSObject.Properties['UseCompactMode'] -and $null -ne $existingBak.UseCompactMode) { [int]$existingBak.UseCompactMode } elseif ($null -ne $advCur -and $null -ne $advCur.UseCompactMode) { [int]$advCur.UseCompactMode } else { 0 }
        LaunchTo              = if ($existingBak.PSObject.Properties['LaunchTo'] -and $null -ne $existingBak.LaunchTo) { [int]$existingBak.LaunchTo } elseif ($null -ne $advCur -and $null -ne $advCur.LaunchTo) { [int]$advCur.LaunchTo } else { 0 }
        HideFileExt           = if ($existingBak.PSObject.Properties['HideFileExt'] -and $null -ne $existingBak.HideFileExt) { [int]$existingBak.HideFileExt } elseif ($null -ne $advCur -and $null -ne $advCur.HideFileExt) { [int]$advCur.HideFileExt } else { 1 }
        TaskbarAl             = if ($existingBak.PSObject.Properties['TaskbarAl'] -and $null -ne $existingBak.TaskbarAl) { [int]$existingBak.TaskbarAl } elseif ($null -ne $advCur -and $null -ne $advCur.TaskbarAl) { [int]$advCur.TaskbarAl } else { 1 }
        HadSerializeKey       = if ($existingBak.PSObject.Properties['HadSerializeKey'] -and $null -ne $existingBak.HadSerializeKey) { [bool]$existingBak.HadSerializeKey } else { [bool]$hadSerKey }
        StartupDelayInMSec    = if ($existingBak.PSObject.Properties['StartupDelayInMSec']) { $existingBak.StartupDelayInMSec } elseif ($null -ne $serCur -and $null -ne $serCur.StartupDelayInMSec) { [int]$serCur.StartupDelayInMSec } else { $null }
        WaitForIdleState      = if ($existingBak.PSObject.Properties['WaitForIdleState']) { $existingBak.WaitForIdleState } elseif ($null -ne $serCur -and $null -ne $serCur.WaitForIdleState) { [int]$serCur.WaitForIdleState } else { $null }
    }
    [System.IO.File]::WriteAllText($backupPath, ($migrated | ConvertTo-Json), $utf8NoBomInit)
} elseif ($backupAction -eq 'keep_or_upgrade') {
    $prevAppliedTweaks = $true
    if ($existingBak.PSObject.Properties['AppliedExplorerTweaks'] -and $null -ne $existingBak.AppliedExplorerTweaks) {
        $prevAppliedTweaks = [bool]$existingBak.AppliedExplorerTweaks
    }
    # 之前跳过过资源管理器修改（AppliedExplorerTweaks=false），本次首次启用 -> 修改前补录真实原始字段并更新标记
    if ($applyExplorerTweaks -and (-not $prevAppliedTweaks)) {
        $upgraded = [ordered]@{
            SchemaVersion         = 2
            ComputerName          = [string]$existingBak.ComputerName
            UserName              = [string]$existingBak.UserName
            CapturedAtUtc         = if ($existingBak.PSObject.Properties['CapturedAtUtc'] -and $existingBak.CapturedAtUtc) { [string]$existingBak.CapturedAtUtc } else { (Get-Date).ToUniversalTime().ToString('o') }
            TweaksCapturedAtUtc   = (Get-Date).ToUniversalTime().ToString('o')
            LegacyMigrated        = if ($existingBak.PSObject.Properties['LegacyMigrated']) { [bool]$existingBak.LegacyMigrated } else { $false }
            AppliedExplorerTweaks = $true
            TaskbarAutoHide       = if ($existingBak.PSObject.Properties['TaskbarAutoHide'] -and $null -ne $existingBak.TaskbarAutoHide) { [bool]$existingBak.TaskbarAutoHide } else { $false }
            HideIcons             = if ($existingBak.PSObject.Properties['HideIcons'] -and $null -ne $existingBak.HideIcons) { [int]$existingBak.HideIcons } else { 0 }
            UseCompactMode        = if ($null -ne $advCur -and $null -ne $advCur.UseCompactMode) { [int]$advCur.UseCompactMode } else { 0 }
            LaunchTo              = if ($null -ne $advCur -and $null -ne $advCur.LaunchTo) { [int]$advCur.LaunchTo } else { 0 }
            HideFileExt           = if ($null -ne $advCur -and $null -ne $advCur.HideFileExt) { [int]$advCur.HideFileExt } else { 1 }
            TaskbarAl             = if ($null -ne $advCur -and $null -ne $advCur.TaskbarAl) { [int]$advCur.TaskbarAl } else { 1 }
            HadSerializeKey       = [bool]$hadSerKey
            StartupDelayInMSec    = if ($null -ne $serCur -and $null -ne $serCur.StartupDelayInMSec) { [int]$serCur.StartupDelayInMSec } else { $null }
            WaitForIdleState      = if ($null -ne $serCur -and $null -ne $serCur.WaitForIdleState) { [int]$serCur.WaitForIdleState } else { $null }
        }
        [System.IO.File]::WriteAllText($backupPath, ($upgraded | ConvertTo-Json), $utf8NoBomInit)
    }
} else {
    $snapJson = [ordered]@{
        SchemaVersion         = 2
        ComputerName          = $env:COMPUTERNAME
        UserName              = $env:USERNAME
        CapturedAtUtc         = (Get-Date).ToUniversalTime().ToString('o')
        LegacyMigrated        = $false
        AppliedExplorerTweaks = [bool]$applyExplorerTweaks
        TaskbarAutoHide       = [bool][PortableWin32]::IsTaskbarAutoHide()
        HideIcons             = if ($null -ne $advCur -and $null -ne $advCur.HideIcons) { [int]$advCur.HideIcons } else { 0 }
        UseCompactMode        = if ($null -ne $advCur -and $null -ne $advCur.UseCompactMode) { [int]$advCur.UseCompactMode } else { 0 }
        LaunchTo              = if ($null -ne $advCur -and $null -ne $advCur.LaunchTo) { [int]$advCur.LaunchTo } else { 0 }
        HideFileExt           = if ($null -ne $advCur -and $null -ne $advCur.HideFileExt) { [int]$advCur.HideFileExt } else { 1 }
        TaskbarAl             = if ($null -ne $advCur -and $null -ne $advCur.TaskbarAl) { [int]$advCur.TaskbarAl } else { 1 }
        HadSerializeKey       = [bool]$hadSerKey
        StartupDelayInMSec    = if ($null -ne $serCur -and $null -ne $serCur.StartupDelayInMSec) { [int]$serCur.StartupDelayInMSec } else { $null }
        WaitForIdleState      = if ($null -ne $serCur -and $null -ne $serCur.WaitForIdleState) { [int]$serCur.WaitForIdleState } else { $null }
    } | ConvertTo-Json
    [System.IO.File]::WriteAllText($backupPath, $snapJson, $utf8NoBomInit)
}

# 2. 停止旧实例并清理旧机器缓存（使用 -LiteralPath 兼容含方括号/空格目录名）
Stop-Process -Name LucDock -Force -ErrorAction SilentlyContinue
Stop-Process -Name MacDock -Force -ErrorAction SilentlyContinue
$cacheDir = Join-Path $here 'cache'
if (Test-Path -LiteralPath $cacheDir) {
    Get-ChildItem -LiteralPath $cacheDir -Filter '*.png' -File -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue
}

# ==============================================================================
# 3. 7 源全盘零预设自动应用发现引擎（仅首次安装或显式 -ResetConfig 时生成 apps.json）
# ==============================================================================
$shouldScanApps = (-not $ReapplyOnly) -and ($ResetConfig -or -not (Test-Path -LiteralPath $appsPath))
$discovered = New-Object System.Collections.ArrayList
$dockList = New-Object System.Collections.ArrayList
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
if ($shouldScanApps) {
Write-Host "正在全盘扫描并自动识别本机已安装的全部软件..." -ForegroundColor Cyan

# 仅过滤卸载器、运行库、驱动服务、系统诊断工具等非用户软件杂音
$junkNamePattern = '(?i)(卸载|Uninstall|Helper|Updater|Upgrade|Crash\s?Report|Setup|Installer|Redistributable|Runtime|SDK|Driver|Hotfix|Language Pack|Framework|\.NET|Visual C\+\+|Windows App Runtime|WebView2|Bonjour|DirectX|Vulkan|OpenAL|PhysX|MSXML|Help|帮助文档|Manual|ReadMe|Documentation|Release Notes|License|Website|官方网站|Command Prompt|Developer PowerShell|Developer Command|Bug Report|Diagnostic|诊断|修复工具|Repair|配置向导|向导|Service|Daemon|Overlay|Monitor Service|Core Services|Windows PowerShell|PowerShell ISE|注册表编辑器|资源监视器|性能监视器|事件查看器|组件服务|磁盘清理|碎片整理|系统信息|系统配置|内存诊断|恢复驱动器|数据源|ODBC|字符映射表|步骤记录器|快速助手|反馈中心|获取帮助|入门|提示|Narrator|讲述人|放大镜|屏幕键盘|语音识别|远程桌面连接|Windows 传真|Media Player Legacy|写字板|WordPad|Internet Explorer|3D 查看器|Live Captions|Mixed Reality|Cortana|LucDock|MacDock|一键还原|一键恢复)'
$junkExePattern  = '(?i)(unins|setup|update|upgrader|crash|helper|service|daemon|agent|elevat|report|installer|repair|vcredist|dxsetup|msiexec|regedit|mmc|cmd|powershell|conhost|rundll32|werfault|lucdock|macdock)'

$wsh = New-Object -ComObject WScript.Shell
$discovered = New-Object System.Collections.ArrayList
$seenKeys = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)

function Get-StableDedupKeys {
    param([string]$Name, [string]$Path, [string]$TargetExe)
    $keys = @()
    $cleanName = ($Name.Trim().ToLowerInvariant() -replace '[\s\-_\(\)（）]+', '')
    if ($cleanName.Length -ge 2) { $keys += "name:$cleanName" }

    if ($Path -and $Path -match '^shell:AppsFolder\\([^!]+)!') {
        $pfn = $Matches[1].ToLowerInvariant()
        $keys += "pfn:$pfn"
    }
    elseif ($TargetExe -and $TargetExe -match '\\WindowsApps\\([^\\]+)\\') {
        $pkg = $Matches[1]
        $parts = $pkg -split '_'
        if ($parts.Length -ge 2) {
            $pfnGuess = ($parts[0] + '_' + $parts[$parts.Length - 1]).ToLowerInvariant()
            $keys += "pfn:$pfnGuess"
        }
    }

    $exeRef = if ($TargetExe -and $TargetExe -match '\.exe$') { $TargetExe } elseif ($Path -and $Path -match '\.exe$') { $Path } else { '' }
    if ($exeRef) {
        $stem = ([System.IO.Path]::GetFileNameWithoutExtension($exeRef)).ToLowerInvariant()
        # 浏览器网页应用快捷方式共用 chrome.exe / msedge.exe，不能按浏览器 exe 去重；但浏览器本体（Google Chrome / Chrome / Microsoft Edge / Edge）统一去重
        if ($stem -in @('chrome', 'msedge')) {
            if ($cleanName -in @('chrome', 'googlechrome')) { $keys += 'browser:chrome' }
            elseif ($cleanName -in @('edge', 'microsoftedge', 'msedge')) { $keys += 'browser:edge' }
        } elseif ($stem -notin @('chrome_proxy', 'msedge_proxy', 'explorer', 'applicationframehost', 'wwahost', 'javaw', 'java', 'python', 'pythonw', 'electron', 'launcher')) {
            $keys += "exe:$stem"
        }
    }
    return $keys
}

function Guess-AppCategory {
    param([string]$Name, [string]$Path)
    $n = ($Name + ' ' + $Path).ToLowerInvariant()
    if ($n -match 'chrome|msedge|\bedge\b|firefox|brave|opera|vivaldi|arc|浏览器|browser|centbrowser|360se|qqbrowser|quark') { return '浏览器' }
    if ($n -match '微信|wechat|weixin|企业微信|wxwork|\bqq\b|\btim\b|钉钉|dingtalk|飞书|feishu|lark|腾讯会议|wemeet|discord|telegram|kook|slack|teams|zoom|skype|whatsapp|line|signal|yy语音') { return '社交' }
    if ($n -match 'visual studio|vs code|\\code\.exe|cursor|antigravity|windsurf|jetbrains|idea|pycharm|webstorm|clion|goland|rider|android studio|eclipse|sublime|notepad\+\+|git|github|docker|postman|apifox|xshell|mobaxterm|finalshell|navicat|dbeaver|vmware|virtualbox|chatgpt|deepseek|gemini|claude|copilot|ollama|lm studio|anaconda|matlab|solidworks|autocad|cad|keil|vivado|unity|unreal|godot|blender') { return 'AI与开发' }
    if ($n -match '\bword\b|\bexcel\b|powerpoint|outlook|onenote|access|publisher|visio|wps|office|photoshop|premiere|after effects|illustrator|indesign|lightroom|audition|acrobat|figma|sketch|canva|剪映|jianying|capcut|davinci|obs studio|obs64|notion|obsidian|typora|xmind|mindmaster|draw\.io|muse|zotero|cajviewer|foxit|pdf|libreoffice') { return '创作与办公' }
    if ($n -match 'steam|epic games|wegame|battle\.net|ubisoft|ea app|origin|gog galaxy|xbox|minecraft|pcl|hmcl|lunar|原神|genshin|米哈游|hoyoverse|崩坏|星穹|绝区零|鸣潮|riot|valorant|league|5e|faceit|perfect world|spotify|qq音乐|qqmusic|网易云|cloudmusic|酷狗|酷我|汽水音乐|apple music|itunes|foobar|potplayer|vlc|mpv|哔哩哔哩|bilibili|抖音|douyin|爱奇艺|腾讯视频|优酷|芒果|斗鱼|虎牙|twitch|wallpaper|lossless|bettergi') { return '游戏与娱乐' }
    return '系统与工具'
}

function Add-DiscoveredApp {
    param([string]$Name, [string]$Path, [string]$TargetExe, [string]$Source, [int]$Priority, [bool]$IsPinnedTaskbar)
    if ([string]::IsNullOrWhiteSpace($Name) -or [string]::IsNullOrWhiteSpace($Path)) { return }
    $cn = ($Name.Trim() -replace '\s+', ' ')
    if ($cn.Length -lt 2 -or $cn.Length -gt 38) { return }
    if ($cn -match $junkNamePattern) { return }
    # 过滤与「此电脑」(shell:MyComputerFolder) 完全重合的资源管理器快捷方式，避免底栏与全部应用重复出现
    if ($cn -match '^(?i)(File Explorer|Windows Explorer|文件资源管理器|computer)$') { return }
    if ($Path -match '(?i)\\(File Explorer|文件资源管理器|System Tools\\computer)\.lnk$') { return }
    if ($Path -match '^shell:AppsFolder\\.*!(Skydive|AppLauncher|Update|Helper)') { return }

    if ($TargetExe) {
        $tStem = [System.IO.Path]::GetFileNameWithoutExtension($TargetExe)
        if ($tStem -match $junkExePattern) { return }
    } elseif ($Path -match '\.exe$') {
        $pStem = [System.IO.Path]::GetFileNameWithoutExtension($Path)
        if ($pStem -match $junkExePattern) { return }
    }

    $keys = Get-StableDedupKeys -Name $cn -Path $Path -TargetExe $TargetExe
    foreach ($k in $keys) {
        if ($seenKeys.Contains($k)) { return }
    }
    foreach ($k in $keys) { [void]$seenKeys.Add($k) }

    $cat = Guess-AppCategory -Name $cn -Path ($TargetExe + ' ' + $Path)
    [void]$discovered.Add([PSCustomObject]@{
        Name            = $cn
        Path            = $Path
        TargetExe       = $TargetExe
        Category        = $cat
        Source          = $Source
        Priority        = $Priority
        IsPinnedTaskbar = $IsPinnedTaskbar
        Icon            = $null
    })
}

# 源 0（最高优先级）：用户原本固定在 Windows 任务栏的快捷方式（精准承接新用户的使用习惯！）
$pinnedTaskbarDir = Join-Path ([Environment]::GetFolderPath('ApplicationData')) 'Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar'
if (Test-Path -LiteralPath $pinnedTaskbarDir) {
    Get-ChildItem -LiteralPath $pinnedTaskbarDir -Filter '*.lnk' -File -ErrorAction SilentlyContinue | Sort-Object CreationTime | ForEach-Object {
        $base = $_.BaseName
        $tExe = ''
        try {
            $sc = $wsh.CreateShortcut($_.FullName)
            if ($sc -and $sc.TargetPath -and (Test-Path -LiteralPath $sc.TargetPath)) { $tExe = $sc.TargetPath }
        } catch {}
        if ($tExe -and ([System.IO.Path]::GetFileNameWithoutExtension($tExe) -eq 'explorer')) { return }
        Add-DiscoveredApp -Name $base -Path $_.FullName -TargetExe $tExe -Source 'taskbar_pin' -Priority 120 -IsPinnedTaskbar $true
    }
}

# 源 1：用户桌面 + 公共桌面快捷方式（.lnk）
$desktopRoots = @(
    [Environment]::GetFolderPath('Desktop'),
    [Environment]::GetFolderPath('CommonDesktopDirectory')
)
foreach ($dr in $desktopRoots) {
    if (-not $dr -or -not (Test-Path -LiteralPath $dr)) { continue }
    Get-ChildItem -LiteralPath $dr -Filter '*.lnk' -File -ErrorAction SilentlyContinue | ForEach-Object {
        $tExe = ''
        try {
            $sc = $wsh.CreateShortcut($_.FullName)
            if ($sc -and $sc.TargetPath -and (Test-Path -LiteralPath $sc.TargetPath)) { $tExe = $sc.TargetPath }
        } catch {}
        Add-DiscoveredApp -Name $_.BaseName -Path $_.FullName -TargetExe $tExe -Source 'desktop_lnk' -Priority 105 -IsPinnedTaskbar $false
    }
}

# 源 2：开始菜单所有程序快捷方式（.lnk）
$startRoots = @(
    (Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'Microsoft\Windows\Start Menu\Programs'),
    (Join-Path ([Environment]::GetFolderPath('ApplicationData')) 'Microsoft\Windows\Start Menu\Programs')
)
foreach ($sr in $startRoots) {
    if (-not $sr -or -not (Test-Path -LiteralPath $sr)) { continue }
    Get-ChildItem -LiteralPath $sr -Filter '*.lnk' -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object {
        if ($_.FullName -match '\\Startup\\|\\启动\\|\\Windows Kits\\|\\Administrative Tools\\|\\Windows 管理工具\\|\\Windows 系统\\|\\Windows System\\|\\Windows 轻松使用\\|\\Windows 附件\\') { return }
        $tExe = ''
        try {
            $sc = $wsh.CreateShortcut($_.FullName)
            if ($sc -and $sc.TargetPath -and (Test-Path -LiteralPath $sc.TargetPath)) { $tExe = $sc.TargetPath }
        } catch {}
        Add-DiscoveredApp -Name $_.BaseName -Path $_.FullName -TargetExe $tExe -Source 'startmenu_lnk' -Priority 100 -IsPinnedTaskbar $false
    }
}

# 源 3：shell:AppsFolder（全量识别微软商店 / MSIX / UWP / 零快捷方式应用！）
$skipStoreSystem = '(?i)^(Microsoft\.Windows|Windows\.|Microsoft\.UI|Microsoft\.VCLibs|Microsoft\.NET|Microsoft\.Services|Microsoft\.Advertising|Microsoft\.DesktopAppInstaller|Microsoft\.StorePurchaseApp|Microsoft\.SecHealthUI|Microsoft\.XboxGamingOverlay|Microsoft\.XboxGameOverlay|Microsoft\.XboxIdentityProvider|Microsoft\.XboxSpeechToTextOverlay|Microsoft\.GetHelp|Microsoft\.Getstarted|Microsoft\.WindowsFeedbackHub|Microsoft\.People|Microsoft\.MixedReality|Microsoft\.ScreenSketch|Microsoft\.WindowsAlarms|Microsoft\.WindowsCamera|Microsoft\.WindowsMaps|Microsoft\.WindowsSoundRecorder|Microsoft\.BingWeather|Microsoft\.BingNews|Microsoft\.Todos|Microsoft\.YourPhone|Microsoft\.MicrosoftSolitaireCollection|Microsoft\.MicrosoftStickyNotes|Microsoft\.ZuneVideo|Microsoft\.ZuneMusic|Clipchamp|MicrosoftCorporationII\.QuickAssist|Microsoft\.PowerAutomateDesktop|Microsoft\.Copilot|MSTeams|Microsoft\.WindowsTerminal|Microsoft\.WindowsCalculator|Microsoft\.WindowsNotepad|Microsoft\.Paint|Microsoft\.Windows\.Photos|windows\.immersivecontrolpanel)'
$shApp = $null
try {
    $shApp = New-Object -ComObject Shell.Application
    $af = $shApp.Namespace('shell:AppsFolder')
    if ($af) {
        foreach ($it in $af.Items()) {
            $nm = ([string]$it.Name).Trim()
            $pt = ([string]$it.Path).Trim()
            if (-not $nm -or -not $pt) { continue }
            if ($pt -match $skipStoreSystem) { continue }
            if ($pt -match '^[A-Za-z]:\\' -and (Test-Path -LiteralPath $pt)) {
                if ($pt -match '\\Windows\\System32\\|\\Windows\\SysWOW64\\') { continue }
                Add-DiscoveredApp -Name $nm -Path $pt -TargetExe $pt -Source 'appsfolder_exe' -Priority 95 -IsPinnedTaskbar $false
            } elseif ($pt -match '!') {
                Add-DiscoveredApp -Name $nm -Path ("shell:AppsFolder\$pt") -TargetExe '' -Source 'appsfolder_uwp' -Priority 92 -IsPinnedTaskbar $false
            }
        }
    }
} catch {}
finally {
    if ($null -ne $shApp) { try { [void][System.Runtime.InteropServices.Marshal]::FinalReleaseComObject($shApp) } catch {} }
}

# 源 4：Windows 卸载注册表全 3 节点（HKLM / WOW6432Node / HKCU，识别所有已安装桌面程序）
$uninstHives = @(
    'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*',
    'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*',
    'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*'
)
Get-ItemProperty $uninstHives -ErrorAction SilentlyContinue | ForEach-Object {
    $dn = [string]$_.DisplayName
    if ([string]::IsNullOrWhiteSpace($dn) -or $_.SystemComponent -eq 1 -or $_.ParentKeyName) { return }
    # 清理版本号尾巴（如 "PotPlayer 240618" 保留清晰应用名）
    $cleanDn = ($dn.Trim() -replace '\s+(v?\d+\.\d+[\.\d]*(\s*\(.*\))?)$', '').Trim()
    $exe = $null
    $di = [string]$_.DisplayIcon
    if ($di) {
        $c = ($di -split ',')[0].Trim().Trim('"')
        if ($c -match '\.exe$' -and (Test-Path -LiteralPath $c)) { $exe = $c }
    }
    if (-not $exe -and $_.InstallLocation) {
        $loc = ([string]$_.InstallLocation).Trim().Trim('"')
        if ($loc -and (Test-Path -LiteralPath $loc) -and ($loc -notmatch '^C:\\Windows')) {
            $exes = Get-ChildItem -LiteralPath $loc -Filter '*.exe' -File -ErrorAction SilentlyContinue | Where-Object {
                $_.BaseName -notmatch $junkExePattern
            }
            $best = $exes | Sort-Object Length -Descending | Select-Object -First 1
            if ($best) { $exe = $best.FullName }
        }
    }
    if ($exe -and ($exe -notmatch '\\Windows\\System32\\|\\Windows\\SysWOW64\\')) {
        Add-DiscoveredApp -Name $cleanDn -Path $exe -TargetExe $exe -Source 'uninstall' -Priority 88 -IsPinnedTaskbar $false
    }
}

# 源 5：Windows App Paths 注册表（HKLM + HKCU）
foreach ($hive in @('HKLM:', 'HKCU:')) {
    Get-ChildItem -Path "$hive\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths" -ErrorAction SilentlyContinue | ForEach-Object {
        $exe = (Get-ItemProperty -Path $_.PSPath -ErrorAction SilentlyContinue).'(default)'
        if (-not $exe) { return }
        $clean = $exe.Trim().Trim('"')
        if ($clean -and $clean -match '\.exe$' -and (Test-Path -LiteralPath $clean) -and ($clean -notmatch '\\Windows\\System32\\|\\Windows\\SysWOW64\\')) {
            $stem = [System.IO.Path]::GetFileNameWithoutExtension($clean)
            $disp = $stem
            try {
                $vi = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($clean)
                if ($vi.ProductName -and $vi.ProductName.Length -ge 2 -and $vi.ProductName.Length -le 32 -and $vi.ProductName -notmatch 'Operating System|Microsoft® Windows') {
                    $disp = $vi.ProductName.Trim()
                }
            } catch {}
            Add-DiscoveredApp -Name $disp -Path $clean -TargetExe $clean -Source 'apppath' -Priority 85 -IsPinnedTaskbar $false
        }
    }
}

# 源 6：当前运行用户软件 + 系统托盘 NotifyIconSettings（自动捕获未写入注册表的绿色便携软件！）
try {
    $curSess = [System.Diagnostics.Process]::GetCurrentProcess().SessionId
    Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq $curSess -and $_.Path } | ForEach-Object {
        $ep = $_.Path
        if ($ep -and (Test-Path -LiteralPath $ep) -and ($ep -notmatch '\\Windows\\|\\WindowsApps\\')) {
            $nm = if ($_.MainWindowTitle -and $_.MainWindowTitle.Length -ge 2 -and $_.MainWindowTitle.Length -le 24) { $_.MainWindowTitle.Trim() } else { $_.ProcessName }
            Add-DiscoveredApp -Name $nm -Path $ep -TargetExe $ep -Source 'running' -Priority 80 -IsPinnedTaskbar $false
        }
    }
} catch {}

try {
    Get-ChildItem 'HKCU:\Control Panel\NotifyIconSettings' -ErrorAction SilentlyContinue | ForEach-Object {
        $p = Get-ItemProperty $_.PSPath -ErrorAction SilentlyContinue
        $rawExe = [string]$p.ExecutablePath
        if (-not $rawExe) { return }
        $exp = [PortableWin32]::ExpandKnownFolder($rawExe)
        if ($exp -and (Test-Path -LiteralPath $exp) -and $exp -match '\.exe$' -and ($exp -notmatch '\\Windows\\|\\WindowsApps\\')) {
            $stem = [System.IO.Path]::GetFileNameWithoutExtension($exp)
            $tip = ([string]$p.InitialTooltip).Split("`r`n")[0].Trim()
            $nm = if ($tip -and $tip.Length -ge 2 -and $tip.Length -le 22) { $tip } else { $stem }
            Add-DiscoveredApp -Name $nm -Path $exp -TargetExe $exp -Source 'notify' -Priority 76 -IsPinnedTaskbar $false
        }
    }
} catch {}

# 源 7：常见安装目录 1 层扫描（兜底绿色解压型软件）
$commonDirs = @(
    [Environment]::GetFolderPath('ProgramFiles'),
    [Environment]::GetFolderPath('ProgramFilesX86'),
    (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Programs')
)
foreach ($cd in $commonDirs) {
    if (-not $cd -or -not (Test-Path -LiteralPath $cd)) { continue }
    Get-ChildItem -LiteralPath $cd -Directory -ErrorAction SilentlyContinue | ForEach-Object {
        $dirName = $_.Name
        if ($dirName -match '(?i)(Windows|Common Files|Reference Assemblies|Uninstall|Package|Driver|MSBuild|dotnet|ModifiableWindowsApps|WindowsPowerShell|Internet Explorer|Microsoft Update)') { return }
        $mainExe = Get-ChildItem -LiteralPath $_.FullName -Filter '*.exe' -File -ErrorAction SilentlyContinue | Where-Object {
            $_.BaseName -notmatch $junkExePattern
        } | Sort-Object Length -Descending | Select-Object -First 1
        if ($mainExe) {
            Add-DiscoveredApp -Name $dirName -Path $mainExe.FullName -TargetExe $mainExe.FullName -Source 'dirscan' -Priority 70 -IsPinnedTaskbar $false
        }
    }
}

if ($null -ne $wsh) { try { [void][System.Runtime.InteropServices.Marshal]::FinalReleaseComObject($wsh) } catch {} }

Write-Host ("  全盘自动识别完成：共发现 $($discovered.Count) 款本机已安装软件（零预设名单）。") -ForegroundColor Green

# ==============================================================================
# 4. 构建新用户的专属 Dock 与全量启动台（完全由本机真实软件构成！）
# ==============================================================================
function Make-AppEntry {
    param([string]$Name, [string]$Path, [string]$Category, [string]$IconRel)
    $ic = if ($IconRel -and (Test-Path -LiteralPath (Join-Path $here $IconRel))) { $IconRel } else { $null }
    return [PSCustomObject]@{
        Name     = $Name
        Path     = $Path
        Category = $Category
        Icon     = $ic
    }
}

$dockList = New-Object System.Collections.ArrayList
$dockAddedPath = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)

# A. 首位固定「此电脑」（统一承载全部文件资源管理器窗口，右键直达快速访问/下载/桌面/文档）
[void]$dockList.Add((Make-AppEntry -Name '此电脑' -Path 'shell:MyComputerFolder' -Category '系统应用' -IconRel 'icons\thispc.png'))
[void]$dockAddedPath.Add('shell:MyComputerFolder')

# B. 优先无缝承接用户原本固定在 Windows 任务栏的所有应用！
$taskbarApps = @($discovered | Where-Object { $_.IsPinnedTaskbar })
foreach ($a in $taskbarApps) {
    if ($dockList.Count -ge 15) { break }
    if ($dockAddedPath.Add($a.Path)) {
        [void]$dockList.Add((Make-AppEntry -Name $a.Name -Path $a.Path -Category $a.Category -IconRel $null))
    }
}

# C. 若用户原任务栏固定较少（<10 个），自动按优先级从桌面/开始菜单补充常用已装软件（浏览器优先），保证开箱即丰满好用！
if ($dockList.Count -lt 10) {
    $fillOrder = @($discovered | Where-Object { -not $_.IsPinnedTaskbar } | Sort-Object `
        @{ Expression = { if ($_.Category -eq '浏览器') { 0 } elseif ($_.Category -eq '社交') { 1 } elseif ($_.Category -eq '创作与办公') { 2 } elseif ($_.Category -eq 'AI与开发') { 3 } elseif ($_.Category -eq '游戏与娱乐') { 4 } else { 5 } } }, `
        @{ Expression = { -$_.Priority } }, `
        @{ Expression = { $_.Name } })
    foreach ($a in $fillOrder) {
        if ($dockList.Count -ge 12) { break }
        if ($dockAddedPath.Add($a.Path)) {
            [void]$dockList.Add((Make-AppEntry -Name $a.Name -Path $a.Path -Category $a.Category -IconRel $null))
        }
    }
}

# D. 末位固定「自定义中心」与「回收站」
[void]$dockList.Add((Make-AppEntry -Name '自定义中心' -Path 'lucdock:settings' -Category '系统应用' -IconRel 'icons\customizer.png'))
[void]$dockList.Add((Make-AppEntry -Name '回收站' -Path 'shell:RecycleBinFolder' -Category '系统应用' -IconRel 'icons\recyclebin.png'))

# E. 启动台（Apps）：全量收录所有已发现的真实软件 + 系统必备工具（零 64 项截断，完整展现电脑里的全部软件！）
$appsList = New-Object System.Collections.ArrayList
$orderedAll = @($discovered | Sort-Object `
    @{ Expression = { switch ($_.Category) { '浏览器' { 0 } '社交' { 1 } 'AI与开发' { 2 } '创作与办公' { 3 } '游戏与娱乐' { 4 } default { 5 } } } }, `
    @{ Expression = { -$_.Priority } }, `
    @{ Expression = { $_.Name } })

foreach ($a in $orderedAll) {
    [void]$appsList.Add((Make-AppEntry -Name $a.Name -Path $a.Path -Category $a.Category -IconRel $null))
}

# 补充 Windows 核心内置工具（均带高清自带图标）
$builtinTools = @(
    @{ Name='此电脑';     Path='shell:MyComputerFolder'; Icon='icons\thispc.png' },
    @{ Name='系统设置';   Path='ms-settings:';           Icon='icons\settings.png' },
    @{ Name='控制面板';   Path='control.exe';            Icon='icons\controlpanel.png' },
    @{ Name='任务管理器'; Path='taskmgr.exe';            Icon='icons\taskmgr.png' },
    @{ Name='终端';       Path='wt.exe';                 Icon='icons\terminal.png' },
    @{ Name='计算器';     Path='calc.exe';               Icon='icons\calculator.png' },
    @{ Name='记事本';     Path='notepad.exe';            Icon='icons\notepad.png' },
    @{ Name='自定义中心'; Path='lucdock:settings';       Icon='icons\customizer.png' },
    @{ Name='回收站';     Path='shell:RecycleBinFolder'; Icon='icons\recyclebin.png' }
)
foreach ($bt in $builtinTools) {
    [void]$appsList.Add((Make-AppEntry -Name $bt.Name -Path $bt.Path -Category '系统应用' -IconRel $bt.Icon))
}

$newCfg = [PSCustomObject]@{
    Dock = @($dockList)
    Apps = @($appsList)
}
if ($ResetConfig -and (Test-Path -LiteralPath $appsPath)) {
    try {
        [void](Backup-JsonConfigVerified -SourcePath $appsPath -BackupPath (Join-Path $here 'apps.json.before_reset.bak'))
    } catch {
        Show-SetupMessage -Message "重置配置已中止：无法可靠备份现有 apps.json，原始配置未被修改。`r`n详情：$($_.Exception.Message)" -Title "重置中止" -Icon "Error"
        exit 1
    }
}
[System.IO.File]::WriteAllText($appsPath, ($newCfg | ConvertTo-Json -Depth 6), $utf8NoBom)
} else {
    Write-Host "检测到已有 apps.json，保留用户全部 Dock 与启动台自定义配置。" -ForegroundColor Green
}

# prefs.json 由 C# DockPrefs.CreateDefault() 唯一负责生成，彻底避免 PowerShell 与 C# 两套默认配置漂移：
# - 已有 prefs.json 且非 -ResetConfig：原样保留用户全部配置
# - 显式 -ResetConfig：必须先备份并通过大小+JSON校验，确认安全后才删除旧 prefs.json
if ($ResetConfig -and (Test-Path -LiteralPath $prefsPath)) {
    try {
        [void](Backup-JsonConfigVerified -SourcePath $prefsPath -BackupPath (Join-Path $here 'prefs.json.before_reset.bak'))
        Remove-Item -LiteralPath $prefsPath -Force -ErrorAction Stop
    } catch {
        Show-SetupMessage -Message "重置配置已中止：无法可靠备份或重置 prefs.json，原始配置已保留。`r`n详情：$($_.Exception.Message)" -Title "重置中止" -Icon "Error"
        exit 1
    }
}

# 5. 应用极简系统偏好 + 即刻隐藏原生桌面图标（-ReapplyOnly 或 -SkipExplorerTweaks 不修改资源管理器偏好）
if (-not (Test-Path -LiteralPath $advPath)) { New-Item -Path $advPath -Force | Out-Null }
Set-ItemProperty -LiteralPath $advPath -Name 'HideIcons' -Value 1 -Type DWord
if ($applyExplorerTweaks) {
    Set-ItemProperty -LiteralPath $advPath -Name 'UseCompactMode' -Value 1 -Type DWord
    Set-ItemProperty -LiteralPath $advPath -Name 'LaunchTo' -Value 1 -Type DWord
    Set-ItemProperty -LiteralPath $advPath -Name 'HideFileExt' -Value 0 -Type DWord
    Set-ItemProperty -LiteralPath $advPath -Name 'TaskbarAl' -Value 1 -Type DWord
}

$hidOk = [PortableWin32]::SetDesktopIconsHidden($true)
if (-not $hidOk) {
    Write-Warning "未能即时刷新桌面图标可见性，已写入注册表，注销或重启资源管理器后生效。"
}

if ($applyExplorerTweaks) {
    if (-not (Test-Path -LiteralPath $serKey)) { New-Item -Path $serKey -Force | Out-Null }
    Set-ItemProperty -LiteralPath $serKey -Name 'StartupDelayInMSec' -Value 0 -Type DWord
    Set-ItemProperty -LiteralPath $serKey -Name 'WaitForIdleState' -Value 0 -Type DWord
}

# 6. 注册零延迟开机自启计划任务（若受组策略/服务禁用拦截，自动回退 HKCU\Run 自启）
$taskName = 'LucDock_FastBoot'
$runKey   = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$userId   = if ($env:USERDOMAIN) { "$env:USERDOMAIN\$env:USERNAME" } else { $env:USERNAME }
Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction SilentlyContinue
Unregister-ScheduledTask -TaskName 'MacDock_FastBoot' -Confirm:$false -ErrorAction SilentlyContinue
Remove-ItemProperty -LiteralPath $runKey -Name $taskName -ErrorAction SilentlyContinue
Remove-ItemProperty -LiteralPath $runKey -Name 'MacDock_FastBoot' -ErrorAction SilentlyContinue

$action = New-ScheduledTaskAction -Execute $dockExe -WorkingDirectory $here
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $userId
$principal = New-ScheduledTaskPrincipal -UserId $userId -LogonType Interactive -RunLevel Limited
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Seconds 0) -Priority 4 -MultipleInstances IgnoreNew
Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Description 'Portable instant logon launcher for LucDock' -ErrorAction SilentlyContinue | Out-Null

$taskRegistered = $null -ne (Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue)
if (-not $taskRegistered) {
    if (-not (Test-Path -LiteralPath $runKey)) { New-Item -Path $runKey -Force | Out-Null }
    Set-ItemProperty -LiteralPath $runKey -Name $taskName -Value ('"' + $dockExe + '"') -Type String
}

# 7. 读取本机显示器分辨率与原生刷新率（60–360 Hz+ 全自动 VSync 适配）
$dispInfo = ''
try {
    $vc = Get-CimInstance Win32_VideoController | Where-Object { $_.CurrentHorizontalResolution -gt 0 } | Select-Object -First 1
    if ($vc) {
        $dispInfo = "$($vc.CurrentHorizontalResolution)×$($vc.CurrentVerticalResolution) @ $($vc.CurrentRefreshRate) Hz"
    }
} catch {}

# 8. 立即启动 LucDock（双重兜底：计划任务未拉起时直接由 Start-Process 启动）
if ($taskRegistered) {
    Start-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 350
}
if (-not (Get-Process -Name LucDock -ErrorAction SilentlyContinue)) {
    Start-Process -FilePath $dockExe -WorkingDirectory $here -ErrorAction SilentlyContinue | Out-Null
}

$summaryMsg = if ($shouldScanApps) {
    "部署完成！LucDock 已直接识别你本机的全部软件并启动：`r`n`r`n• 全盘直扫识别：共自动收录 $($discovered.Count) 款本机已装软件（零预设特定名单）`r`n• 底部 Dock：已无缝承接你原有任务栏常用应用，共 $($dockList.Count) 项`r`n• 桌面文件专区：已自动在右上角开启（原生杂乱图标已隐藏，随时可还原）`r`n• 显示自适应：$(if($dispInfo){$dispInfo}else{"VSync 全刷自适应"})（完美匹配 60–360 Hz+ 高刷）`r`n• 如需退出并还原，请双击「在新电脑一键卸载还原.bat」。"
} else {
    "美化设置与自启动已重新应用并启动 LucDock：`r`n`r`n• 已有个性化配置已完整保留（apps.json / prefs.json 未被覆盖）`r`n• 开机自启路径与原生桌面图标隐藏状态已刷新`r`n• 显示自适应：$(if($dispInfo){$dispInfo}else{"VSync 全刷自适应"})`r`n• 如需彻底重置应用列表，请使用 -ResetConfig 参数运行脚本。"
}
Show-SetupMessage -Message $summaryMsg -Title "LucDock 部署完成" -Icon "Information"
