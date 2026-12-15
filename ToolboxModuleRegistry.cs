using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;

namespace TopBarAdaptiveColor
{
    internal enum ToolboxCategory
    {
        Desktop = 0,
        StatusBarEnhancements = 1,
        DockEnhancements = 2,
        BugFixes = 3,
        Maintenance = 4
    }

    internal enum ToolboxControlKind
    {
        Toggle = 0,
        Action = 1
    }

    internal static class ToolboxModuleIds
    {
        public const string NativeWindowsDesktop = "native_windows_desktop";
        public const string DisableTopBar = "disable_topbar";
        public const string DisableDock = "disable_dock";
        public const string TopBarVisualFix = "topbar_visual_fix";
        public const string TopBarInteractionEnhance = "topbar_interaction_enhance";
        public const string NotificationAlertAnimation = "notification_alert_animation";
        public const string DockMotionBoost = "dock_motion_boost";
        public const string DockInteractionPreviewEnhance = "dock_interaction_preview_enhance";
        public const string ResponseSpeedOptimization = "response_speed_optimization";
        public const string FastDesktopRightClick = "fast_desktop_right_click";
        public const string TouchpadThreeFingerSearch = "touchpad_three_finger_search";
        public const string HideYoyoClawBanner = "hide_yoyoclaw_banner";
        public const string HideRecentClipboard = "hide_recent_clipboard";
        public const string ActionOpenGitHub = "action_open_github";
        public const string ActionOpenLogs = "action_open_logs";
        public const string ActionResetDefaults = "action_reset_defaults";
        public const string ActionUninstall = "action_uninstall";
    }

    internal sealed class ToolboxCategoryMeta
    {
        public ToolboxCategory Category { get; init; }
        public string TitleZh { get; init; } = string.Empty;
        public string TitleEn { get; init; } = string.Empty;
    }

    internal sealed class ToolboxModuleDescriptor
    {
        public string Id { get; init; } = string.Empty;
        public ToolboxCategory Category { get; init; }
        public ToolboxControlKind ControlKind { get; init; } = ToolboxControlKind.Toggle;
        public string TitleZh { get; init; } = string.Empty;
        public string TitleEn { get; init; } = string.Empty;
        public string DescriptionZh { get; init; } = string.Empty;
        public string DescriptionEn { get; init; } = string.Empty;
        public bool DefaultEnabled { get; init; } = true;
        public IReadOnlyList<string>? ParentModuleIds { get; init; }
        public IReadOnlyList<string>? DisabledWhenModuleIds { get; init; }
        public string? ActionTextZh { get; init; }
        public string? ActionTextEn { get; init; }
        public bool IsDestructiveAction { get; init; }
        public Action? ActionHandler { get; init; }
    }

    internal static class ToolboxModuleRegistry
    {
        public const string FallbackVersion = "1.1.0";
        public static readonly string ToolboxVersion = ResolveToolboxVersion();
        public const string GitHubRepoUrl = "https://github.com/spkyle/HonorMagicVisionToolbox";

        private static string ResolveToolboxVersion()
        {
            try
            {
                string? info = Assembly.GetExecutingAssembly()
                    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                    ?.InformationalVersion;
                if (!string.IsNullOrWhiteSpace(info))
                {
                    int plusIdx = info.IndexOf('+');
                    string clean = (plusIdx >= 0 ? info.Substring(0, plusIdx) : info).Trim();
                    if (!string.IsNullOrEmpty(clean))
                    {
                        return clean.StartsWith("v", StringComparison.OrdinalIgnoreCase)
                            ? "v" + clean.Substring(1)
                            : "v" + clean;
                    }
                }
            }
            catch
            {
            }

            return "v" + FallbackVersion;
        }

        public static readonly IReadOnlyList<ToolboxCategoryMeta> Categories = new ToolboxCategoryMeta[]
        {
            new()
            {
                Category = ToolboxCategory.Desktop,
                TitleZh = "一、桌面",
                TitleEn = "1. Desktop"
            },
            new()
            {
                Category = ToolboxCategory.StatusBarEnhancements,
                TitleZh = "二、顶部状态栏",
                TitleEn = "2. Top Status Bar"
            },
            new()
            {
                Category = ToolboxCategory.DockEnhancements,
                TitleZh = "三、底部 Dock 栏",
                TitleEn = "3. Bottom Dock"
            },
            new()
            {
                Category = ToolboxCategory.BugFixes,
                TitleZh = "四、系统增强",
                TitleEn = "4. System enhancements"
            },
            new()
            {
                Category = ToolboxCategory.Maintenance,
                TitleZh = "五、项目维护",
                TitleEn = "5. Project maintenance"
            }
        };

        public static readonly IReadOnlyList<ToolboxModuleDescriptor> Modules = new ToolboxModuleDescriptor[]
        {
            // === 一、桌面 ===
            new()
            {
                Id = ToolboxModuleIds.NativeWindowsDesktop,
                Category = ToolboxCategory.Desktop,
                ControlKind = ToolboxControlKind.Toggle,
                TitleZh = "还原 Windows 原生桌面",
                TitleEn = "Restore native Windows desktop",
                DescriptionZh = "退出荣耀桌面，恢复原生右键菜单和框选。",
                DescriptionEn = "Exit HONOR desktop and restore the native Windows desktop.",
                DefaultEnabled = false
            },
            new()
            {
                Id = ToolboxModuleIds.FastDesktopRightClick,
                Category = ToolboxCategory.Desktop,
                ControlKind = ToolboxControlKind.Toggle,
                DisabledWhenModuleIds = new[]
                {
                    ToolboxModuleIds.NativeWindowsDesktop
                },
                TitleZh = "桌面右键加速",
                TitleEn = "Desktop right-click acceleration",
                DescriptionZh = "降低右键宿主限频并提前预热。",
                DescriptionEn = "Removes host throttling and prewarms the context menu.",
                DefaultEnabled = true
            },

            // === 二、顶部状态栏 ===
            new()
            {
                Id = ToolboxModuleIds.DisableTopBar,
                Category = ToolboxCategory.StatusBarEnhancements,
                ControlKind = ToolboxControlKind.Toggle,
                TitleZh = "关闭顶部状态栏",
                TitleEn = "Disable top status bar",
                DescriptionZh = "释放顶部空间，最大化窗口可铺满屏幕。",
                DescriptionEn = "Frees the top strip so maximized windows fill the screen.",
                DefaultEnabled = false
            },
            new()
            {
                Id = ToolboxModuleIds.TopBarVisualFix,
                Category = ToolboxCategory.StatusBarEnhancements,
                ControlKind = ToolboxControlKind.Toggle,
                DisabledWhenModuleIds = new[]
                {
                    ToolboxModuleIds.DisableTopBar
                },
                TitleZh = "顶栏外观修复",
                TitleEn = "Top bar appearance fixes",
                DescriptionZh = "自动配色，补住窗口下方缝隙，弹窗不超出屏幕。",
                DescriptionEn = "Adaptive color, seam fix, and popup edge clamping.",
                DefaultEnabled = true
            },
            new()
            {
                Id = ToolboxModuleIds.TopBarInteractionEnhance,
                Category = ToolboxCategory.StatusBarEnhancements,
                ControlKind = ToolboxControlKind.Toggle,
                DisabledWhenModuleIds = new[]
                {
                    ToolboxModuleIds.DisableTopBar
                },
                TitleZh = "顶栏交互增强",
                TitleEn = "Top bar interaction enhancements",
                DescriptionZh = "拖动空白处还原窗口，隐藏托盘图标拖出固定，右键直接弹原程序菜单。",
                DescriptionEn = "Drag to restore windows, pin hidden tray icons, and open native tray menus.",
                DefaultEnabled = true
            },
            new()
            {
                Id = ToolboxModuleIds.NotificationAlertAnimation,
                Category = ToolboxCategory.StatusBarEnhancements,
                ControlKind = ToolboxControlKind.Toggle,
                DisabledWhenModuleIds = new[]
                {
                    ToolboxModuleIds.DisableTopBar
                },
                TitleZh = "未读消息同步到通知中心",
                TitleEn = "Mirror unread alerts to Notification Center",
                DescriptionZh = "把未读消息做成卡片并红标提醒。",
                DescriptionEn = "Shows unread alerts as cards with a red bell.",
                DefaultEnabled = true
            },

            // === 三、底部 Dock 栏 ===
            new()
            {
                Id = ToolboxModuleIds.DisableDock,
                Category = ToolboxCategory.DockEnhancements,
                ControlKind = ToolboxControlKind.Toggle,
                TitleZh = "关闭底部 Dock",
                TitleEn = "Disable bottom Dock",
                DescriptionZh = "关闭荣耀 Dock，恢复 Windows 原生任务栏。",
                DescriptionEn = "Closes HONOR Dock and restores the Windows taskbar.",
                DefaultEnabled = false
            },
            new()
            {
                Id = ToolboxModuleIds.DockMotionBoost,
                Category = ToolboxCategory.DockEnhancements,
                ControlKind = ToolboxControlKind.Toggle,
                DisabledWhenModuleIds = new[]
                {
                    ToolboxModuleIds.DisableDock
                },
                TitleZh = "Dock 高刷动效",
                TitleEn = "High-refresh Dock motion",
                DescriptionZh = "悬停缩放和预览按显示器刷新率渲染。",
                DescriptionEn = "Renders Dock zoom and preview at the monitor refresh rate.",
                DefaultEnabled = true
            },
            new()
            {
                Id = ToolboxModuleIds.DockInteractionPreviewEnhance,
                Category = ToolboxCategory.DockEnhancements,
                ControlKind = ToolboxControlKind.Toggle,
                DisabledWhenModuleIds = new[]
                {
                    ToolboxModuleIds.DisableDock
                },
                TitleZh = "Dock 交互增强",
                TitleEn = "Dock interaction enhancements",
                DescriptionZh = "右键开始按钮弹原生菜单，关掉一个窗口后预览不收起，悬停缩略图可在桌面预览，斜向移动不误关。",
                DescriptionEn = "Start-button right-click menu, keep previews open, desktop preview, and accidental-dismiss protection.",
                DefaultEnabled = true
            },

            // === 四、系统增强 ===
            new()
            {
                Id = ToolboxModuleIds.ResponseSpeedOptimization,
                Category = ToolboxCategory.BugFixes,
                ControlKind = ToolboxControlKind.Toggle,
                TitleZh = "响应速度优化",
                TitleEn = "Response speed optimization",
                DescriptionZh = "控制中心、设置和通知按下就开，隐藏时省显存，闲置 3 分钟自动释放内存。",
                DescriptionEn = "Fast open for Control Center, Settings, and notifications, with lower GPU and memory use while hidden or idle.",
                DefaultEnabled = true
            },
            new()
            {
                Id = ToolboxModuleIds.HideYoyoClawBanner,
                Category = ToolboxCategory.BugFixes,
                ControlKind = ToolboxControlKind.Toggle,
                TitleZh = "隐藏 YOYOClaw 横幅",
                TitleEn = "Hide YOYOClaw banner",
                DescriptionZh = "去掉通知中心顶部的宣传卡片。",
                DescriptionEn = "Removes the banner from Notification Center.",
                DefaultEnabled = true
            },
            new()
            {
                Id = ToolboxModuleIds.HideRecentClipboard,
                Category = ToolboxCategory.BugFixes,
                ControlKind = ToolboxControlKind.Toggle,
                TitleZh = "折叠最近剪贴板",
                TitleEn = "Collapse recent clipboard",
                DescriptionZh = "默认折叠，点标题可展开或收起。",
                DescriptionEn = "Collapsed by default; click the title to expand or collapse.",
                DefaultEnabled = true
            },
            new()
            {
                Id = ToolboxModuleIds.TouchpadThreeFingerSearch,
                Category = ToolboxCategory.BugFixes,
                ControlKind = ToolboxControlKind.Toggle,
                TitleZh = "三指轻触打开智慧搜索",
                TitleEn = "Three-finger light touch for AI Search",
                DescriptionZh = "关闭后禁用三指轻触智慧搜索。",
                DescriptionEn = "Allows three-finger light touch to open AI Search.",
                DefaultEnabled = true
            },
            new()
            {
                Id = ToolboxModuleIds.ActionOpenGitHub,
                Category = ToolboxCategory.Maintenance,
                ControlKind = ToolboxControlKind.Action,
                TitleZh = "GitHub 仓库",
                TitleEn = "GitHub repository",
                DescriptionZh = GitHubRepoUrl,
                DescriptionEn = GitHubRepoUrl,
                ActionTextZh = "打开仓库",
                ActionTextEn = "Open Repo",
                ActionHandler = OpenGitHubRepository
            },
            new()
            {
                Id = ToolboxModuleIds.ActionOpenLogs,
                Category = ToolboxCategory.Maintenance,
                ControlKind = ToolboxControlKind.Action,
                TitleZh = "诊断日志",
                TitleEn = "Diagnostic logs",
                DescriptionZh = "打开日志文件夹。",
                DescriptionEn = "Open the log folder.",
                ActionTextZh = "打开目录",
                ActionTextEn = "Open Folder",
                ActionHandler = OpenDiagnosticLogFolder
            },
            new()
            {
                Id = ToolboxModuleIds.ActionResetDefaults,
                Category = ToolboxCategory.Maintenance,
                ControlKind = ToolboxControlKind.Action,
                TitleZh = "恢复默认设置",
                TitleEn = "Reset defaults",
                DescriptionZh = "重置所有开关为默认值。",
                DescriptionEn = "Reset all switches to defaults.",
                ActionTextZh = "恢复默认",
                ActionTextEn = "Reset",
                ActionHandler = AdaptiveSettingsStore.ResetAllToDefaults
            },
            new()
            {
                Id = ToolboxModuleIds.ActionUninstall,
                Category = ToolboxCategory.Maintenance,
                ControlKind = ToolboxControlKind.Action,
                TitleZh = "卸载并恢复原版",
                TitleEn = "Uninstall and restore original",
                DescriptionZh = "移除补丁并重启官方组件。",
                DescriptionEn = "Remove patches and restart official components.",
                ActionTextZh = "卸载并还原",
                ActionTextEn = "Uninstall",
                IsDestructiveAction = true,
                ActionHandler = UninstallAndRestoreOfficial
            }
        };

        internal static string? ResolveRestoreScriptSourcePath()
        {
            string baseDir = AppContext.BaseDirectory;
            string deployed = Path.Combine(baseDir, "restore_adaptive_topbar.ps1");
            if (File.Exists(deployed))
            {
                return deployed;
            }

            string adjacent = Path.Combine(baseDir, "restore_topbar.ps1");
            return File.Exists(adjacent) ? adjacent : null;
        }

        internal static string BuildFallbackUninstallScript()
        {
            return @"
param([switch]$Elevated, [switch]$SelfDelete)
$ErrorActionPreference = 'SilentlyContinue'
$appDir = 'C:\Program Files\HONOR\MagicAnimation\MagicTaskbarApp'
$dstDll = Join-Path $appDir 'TopBarAdaptiveColor.dll'
$dstRestore = Join-Path $appDir 'restore_adaptive_topbar.ps1'
$rcPath = Join-Path $appDir 'magictaskbar-ui.runtimeconfig.json'
$bakPath = Join-Path $appDir 'magictaskbar-ui.runtimeconfig.json.bak'
if (Test-Path $bakPath) {
    Copy-Item $bakPath $rcPath -Force
    Remove-Item $bakPath -Force
} elseif (Test-Path $rcPath) {
    $json = Get-Content $rcPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($null -ne $json.runtimeOptions.configProperties -and $json.runtimeOptions.configProperties.PSObject.Properties.Name -contains 'STARTUP_HOOKS') {
        $json.runtimeOptions.configProperties.PSObject.Properties.Remove('STARTUP_HOOKS')
        [System.IO.File]::WriteAllText($rcPath, ($json | ConvertTo-Json -Depth 10), (New-Object System.Text.UTF8Encoding($false)))
    }
}
Get-Process -Name 'magictaskbar-ui' | Stop-Process -Force
Start-Sleep -Seconds 2
Remove-Item $dstDll, $dstRestore -Force
Remove-Item (Join-Path $env:APPDATA 'taskbarAndAIbar\adaptive-topbar.json') -Force
Remove-Item (Join-Path $env:APPDATA 'taskbarAndAIbar\pinned-tray-icons.json') -Force
Remove-Item (Join-Path $env:TEMP 'MagicTaskbar\adaptive-icons') -Recurse -Force
Remove-Item (Join-Path $env:TEMP 'MagicTaskbar\adaptive-topbar.log') -Force
$ccDir = 'C:\Program Files\HONOR\NotifControlUI'
$ccExe = Join-Path $ccDir 'ControlCenterTrayUI.exe'
$dstBoostDll = Join-Path $ccDir 'ControlCenterSpeedBoost.dll'
$dstBoostCfg = Join-Path $ccDir 'ControlCenterTrayUI.exe.config'
$bakBoostCfg = Join-Path $ccDir 'ControlCenterTrayUI.exe.config.bak'
Get-Process -Name 'ControlCenterTrayUI' | Stop-Process -Force
Start-Sleep -Seconds 1
if (Test-Path $bakBoostCfg) {
    Copy-Item $bakBoostCfg $dstBoostCfg -Force
    Remove-Item $bakBoostCfg -Force
} elseif (Test-Path $dstBoostCfg) {
    Remove-Item $dstBoostCfg -Force
}
Remove-Item $dstBoostDll -Force
Remove-Item (Join-Path $env:TEMP 'MagicTaskbar\control-center-boost.log') -Force
$mcDir = 'C:\Program Files\HONOR\PCManager'
$dstBridgeDll = Join-Path $mcDir 'MessageCenterBridge.dll'
$dstBridgeCfg = Join-Path $mcDir 'MessageCenterUI.exe.config'
$bakBridgeCfg = Join-Path $mcDir 'MessageCenterUI.exe.config.bak'
Get-Process -Name 'MessageCenterUI' | Stop-Process -Force
Start-Sleep -Seconds 1
if (Test-Path $bakBridgeCfg) {
    Copy-Item $bakBridgeCfg $dstBridgeCfg -Force
    Remove-Item $bakBridgeCfg -Force
} elseif (Test-Path $dstBridgeCfg) {
    try {
        [xml]$mcXml = Get-Content $dstBridgeCfg -Raw -Encoding UTF8
        $runtimeNode = $mcXml.SelectSingleNode('/configuration/runtime')
        if ($null -ne $runtimeNode) {
            foreach ($oldNode in @($runtimeNode.SelectNodes('appDomainManagerAssembly | appDomainManagerType'))) {
                [void]$runtimeNode.RemoveChild($oldNode)
            }
            [System.IO.File]::WriteAllText($dstBridgeCfg, $mcXml.OuterXml, (New-Object System.Text.UTF8Encoding($false)))
        }
    } catch {}
}
Remove-Item $dstBridgeDll -Force
Remove-Item (Join-Path $env:TEMP 'MagicTaskbar\bridged-notifications.json') -Force
Remove-Item (Join-Path $env:TEMP 'MagicTaskbar\bridged-notifications-ack.json') -Force
Remove-Item (Join-Path $env:TEMP 'MagicTaskbar\message-center-bridge.log') -Force
Remove-Item (Join-Path $env:TEMP 'MagicTaskbar\bridged-icons') -Recurse -Force
$tpReg = 'HKCU:\SOFTWARE\PCManager\TouchPadSetting'
if (Test-Path $tpReg) {
    Set-ItemProperty -Path $tpReg -Name 'TripleFingerLightTouch' -Value 1 -Type DWord
    $g = (Get-ItemProperty -Path $tpReg -Name 'TouchpadGestures').TouchpadGestures
    if ($g -is [string]) {
        $parts = @($g.Split(',') | ForEach-Object { $_.Trim() } | Where-Object { $_ -ne '' })
        if ($parts -notcontains '27') {
            $parts += '27'
            Set-ItemProperty -Path $tpReg -Name 'TouchpadGestures' -Value ($parts -join ',') -Type String
        }
    }
}
$exePath = Join-Path $appDir 'magictaskbar-ui.exe'
if (Test-Path $exePath) { Start-Process 'explorer.exe' -ArgumentList ('""' + $exePath + '""') }
$dhExe = 'C:\Program Files\HONOR\MagicAnimation\NewExplorer\DesktopHost.exe'
if ((Get-Process -Name 'MagicVisuals' -ErrorAction SilentlyContinue) -and -not (Get-Process -Name 'DesktopHost' -ErrorAction SilentlyContinue) -and (Test-Path $dhExe)) { Start-Process 'explorer.exe' -ArgumentList ('""' + $dhExe + '""') }
if (Test-Path $ccExe) { Start-Sleep -Seconds 1; Start-Process 'explorer.exe' -ArgumentList ('""' + $ccExe + '""') }
if ($SelfDelete -and (Test-Path $PSCommandPath)) { Remove-Item $PSCommandPath -Force }
";
        }

        private static void UninstallAndRestoreOfficial()
        {
            bool isZh = AdaptiveSettingsStore.UiLanguageIsChinese ??
                        CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            string prompt = isZh
                ? "确认卸载 Magic 视界工具箱并恢复官方原始文件吗？\n\n确认后将请求管理员权限，清理补丁文件、还原触控板设置，并重启顶部栏和控制中心。"
                : "Uninstall Magic Vision Toolbox and restore HONOR's original files?\n\nAdministrator permission will be requested to clean up patch files, restore defaults, and restart the top bar and Control Center.";
            string caption = isZh ? "卸载并恢复官方原版" : "Uninstall Magic Toolbox";

            if (MessageBox.Show(prompt, caption, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                return;
            }

            string tempScript = Path.Combine(
                Path.GetTempPath(),
                $"uninstall_magic_toolbox_{Environment.ProcessId}.ps1");
            try
            {
                string? sourceScript = ResolveRestoreScriptSourcePath();
                if (!string.IsNullOrEmpty(sourceScript))
                {
                    File.Copy(sourceScript, tempScript, overwrite: true);
                }
                else
                {
                    File.WriteAllText(tempScript, BuildFallbackUninstallScript(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                }

                DiagnosticLog.Info($"Launching elevated uninstall script from UI: {tempScript}");
                Process.Start(new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{tempScript}\" -Elevated -SelfDelete",
                    Verb = "runas",
                    UseShellExecute = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                });
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                DiagnosticLog.Info("UI uninstall cancelled at UAC prompt.");
                TryDeleteFile(tempScript);
            }
            catch (Exception ex)
            {
                DiagnosticLog.Warn($"UninstallAndRestoreOfficial failed: {ex.Message}");
                TryDeleteFile(tempScript);
                string errText = isZh
                    ? $"启动卸载程序失败：{ex.Message}"
                    : $"Failed to launch uninstaller: {ex.Message}";
                MessageBox.Show(errText, caption, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
            }
        }

        private static void OpenGitHubRepository()
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = GitHubRepoUrl,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                DiagnosticLog.Warn($"OpenGitHubRepository failed: {ex.Message}");
            }
        }

        private static void OpenDiagnosticLogFolder()
        {
            try
            {
                string logDir = Path.Combine(Path.GetTempPath(), "MagicTaskbar");
                Directory.CreateDirectory(logDir);
                Process.Start(new ProcessStartInfo
                {
                    FileName = logDir,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                DiagnosticLog.Warn($"OpenDiagnosticLogFolder failed: {ex.Message}");
            }
        }
    }
}
