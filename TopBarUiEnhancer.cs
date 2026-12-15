using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace TopBarAdaptiveColor
{
    /// <summary>
    /// Handles modular TopBar UI enhancements outside adaptive color sampling:
    /// click-mode / zero-spawn IPC responsiveness on ControlCenterButton and NotificationButton.
    /// </summary>
    internal sealed class TopBarUiEnhancer : IDisposable
    {
        private const uint WmSecondOpen = 0x0800; // UICommonTools.WM_SECONDOPEN (WM_USER * 2) in MessageCenterUI.exe
        private const uint WmControlCenterTray = 0x0401; // WM_USER + 1 tray callback on HonorControlCenterWndTray
        private const uint WmActivate = 0x0006; // WA_INACTIVE (wParam=0) deactivates external flyouts to trigger native Hide
        private long _lastNotificationOpenedTick;
        private long _notifToggleGeneration;
        private const int ControlCenterTrayIconId = 100;
        private const int WmLButtonUp = 0x0202;
        private const int PopupSurfaceControlCenter = 6;
        private const int PopupSurfaceNotification = 8;
        private const string ControlCenterTrayClassName = "HonorControlCenterWndTray";
        private const string ControlCenterWindowTitle = "AiDesktopMainWindow";
        private const string ControlCenterExePath = @"C:\Program Files\HONOR\NotifControlUI\ControlCenterTrayUI.exe";
        private const string MessageCenterWindowTitle = "MessageCenterUI";
        private const string MessageCenterExePath = @"C:\Program Files\HONOR\PCManager\MessageCenterUI.exe";

        private static readonly object LifecycleSync = new();
        private static readonly HashSet<TopBarUiEnhancer> ActiveInstances = new();
        private static bool _everAttachedToTopBar;
        private static int _messageCenterPrewarmScheduled;

        private readonly Window _window;
        private readonly Button? _controlCenterButton;
        private readonly Button? _notificationButton;
        private readonly System.Windows.Controls.Primitives.ToggleButton? _honorButton;
        private readonly System.Windows.Controls.Primitives.Popup? _honorPopup;
        private readonly FrameworkElement? _honorPopupRoot;
        private readonly ItemsControl? _honorMenuItemsControl;
        private readonly List<Button> _honorExitButtons = new();
        private readonly HashSet<Button> _honorExitButtonSet = new();
        private EventHandler? _honorPopupOpenedHandler;
        private readonly FrameworkElement? _notificationIcon;
        private readonly ItemsControl? _statusItemsControl;
        private readonly DependencyPropertyDescriptor? _notifSourceDescriptor;
        private readonly DependencyPropertyDescriptor? _notifBgDescriptor;
        private readonly DispatcherTimer? _notifAlertTimer;
        private RotateTransform? _notifShakeRotate;
        private bool _notifAlertActive;
        private bool _isUpdatingNotifVisual;
        private bool _weForcedHonorNotificationDot;
        private bool _isUpdatingStatusIcons;
        private long _lastNotifShakeTick;
        private const string NotificationAlertHex = "#ED3D37";
        private static readonly Color NotificationAlertPillColor = Color.FromArgb(0x45, 0xED, 0x3D, 0x37);
        private readonly ClickMode _origControlCenterClickMode = ClickMode.Release;
        private readonly ClickMode _origNotificationClickMode = ClickMode.Release;
        private readonly ClickMode _origHonorClickMode = ClickMode.Release;
        private readonly Dictionary<Button, ClickMode> _honorMenuItemOrigClickModes = new();
        private readonly Dictionary<System.Windows.Controls.Primitives.ButtonBase, ClickMode> _topBarPopupButtonOrigClickModes = new();
        private readonly RoutedEventHandler _honorCheckedHandler;
        private readonly MouseEventHandler _preArmMouseEnterHandler;
        private static readonly uint PreArmControlCenterMessage = RegisterWindowMessageW("MagicToolbox.ControlCenterPreArm");
        private long _lastControlCenterPreArmTick;
        private readonly DispatcherTimer? _perfModeDelayTimer;
        private readonly TimeSpan _origPerfModeDelayInterval = TimeSpan.FromMilliseconds(300);
        private readonly object? _honorMenuService;
        private int _perfModeHostProbeState;
        private bool _honorButtonHooked;
        private readonly RoutedEventHandler? _origControlCenterClickHandler;
        private readonly RoutedEventHandler _fastControlCenterClickHandler;
        private readonly RoutedEventHandler? _origNotificationClickHandler;
        private readonly RoutedEventHandler _fastNotificationClickHandler;
        private readonly FieldInfo? _hasNotificationField;
        private readonly FieldInfo? _systemServiceField;
        private readonly FieldInfo? _startSharedServicesField;
        private readonly FieldInfo? _controlCenterTrackerField;
        private readonly FieldInfo? _notificationTrackerField;
        private readonly MethodInfo? _closePopupSurfacesExceptMethod;
        private readonly MethodInfo? _updateStatusIconsMethod;
        private readonly MethodInfo? _openControlCenterMethod;
        private readonly MethodInfo? _openMessageCenterMethod;
        private readonly MethodInfo? _trackerStartMethod;
        private readonly StatusNotificationTrayRelay _trayRelay;
        private readonly StatusNotificationBridgeCoordinator _bridgeCoordinator;

        private bool _controlCenterClickHooked;
        private bool _notificationClickHooked;
        private long _lastControlCenterFastOpenTick;
        private long _lastNotificationFastOpenTick;
        private bool _disposed;

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr FindWindowExW(IntPtr hWndParent, IntPtr hWndChildAfter, string? lpszClass, string? lpszWindow);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowW(string? lpClassName, string? lpWindowName);

        private const string MagicVisualsClassName = "MagicVisuals_ClassName";
        private const string MagicVisualsWindowName = "MagicVisuals_WindowName";

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint RegisterWindowMessageW(string lpString);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PostMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AllowSetForegroundWindow(uint dwProcessId);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SendMessageTimeoutW(
            IntPtr hWnd,
            uint Msg,
            IntPtr wParam,
            IntPtr lParam,
            uint fuFlags,
            uint uTimeout,
            out IntPtr lpdwResult);

        public TopBarUiEnhancer(Window topBarWindow)
        {
            _window = topBarWindow ?? throw new ArgumentNullException(nameof(topBarWindow));
            _fastControlCenterClickHandler = OnControlCenterButtonClick;
            _fastNotificationClickHandler = OnNotificationButtonClick;
            _honorCheckedHandler = OnHonorButtonChecked;
            _preArmMouseEnterHandler = OnControlCenterPreArmMouseEnter;

            const BindingFlags flags =
                BindingFlags.Instance |
                BindingFlags.NonPublic |
                BindingFlags.Public;

            Type t = topBarWindow.GetType();
            _controlCenterButton = t.GetField("ControlCenterButton", flags)?.GetValue(topBarWindow) as Button;
            _notificationButton = t.GetField("NotificationButton", flags)?.GetValue(topBarWindow) as Button;
            _honorButton = t.GetField("HonorButton", flags)?.GetValue(topBarWindow) as System.Windows.Controls.Primitives.ToggleButton;
            _honorPopup = t.GetField("HonorPopup", flags)?.GetValue(topBarWindow) as System.Windows.Controls.Primitives.Popup;
            if (_honorPopup != null)
            {
                _honorPopupOpenedHandler = OnHonorPopupOpened;
                _honorPopup.Opened += _honorPopupOpenedHandler;
            }
            _honorPopupRoot = t.GetField("HonorPopupRoot", flags)?.GetValue(topBarWindow) as FrameworkElement;
            _honorMenuItemsControl = t.GetField("HonorMenuItemsControl", flags)?.GetValue(topBarWindow) as ItemsControl;
            _notificationIcon = t.GetField("NotificationIcon", flags)?.GetValue(topBarWindow) as FrameworkElement;
            _perfModeDelayTimer = t.GetField("_perfModeOpenDelayTimer", flags)?.GetValue(topBarWindow) as DispatcherTimer;
            if (_perfModeDelayTimer != null)
            {
                _origPerfModeDelayInterval = _perfModeDelayTimer.Interval;
            }
            _honorMenuService = t.GetField("_honorMenuService", flags)?.GetValue(topBarWindow);

            string[] quickPopupFields =
            {
                "BatteryButton",
                "NetworkButton",
                "VolumeButton",
                "BluetoothButton",
                "InputMethodButton",
                "DateButton"
            };
            foreach (string fieldName in quickPopupFields)
            {
                if (t.GetField(fieldName, flags)?.GetValue(topBarWindow) is System.Windows.Controls.Primitives.ButtonBase quickButton)
                {
                    _topBarPopupButtonOrigClickModes[quickButton] = quickButton.ClickMode;
                }
            }
            _statusItemsControl = t.GetField("StatusNotificationItemsControl", flags)?.GetValue(topBarWindow) as ItemsControl;

            _hasNotificationField = t.GetField("_hasNotification", flags);
            _systemServiceField = t.GetField("_systemService", flags);
            _startSharedServicesField = t.GetField("_startSharedServices", flags);
            _controlCenterTrackerField = t.GetField("_controlCenterTracker", flags);
            _notificationTrackerField = t.GetField("_notificationTracker", flags);
            _closePopupSurfacesExceptMethod = t.GetMethod("CloseTopBarPopupSurfacesExcept", flags);
            _updateStatusIconsMethod = t.GetMethod("UpdateStatusIcons", flags);

            object? sysService = _systemServiceField?.GetValue(topBarWindow);
            if (sysService != null)
            {
                Type svcType = sysService.GetType();
                _openControlCenterMethod = svcType.GetMethod("OpenControlCenterTrayOrFallback", flags);
                _openMessageCenterMethod = svcType.GetMethod("OpenHonorMessageCenterOrFallback", flags);
            }

            object? notifTracker = (_notificationTrackerField ?? _controlCenterTrackerField)?.GetValue(topBarWindow);
            if (notifTracker != null)
            {
                _trackerStartMethod = notifTracker.GetType().GetMethod("Start", flags, null, Type.EmptyTypes, null);
            }

            if (_controlCenterButton != null)
            {
                _origControlCenterClickMode = _controlCenterButton.ClickMode;
                _origControlCenterClickHandler = CreateClickHandlerDelegate(t, topBarWindow, "ControlCenterButton_Click", flags);
            }

            if (_notificationButton != null)
            {
                _origNotificationClickMode = _notificationButton.ClickMode;
                _origNotificationClickHandler = CreateClickHandlerDelegate(t, topBarWindow, "NotificationButton_Click", flags);
            }

            if (_controlCenterButton != null)
            {
                _controlCenterButton.MouseEnter += _preArmMouseEnterHandler;
            }
            _window.PreviewMouseMove += OnTopBarPreviewMouseMove;

            if (_honorButton != null)
            {
                _origHonorClickMode = _honorButton.ClickMode;
                _honorButton.Checked += _honorCheckedHandler;
                _honorButtonHooked = true;
            }

            lock (LifecycleSync)
            {
                ActiveInstances.Add(this);
                _everAttachedToTopBar = true;
            }

            AdaptiveSettingsStore.NotificationAlertAnimationChanged += OnNotificationAlertSettingChanged;
            AdaptiveSettingsStore.FastSettingsChanged += OnFastSettingsChanged;
            AdaptiveSettingsStore.FastNotificationChanged += OnFastSettingsChanged;
            AdaptiveSettingsStore.FastOpenIdleMemoryTrimChanged += OnFastSettingsChanged;

            if (_notificationButton != null)
            {
                _notifBgDescriptor = DependencyPropertyDescriptor.FromProperty(Control.BackgroundProperty, typeof(Button));
                _notifBgDescriptor?.AddValueChanged(_notificationButton, OnNotificationButtonBackgroundChanged);

                if (_notificationIcon != null)
                {
                    Type svgType = _notificationIcon.GetType();
                    var srcField = svgType.GetField("SourceProperty", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);
                    if (srcField?.GetValue(null) is DependencyProperty srcDp)
                    {
                        _notifSourceDescriptor = DependencyPropertyDescriptor.FromProperty(srcDp, svgType);
                        _notifSourceDescriptor?.AddValueChanged(_notificationIcon, OnNotificationIconSourceChanged);
                    }
                }

                _notifAlertTimer = new DispatcherTimer(DispatcherPriority.Background, _window.Dispatcher)
                {
                    Interval = TimeSpan.FromMilliseconds(950)
                };
                _notifAlertTimer.Tick += OnNotificationAlertTimerTick;
                _notifAlertTimer.Start();
            }

            ApplyControlCenterClickMode();
            HookHonorExitMenuItem();
            ProbePerfModeHost();
            _trayRelay = new StatusNotificationTrayRelay(topBarWindow);
            _bridgeCoordinator = new StatusNotificationBridgeCoordinator(
                topBarWindow,
                _statusItemsControl,
                () => RefreshNotificationAlertVisual(allowImmediateShake: true),
                onActivateBridgedRecord: OnBridgedNotificationActivated);
            RefreshNotificationAlertVisual(allowImmediateShake: false);

            DiagnosticLog.Info(
                $"TopBarUiEnhancer attached (controlCenterFound={_controlCenterButton != null}, " +
                $"notificationFound={_notificationButton != null}, " +
                $"honorButtonFound={_honorButton != null}, " +
                $"fastSettings={AdaptiveSettingsStore.IsFastSettingsResponseEnabled}, " +
                $"fastNotification={AdaptiveSettingsStore.IsFastNotificationResponseEnabled}).");
        }

        internal static bool ShouldAllowSettingsWindowHideOnClose()
        {
            lock (LifecycleSync)
            {
                return !_everAttachedToTopBar || ActiveInstances.Count > 0;
            }
        }

        private static void OnBridgedNotificationActivated(BridgedNotificationRecord record)
        {
            DiagnosticLog.Info($"Relaying bridged card click activation: app='{record.DisplayName}' proc='{record.ProcessName}'.");
            _ = HiddenTrayPinEnhancer.ActivateAppViaTrayOrLaunchAsync(record.LaunchPath, record.ProcessName, record.DisplayName);
        }

        private void OnFastSettingsChanged(bool _)
        {
            if (_disposed)
            {
                return;
            }

            _window.Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() =>
            {
                if (!_disposed)
                {
                    ApplyControlCenterClickMode();
                }
            }));
        }

        private static RoutedEventHandler? CreateClickHandlerDelegate(
            Type targetType,
            Window targetWindow,
            string methodName,
            BindingFlags flags)
        {
            MethodInfo? m = targetType.GetMethod(methodName, flags);
            if (m == null)
            {
                return null;
            }

            try
            {
                return (RoutedEventHandler)Delegate.CreateDelegate(typeof(RoutedEventHandler), targetWindow, m);
            }
            catch (Exception ex)
            {
                DiagnosticLog.Warn($"TopBarUiEnhancer bind {methodName} failed: {ex.Message}");
                return null;
            }
        }

        private static void SyncFastButtonHook(
            Button? button,
            bool fastEnabled,
            ClickMode origMode,
            RoutedEventHandler? origHandler,
            RoutedEventHandler fastHandler,
            ref bool isHooked)
        {
            if (button == null)
            {
                return;
            }

            ClickMode desired = fastEnabled ? ClickMode.Press : origMode;
            if (button.ClickMode != desired)
            {
                button.ClickMode = desired;
            }

            if (origHandler == null)
            {
                return;
            }

            if (fastEnabled && !isHooked)
            {
                button.Click -= origHandler;
                button.Click += fastHandler;
                isHooked = true;
            }
            else if (!fastEnabled && isHooked)
            {
                button.Click -= fastHandler;
                button.Click += origHandler;
                isHooked = false;
            }
        }

        private void ApplyControlCenterClickMode()
        {
            bool fastSettingsEnabled = AdaptiveSettingsStore.IsFastSettingsResponseEnabled;
            bool fastNotifEnabled = AdaptiveSettingsStore.IsFastNotificationResponseEnabled;

            SyncFastButtonHook(
                _controlCenterButton,
                fastSettingsEnabled,
                _origControlCenterClickMode,
                _origControlCenterClickHandler,
                _fastControlCenterClickHandler,
                ref _controlCenterClickHooked);

            SyncFastButtonHook(
                _notificationButton,
                fastNotifEnabled,
                _origNotificationClickMode,
                _origNotificationClickHandler,
                _fastNotificationClickHandler,
                ref _notificationClickHooked);

            ApplyHonorClickMode(fastSettingsEnabled);
            ApplyTopBarPopupButtonClickModes(fastSettingsEnabled);
            ApplyPerfModeDelayFastPath(fastSettingsEnabled);

            if (fastNotifEnabled)
            {
                ScheduleMessageCenterPrewarmIfNeeded();
            }

            SyncHostWorkingSetTrimGuard(ShouldKeepHostWorkingSetWarm());
        }

        private void SchedulePerfModeHostProbe()
        {
            if (_perfModeDelayTimer == null || _honorMenuService == null)
            {
                return;
            }

            _window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(ProbePerfModeHost));
        }

        private void ProbePerfModeHost()
        {
            if (_disposed || Interlocked.CompareExchange(ref _perfModeHostProbeState, 1, 0) != 0)
            {
                return;
            }

            try
            {
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                MethodInfo? queryMethod = _honorMenuService!.GetType().GetMethod(
                    "RequestPerfModeQuery", flags, null, Type.EmptyTypes, null);
                bool posted = queryMethod?.Invoke(_honorMenuService, null) is bool b && b;
                Volatile.Write(ref _perfModeHostProbeState, posted ? 3 : 2);
                DiagnosticLog.Info($"TopBarUiEnhancer PerfMode host probe posted={posted} (timer delay={(posted ? "native" : "short")}).");
                ApplyPerfModeDelayFastPath(AdaptiveSettingsStore.IsFastSettingsResponseEnabled);
            }
            catch (Exception ex)
            {
                Volatile.Write(ref _perfModeHostProbeState, 0);
                DiagnosticLog.Warn($"ProbePerfModeHost failed: {ex.Message}");
            }
        }

        private void ApplyPerfModeDelayFastPath(bool fastEnabled)
        {
            if (_perfModeDelayTimer == null)
            {
                return;
            }

            try
            {
                TimeSpan desired = fastEnabled && Volatile.Read(ref _perfModeHostProbeState) == 2
                    ? TimeSpan.FromMilliseconds(45)
                    : _origPerfModeDelayInterval;
                if (_perfModeDelayTimer.Interval != desired)
                {
                    _perfModeDelayTimer.Interval = desired;
                }
            }
            catch
            {
            }
        }

        private void ApplyTopBarPopupButtonClickModes(bool fastEnabled)
        {
            if (_topBarPopupButtonOrigClickModes.Count == 0)
            {
                return;
            }

            foreach (KeyValuePair<System.Windows.Controls.Primitives.ButtonBase, ClickMode> pair in _topBarPopupButtonOrigClickModes)
            {
                try
                {
                    ClickMode desired = fastEnabled ? ClickMode.Press : pair.Value;
                    if (pair.Key.ClickMode != desired)
                    {
                        pair.Key.ClickMode = desired;
                    }
                }
                catch
                {
                }
            }
        }

        private void ApplyHonorClickMode(bool fastEnabled)
        {
            if (_honorButton != null)
            {
                ClickMode desired = fastEnabled ? ClickMode.Press : _origHonorClickMode;
                if (_honorButton.ClickMode != desired)
                {
                    _honorButton.ClickMode = desired;
                }
            }

            if (fastEnabled)
            {
                ApplyHonorMenuItemPress();
                QueueHonorMenuItemPress();
            }
            else
            {
                RestoreHonorMenuItemClickModes();
            }
        }

        private void OnHonorPopupOpened(object? sender, EventArgs e)
        {
            if (!_disposed)
            {
                HookHonorExitMenuItem();
            }
        }

        private void OnHonorButtonChecked(object sender, RoutedEventArgs e)
        {
            if (_disposed)
            {
                return;
            }

            HookHonorExitMenuItem();
            if (!AdaptiveSettingsStore.IsFastSettingsResponseEnabled)
            {
                return;
            }

            ApplyHonorMenuItemPress();
            QueueHonorMenuItemPress();
        }

        private void HookHonorExitMenuItem()
        {
            DependencyObject? root = (DependencyObject?)_honorMenuItemsControl ?? _honorPopupRoot;
            if (root == null)
            {
                return;
            }

            try
            {
                var stack = new Stack<DependencyObject>();
                stack.Push(root);
                while (stack.Count > 0)
                {
                    DependencyObject current = stack.Pop();
                    if (current is Button button &&
                        !_honorExitButtonSet.Contains(button) &&
                        IsHonorExitMenuItem(button))
                    {
                        _honorExitButtonSet.Add(button);
                        _honorExitButtons.Add(button);
                        button.Click += OnHonorExitMenuItemClick;
                    }

                    int count = 0;
                    try
                    {
                        count = VisualTreeHelper.GetChildrenCount(current);
                    }
                    catch
                    {
                        count = 0;
                    }
                    for (int i = 0; i < count; i++)
                    {
                        DependencyObject child = VisualTreeHelper.GetChild(current, i);
                        if (child != null)
                        {
                            stack.Push(child);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog.Warn($"HookHonorExitMenuItem failed: {ex.Message}");
            }
        }

        private static bool IsHonorExitMenuItem(Button button)
        {
            try
            {
                if (button.Tag is string itemId &&
                    string.Equals(itemId, "exit", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (button.Content is string contentText && ContainsExitLabel(contentText))
                {
                    return true;
                }

                if (button.Content is DependencyObject content)
                {
                    var stack = new Stack<DependencyObject>();
                    stack.Push(content);
                    while (stack.Count > 0)
                    {
                        DependencyObject current = stack.Pop();
                        if (current is TextBlock textBlock && ContainsExitLabel(textBlock.Text))
                        {
                            return true;
                        }

                        int count = 0;
                        try
                        {
                            count = VisualTreeHelper.GetChildrenCount(current);
                        }
                        catch
                        {
                            count = 0;
                        }
                        for (int i = 0; i < count; i++)
                        {
                            DependencyObject child = VisualTreeHelper.GetChild(current, i);
                            if (child != null)
                            {
                                stack.Push(child);
                            }
                        }
                    }
                }
            }
            catch
            {
            }

            return false;
        }

        private static bool ContainsExitLabel(string? text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }

            return text!.IndexOf("退出", StringComparison.Ordinal) >= 0 ||
                   text.IndexOf("Exit Magic", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   string.Equals(text.Trim(), "Exit", StringComparison.OrdinalIgnoreCase);
        }

        private void OnHonorExitMenuItemClick(object? sender, RoutedEventArgs e)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                if (FindWindowW(MagicVisualsClassName, MagicVisualsWindowName) != IntPtr.Zero)
                {
                    return;
                }

                DiagnosticLog.Info("Honor menu exit fallback: MagicVisuals window not found; exiting to Windows desktop.");
                NativeDesktopController.TryExitDesktopHostNow();
                StopTaskbarUiForExitFallback();
            }
            catch (Exception ex)
            {
                DiagnosticLog.Warn($"Honor menu exit fallback failed: {ex.Message}");
            }
        }

        private static void StopTaskbarUiForExitFallback()
        {
            string? exePath = null;
            try
            {
                exePath = Process.GetCurrentProcess().MainModule?.FileName;
            }
            catch
            {
            }

            if (string.IsNullOrEmpty(exePath))
            {
                exePath = Path.Combine(AppContext.BaseDirectory, "magictaskbar-ui.exe");
            }
            if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
            {
                DiagnosticLog.Warn("Honor menu exit fallback: magictaskbar-ui.exe path not found.");
                return;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = "stop",
                UseShellExecute = false,
                CreateNoWindow = true
            });
            DiagnosticLog.Info("Honor menu exit fallback: sent stop command to magictaskbar-ui.");
        }

        private void QueueHonorMenuItemPress()
        {
            if (_disposed)
            {
                return;
            }

            _window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (!_disposed && AdaptiveSettingsStore.IsFastSettingsResponseEnabled)
                {
                    ApplyHonorMenuItemPress();
                }
            }));
        }

        private void ApplyHonorMenuItemPress()
        {
            DependencyObject? root = (DependencyObject?)_honorMenuItemsControl ?? _honorPopupRoot;
            if (root == null)
            {
                return;
            }

            try
            {
                var stack = new Stack<DependencyObject>();
                stack.Push(root);
                while (stack.Count > 0)
                {
                    DependencyObject current = stack.Pop();
                    if (current is Button button &&
                        button.Tag is string itemId &&
                        string.Equals(itemId, "settings", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!_honorMenuItemOrigClickModes.ContainsKey(button))
                        {
                            _honorMenuItemOrigClickModes[button] = button.ClickMode;
                        }
                        if (button.ClickMode != ClickMode.Press)
                        {
                            button.ClickMode = ClickMode.Press;
                        }
                    }

                    int count = 0;
                    try
                    {
                        count = VisualTreeHelper.GetChildrenCount(current);
                    }
                    catch
                    {
                        count = 0;
                    }
                    for (int i = 0; i < count; i++)
                    {
                        DependencyObject child = VisualTreeHelper.GetChild(current, i);
                        if (child != null)
                        {
                            stack.Push(child);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog.Warn($"ApplyHonorMenuItemPress failed: {ex.Message}");
            }
        }

        private void RestoreHonorMenuItemClickModes()
        {
            if (_honorMenuItemOrigClickModes.Count == 0)
            {
                return;
            }

            foreach (KeyValuePair<Button, ClickMode> pair in _honorMenuItemOrigClickModes)
            {
                try
                {
                    if (pair.Key.ClickMode != pair.Value)
                    {
                        pair.Key.ClickMode = pair.Value;
                    }
                }
                catch
                {
                }
            }
            _honorMenuItemOrigClickModes.Clear();
        }

        internal static bool ShouldKeepHostWorkingSetWarm() =>
            (AdaptiveSettingsStore.IsFastSettingsResponseEnabled ||
             AdaptiveSettingsStore.IsFastNotificationResponseEnabled) &&
            !AdaptiveSettingsStore.IsFastOpenIdleMemoryTrimEnabled;

        internal static void SyncHostWorkingSetTrimGuard(bool keepWarm)
        {
            try
            {
                Environment.SetEnvironmentVariable("MAGICTASKBAR_DISABLE_WORKING_SET_TRIM", keepWarm ? "1" : null);

                Assembly? sharedAsm = null;
                foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (string.Equals(a.GetName().Name, "MagicTaskbar.Shared", StringComparison.OrdinalIgnoreCase))
                    {
                        sharedAsm = a;
                        break;
                    }
                }

                Type? arc = sharedAsm?.GetType("MagicTaskbarWpf.AppRuntimeCoordinator", throwOnError: false);
                if (arc == null)
                {
                    return;
                }

                const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
                var timers = arc.GetField("WorkingSetTrimTimers", flags)?.GetValue(null) as System.Collections.IList;
                var itTimer = arc.GetField("_interactionTrimTimer", flags)?.GetValue(null) as DispatcherTimer;

                if (!keepWarm)
                {
                    if (itTimer != null && !itTimer.IsEnabled)
                    {
                        itTimer.Start();
                    }

                    if (timers != null && timers.Count > 0)
                    {
                        for (int i = 0; i < timers.Count; i++)
                        {
                            if (timers[i] is DispatcherTimer t && !t.IsEnabled)
                            {
                                t.Start();
                            }
                        }
                    }
                    else if (Application.Current != null)
                    {
                        arc.GetMethod("ScheduleWorkingSetTrimming", flags)?.Invoke(null, new object[] { Application.Current });
                    }
                    return;
                }

                if (itTimer != null && itTimer.IsEnabled)
                {
                    itTimer.Stop();
                }

                if (timers != null)
                {
                    for (int i = 0; i < timers.Count; i++)
                    {
                        if (timers[i] is DispatcherTimer t && t.IsEnabled)
                        {
                            t.Stop();
                        }
                    }
                }
            }
            catch
            {
                // Best-effort trim guard for host AppRuntimeCoordinator.
            }
        }

        private void CloseOtherPopupSurfaces(int popupSurfaceValue)
        {
            if (_closePopupSurfacesExceptMethod == null)
            {
                return;
            }

            ParameterInfo[] ps = _closePopupSurfacesExceptMethod.GetParameters();
            object?[] args = ps.Length == 1
                ? new object?[]
                {
                    ps[0].ParameterType.IsEnum
                        ? Enum.ToObject(ps[0].ParameterType, popupSurfaceValue)
                        : (ps[0].ParameterType == typeof(int)
                            ? popupSurfaceValue
                            : (ps[0].ParameterType.IsValueType ? Activator.CreateInstance(ps[0].ParameterType) : null))
                }
                : Array.Empty<object?>();
            _closePopupSurfacesExceptMethod.Invoke(_window, args);
        }

        private void PrepareFastPopupOpen(int popupSurfaceValue, FieldInfo? trackerField, bool clearNotificationBadge)
        {
            try
            {
                CloseOtherPopupSurfaces(popupSurfaceValue);

                if (clearNotificationBadge)
                {
                    _hasNotificationField?.SetValue(_window, false);
                }

                if (_startSharedServicesField?.GetValue(_window) is Action startShared)
                {
                    startShared();
                }

                object? tracker = trackerField?.GetValue(_window);
                if (tracker != null && _trackerStartMethod != null)
                {
                    _trackerStartMethod.Invoke(tracker, null);
                }

                if (clearNotificationBadge)
                {
                    InvokeUpdateStatusIcons();
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog.Warn($"TopBarUiEnhancer popup UI state sync failed: {ex.Message}");
            }
        }

        private void OnControlCenterPreArmMouseEnter(object sender, MouseEventArgs e)
        {
            PreArmControlCenterRendering();
        }

        private void OnTopBarPreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (_disposed || _controlCenterButton == null || !AdaptiveSettingsStore.IsFastSettingsResponseEnabled)
            {
                return;
            }

            try
            {
                double width = _window.ActualWidth;
                if (width <= 0)
                {
                    return;
                }

                Point pos = e.GetPosition(_window);
                if (pos.X >= width * 0.55 && pos.Y >= 0 && pos.Y <= 80)
                {
                    PreArmControlCenterRendering();
                }
            }
            catch
            {
            }
        }

        private void PreArmControlCenterRendering()
        {
            if (_disposed || PreArmControlCenterMessage == 0 || !AdaptiveSettingsStore.IsFastSettingsResponseEnabled)
            {
                return;
            }

            long now = Environment.TickCount64;
            if (now - _lastControlCenterPreArmTick < 700)
            {
                return;
            }
            _lastControlCenterPreArmTick = now;

            try
            {
                IntPtr hwnd = FindFirstWindowByTitleAnyVisibility(ControlCenterWindowTitle);
                if (hwnd != IntPtr.Zero)
                {
                    _ = PostMessageW(hwnd, PreArmControlCenterMessage, IntPtr.Zero, IntPtr.Zero);
                }
            }
            catch
            {
            }
        }

        private static IntPtr FindFirstWindowByTitleAnyVisibility(string title)
        {
            IntPtr hAfter = IntPtr.Zero;
            while (true)
            {
                IntPtr hWnd = FindWindowExW(IntPtr.Zero, hAfter, null, title);
                if (hWnd == IntPtr.Zero)
                {
                    return IntPtr.Zero;
                }
                return hWnd;
            }
        }

        private void OnControlCenterButtonClick(object sender, RoutedEventArgs e)
        {
            if (_disposed)
            {
                return;
            }

            if (!AdaptiveSettingsStore.IsFastSettingsResponseEnabled)
            {
                _origControlCenterClickHandler?.Invoke(sender, e);
                return;
            }

            long nowTick = Environment.TickCount64;
            if (nowTick - _lastControlCenterFastOpenTick < 140)
            {
                return;
            }
            _lastControlCenterFastOpenTick = nowTick;

            if (HasVisibleControlCenterWindow())
            {
                CloseOtherPopupSurfaces(PopupSurfaceControlCenter);
                if (TryDismissVisibleControlCenterWindow(out string dismissMethod))
                {
                    DiagnosticLog.Info($"ControlCenterButton toggled visible AiDesktopMainWindow closed ({dismissMethod}).");
                    return;
                }
            }

            PrepareFastPopupOpen(PopupSurfaceControlCenter, _controlCenterTrackerField, clearNotificationBadge: false);

            if (TryPostControlCenterTrayOpen(out IntPtr trayHwnd))
            {
                DiagnosticLog.Info($"ControlCenterButton fast-opened ControlCenterTrayUI via direct PostMessage (hwnd=0x{trayHwnd.ToInt64():X}).");
                return;
            }

            object? sysService = _systemServiceField?.GetValue(_window);
            MethodInfo? openMethod = _openControlCenterMethod;
            Task.Run(() => LaunchControlCenterFallback(sysService, openMethod));
        }

        internal static bool TryPostControlCenterTrayOpen(out IntPtr trayHwnd)
        {
            trayHwnd = FindWindowExW(IntPtr.Zero, IntPtr.Zero, ControlCenterTrayClassName, null);
            if (trayHwnd == IntPtr.Zero)
            {
                return false;
            }

            AllowForegroundForWindow(trayHwnd);
            return PostMessageW(
                trayHwnd,
                WmControlCenterTray,
                new IntPtr(ControlCenterTrayIconId),
                new IntPtr(WmLButtonUp));
        }

        internal static bool HasVisibleControlCenterWindow() =>
            FindFirstVisibleWindowByTitle(ControlCenterWindowTitle) != IntPtr.Zero;

        internal static bool TryDismissVisibleControlCenterWindow(out string method)
        {
            IntPtr visibleHwnd = FindFirstVisibleWindowByTitle(ControlCenterWindowTitle);
            if (visibleHwnd == IntPtr.Zero)
            {
                method = "none";
                return false;
            }

            IntPtr trayHwnd = FindWindowExW(IntPtr.Zero, IntPtr.Zero, ControlCenterTrayClassName, null);
            if (trayHwnd != IntPtr.Zero)
            {
                _ = GetWindowThreadProcessId(visibleHwnd, out uint visiblePid);
                _ = GetWindowThreadProcessId(trayHwnd, out uint trayPid);
                if (visiblePid != 0 && visiblePid == trayPid && TryPostControlCenterTrayOpen(out IntPtr postedTrayHwnd))
                {
                    method = $"tray PostMessage hwnd=0x{postedTrayHwnd.ToInt64():X}";
                    return true;
                }
            }

            int dismissed = TryDismissVisibleWindowsByTitle(ControlCenterWindowTitle);
            method = $"WM_ACTIVATE count={dismissed}";
            return dismissed > 0;
        }

        internal static int TryDismissVisibleWindowsByTitle(string title)
        {
            int posted = 0;
            IntPtr hAfter = IntPtr.Zero;
            while (true)
            {
                IntPtr hWnd = FindWindowExW(IntPtr.Zero, hAfter, null, title);
                if (hWnd == IntPtr.Zero)
                {
                    break;
                }

                hAfter = hWnd;
                if (!IsWindowVisible(hWnd))
                {
                    continue;
                }

                if (PostMessageW(hWnd, WmActivate, IntPtr.Zero, IntPtr.Zero))
                {
                    posted++;
                }
            }

            return posted;
        }

        private static void LaunchControlCenterFallback(object? sysService, MethodInfo? openMethod)
        {
            try
            {
                if (sysService != null && openMethod != null)
                {
                    openMethod.Invoke(sysService, null);
                }
                else if (File.Exists(ControlCenterExePath))
                {
                    Process.Start(new ProcessStartInfo(ControlCenterExePath)
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true
                    });
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog.Warn($"ControlCenterButton async cold-start failed: {ex.Message}");
            }
        }

        private void OnNotificationButtonClick(object sender, RoutedEventArgs e)
        {
            if (_disposed)
            {
                return;
            }

            _bridgeCoordinator.AcknowledgeBellForActiveEpisodes();
            _weForcedHonorNotificationDot = false;

            if (!AdaptiveSettingsStore.IsFastNotificationResponseEnabled)
            {
                _origNotificationClickHandler?.Invoke(sender, e);
                RefreshNotificationAlertVisual(allowImmediateShake: false);
                return;
            }

            long nowTick = Environment.TickCount64;
            if (nowTick - _lastNotificationFastOpenTick < 140)
            {
                return;
            }
            _lastNotificationFastOpenTick = nowTick;

            bool wasVisibleBefore = HasVisibleMessageCenterWindow();
            if (wasVisibleBefore)
            {
                _hasNotificationField?.SetValue(_window, false);
                RefreshNotificationAlertVisual(allowImmediateShake: false);
                CloseOtherPopupSurfaces(PopupSurfaceNotification);
                long seq = System.Threading.Interlocked.Increment(ref _notifToggleGeneration);
                int dismissed = TryDismissVisibleWindowsByTitle(MessageCenterWindowTitle);
                DiagnosticLog.Info($"NotificationButton toggled visible MessageCenterUI closed via WM_ACTIVATE(WA_INACTIVE) (count={dismissed}).");

                long elapsedSinceOpen = nowTick - _lastNotificationOpenedTick;
                if (elapsedSinceOpen >= 0 && elapsedSinceOpen < 560)
                {
                    int retryDelayMs = (int)Math.Clamp(580 - elapsedSinceOpen, 80, 580);
                    _ = RetryDismissMessageCenterIfStillOpenAsync(seq, retryDelayMs);
                }
                return;
            }

            long openGen = System.Threading.Interlocked.Increment(ref _notifToggleGeneration);
            _lastNotificationOpenedTick = nowTick;
            PrepareFastPopupOpen(PopupSurfaceNotification, _notificationTrackerField, clearNotificationBadge: true);
            RefreshNotificationAlertVisual(allowImmediateShake: false);

            bool posted = TryPostMessageCenterSecondOpen(out int postedCount, out int candidateCount, out IntPtr targetHwnd);
            object? sysService = _systemServiceField?.GetValue(_window);
            MethodInfo? openMethod = _openMessageCenterMethod;

            if (posted)
            {
                DiagnosticLog.Info(
                    $"NotificationButton fast-opened MessageCenterUI via single WM_SECONDOPEN " +
                    $"(posted={postedCount}, candidates={candidateCount}).");
                Task.Run(async () =>
                {
                    // Allow responsive waking instances (including standby/paged-out recovery) up to 1500ms
                    // instead of force-killing an alive UI thread after 350ms.
                    const uint SmtoAbortIfHung = 0x0002;
                    int waitedMs = 0;
                    await Task.Delay(350).ConfigureAwait(false);
                    waitedMs += 350;
                    while (waitedMs < 1500)
                    {
                        if (_disposed ||
                            System.Threading.Volatile.Read(ref _notifToggleGeneration) != openGen ||
                            HasVisibleMessageCenterWindow())
                        {
                            return;
                        }

                        if (targetHwnd != IntPtr.Zero &&
                            SendMessageTimeoutW(targetHwnd, 0, IntPtr.Zero, IntPtr.Zero, SmtoAbortIfHung, 250, out _) == IntPtr.Zero)
                        {
                            break;
                        }

                        await Task.Delay(150).ConfigureAwait(false);
                        waitedMs += 150;
                    }

                    if (_disposed ||
                        System.Threading.Volatile.Read(ref _notifToggleGeneration) != openGen ||
                        HasVisibleMessageCenterWindow())
                    {
                        return;
                    }

                    DiagnosticLog.Warn(
                        $"MessageCenterUI did not become visible after WM_SECONDOPEN (candidates={candidateCount}, waited={waitedMs}ms); " +
                        "recovering unresponsive instance and launching fresh fallback.");
                    KillUnresponsiveMessageCenterProcesses();
                    LaunchMessageCenterFallback(sysService, openMethod);
                });
                return;
            }

            // Cold-start fallback: run off the UI thread so TopBarWindow never blocks during process creation.
            // Do not kill an existing PCManager-owned MessageCenterUI process when no window was found yet;
            // LaunchMessageCenterFallback lets single-instance /r activation preserve any queued Honor messages.
            Task.Run(() => LaunchMessageCenterFallback(sysService, openMethod));
        }

        private static void LaunchMessageCenterFallback(object? sysService, MethodInfo? openMethod)
        {
            try
            {
                if (sysService != null && openMethod != null)
                {
                    openMethod.Invoke(sysService, null);
                }
                else if (File.Exists(MessageCenterExePath))
                {
                    long unixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    Process.Start(new ProcessStartInfo(MessageCenterExePath, $"\"magictaskbar-ui.exe\" {unixMs} /r")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true
                    });
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog.Warn($"NotificationButton async cold-start failed: {ex.Message}");
            }
        }

        private async Task RetryDismissMessageCenterIfStillOpenAsync(long expectedGeneration, int delayMs)
        {
            try
            {
                await Task.Delay(delayMs).ConfigureAwait(false);
                if (_disposed ||
                    System.Threading.Volatile.Read(ref _notifToggleGeneration) != expectedGeneration ||
                    !HasVisibleMessageCenterWindow())
                {
                    return;
                }

                int retried = TryDismissVisibleWindowsByTitle(MessageCenterWindowTitle);
                DiagnosticLog.Info($"NotificationButton retried MessageCenterUI dismiss after open debounce (count={retried}).");
            }
            catch (Exception ex)
            {
                DiagnosticLog.Warn($"NotificationButton delayed dismiss retry skipped: {ex.Message}");
            }
        }

        internal static bool HasVisibleMessageCenterWindow() =>
            FindFirstVisibleWindowByTitle(MessageCenterWindowTitle) != IntPtr.Zero;

        private static IntPtr FindFirstVisibleWindowByTitle(string title)
        {
            IntPtr hAfter = IntPtr.Zero;
            while (true)
            {
                IntPtr hWnd = FindWindowExW(IntPtr.Zero, hAfter, null, title);
                if (hWnd == IntPtr.Zero)
                {
                    return IntPtr.Zero;
                }

                hAfter = hWnd;
                if (IsWindowVisible(hWnd))
                {
                    return hWnd;
                }
            }
        }

        private static void AllowForegroundForWindow(IntPtr hWnd)
        {
            _ = GetWindowThreadProcessId(hWnd, out uint pid);
            if (pid != 0)
            {
                _ = AllowSetForegroundWindow(pid);
            }
        }

        private static void KillUnresponsiveMessageCenterProcesses()
        {
            if (HasVisibleMessageCenterWindow())
            {
                return;
            }

            try
            {
                foreach (Process proc in Process.GetProcessesByName("MessageCenterUI"))
                {
                    using (proc)
                    {
                        try
                        {
                            if (!proc.HasExited)
                            {
                                DiagnosticLog.Info($"Terminating unresponsive MessageCenterUI PID={proc.Id} before fallback relaunch.");
                                proc.Kill();
                                _ = proc.WaitForExit(800);
                            }
                        }
                        catch (Exception ex)
                        {
                            DiagnosticLog.Warn($"Failed to terminate stuck MessageCenterUI PID={proc.Id}: {ex.Message}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog.Warn($"KillUnresponsiveMessageCenterProcesses enumeration failed: {ex.Message}");
            }
        }

        internal static bool TryPostMessageCenterSecondOpen(out int postedCount, out int candidateCount) =>
            TryPostMessageCenterSecondOpen(out postedCount, out candidateCount, out _);

        internal static bool TryPostMessageCenterSecondOpen(out int postedCount, out int candidateCount, out IntPtr targetHwnd)
        {
            postedCount = 0;
            candidateCount = 0;
            targetHwnd = IntPtr.Zero;

            IntPtr bestHwnd = IntPtr.Zero;
            int bestHeight = -1;
            IntPtr hAfter = IntPtr.Zero;
            while (true)
            {
                IntPtr hWnd = FindWindowExW(IntPtr.Zero, hAfter, null, MessageCenterWindowTitle);
                if (hWnd == IntPtr.Zero)
                {
                    break;
                }

                hAfter = hWnd;
                candidateCount++;

                int h = 0;
                if (GetWindowRect(hWnd, out RECT rc))
                {
                    h = Math.Max(0, rc.Bottom - rc.Top);
                }

                if (bestHwnd == IntPtr.Zero || h > bestHeight)
                {
                    bestHwnd = hWnd;
                    bestHeight = h;
                }
            }

            if (bestHwnd == IntPtr.Zero)
            {
                return false;
            }

            AllowForegroundForWindow(bestHwnd);

            // Post to only one primary MessageCenterUI HWND: MainWindowAI and MainWindow share the
            // same title, and posting to both causes StartUp() + Acrylic ShowWindow() to run twice (flicker).
            if (PostMessageW(bestHwnd, WmSecondOpen, IntPtr.Zero, IntPtr.Zero))
            {
                postedCount = 1;
            }

            targetHwnd = bestHwnd;
            return postedCount > 0;
        }

        private static void ScheduleMessageCenterPrewarmIfNeeded()
        {
            if (System.Threading.Interlocked.Exchange(ref _messageCenterPrewarmScheduled, 1) != 0)
            {
                return;
            }

            Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(150).ConfigureAwait(false);
                    if (!AdaptiveSettingsStore.IsFastNotificationResponseEnabled)
                    {
                        return;
                    }

                    IntPtr existing = FindWindowExW(IntPtr.Zero, IntPtr.Zero, null, MessageCenterWindowTitle);
                    if (existing != IntPtr.Zero || !File.Exists(MessageCenterExePath))
                    {
                        return;
                    }

                    if (Process.GetProcessesByName("MessageCenterUI").Length > 0)
                    {
                        return;
                    }

                    long unixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    Process.Start(new ProcessStartInfo(MessageCenterExePath, $"\"magictaskbar-ui.exe\" {unixMs} /n")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true
                    });
                    DiagnosticLog.Info("Pre-warmed MessageCenterUI.exe in background with /n silent flag.");
                }
                catch (Exception ex)
                {
                    DiagnosticLog.Warn($"MessageCenterUI background pre-warm skipped: {ex.Message}");
                }
                finally
                {
                    System.Threading.Interlocked.Exchange(ref _messageCenterPrewarmScheduled, 0);
                }
            });
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _bridgeCoordinator.Dispose();
            _trayRelay.Dispose();
            _notifAlertTimer?.Stop();
            AdaptiveSettingsStore.NotificationAlertAnimationChanged -= OnNotificationAlertSettingChanged;
            AdaptiveSettingsStore.FastSettingsChanged -= OnFastSettingsChanged;
            AdaptiveSettingsStore.FastNotificationChanged -= OnFastSettingsChanged;
            AdaptiveSettingsStore.FastOpenIdleMemoryTrimChanged -= OnFastSettingsChanged;

            if (_notificationButton != null && _notifBgDescriptor != null)
            {
                _notifBgDescriptor.RemoveValueChanged(_notificationButton, OnNotificationButtonBackgroundChanged);
            }

            if (_notificationIcon != null && _notifSourceDescriptor != null)
            {
                _notifSourceDescriptor.RemoveValueChanged(_notificationIcon, OnNotificationIconSourceChanged);
            }

            ClearNotificationAlertVisual();

            SyncFastButtonHook(
                _controlCenterButton,
                fastEnabled: false,
                _origControlCenterClickMode,
                _origControlCenterClickHandler,
                _fastControlCenterClickHandler,
                ref _controlCenterClickHooked);

            SyncFastButtonHook(
                _notificationButton,
                fastEnabled: false,
                _origNotificationClickMode,
                _origNotificationClickHandler,
                _fastNotificationClickHandler,
                ref _notificationClickHooked);

            if (_controlCenterButton != null)
            {
                _controlCenterButton.MouseEnter -= _preArmMouseEnterHandler;
            }
            _window.PreviewMouseMove -= OnTopBarPreviewMouseMove;

            if (_honorPopup != null && _honorPopupOpenedHandler != null)
            {
                _honorPopup.Opened -= _honorPopupOpenedHandler;
                _honorPopupOpenedHandler = null;
            }
            foreach (Button exitButton in _honorExitButtons)
            {
                try
                {
                    exitButton.Click -= OnHonorExitMenuItemClick;
                }
                catch
                {
                }
            }
            _honorExitButtons.Clear();
            _honorExitButtonSet.Clear();

            if (_honorButtonHooked && _honorButton != null)
            {
                _honorButton.Checked -= _honorCheckedHandler;
                _honorButtonHooked = false;
            }
            if (_honorButton != null && _honorButton.ClickMode != _origHonorClickMode)
            {
                _honorButton.ClickMode = _origHonorClickMode;
            }
            RestoreHonorMenuItemClickModes();
            ApplyTopBarPopupButtonClickModes(fastEnabled: false);
            ApplyPerfModeDelayFastPath(fastEnabled: false);

            bool noTopBarsLeft;
            lock (LifecycleSync)
            {
                ActiveInstances.Remove(this);
                noTopBarsLeft = _everAttachedToTopBar && ActiveInstances.Count == 0;
            }

            if (noTopBarsLeft)
            {
                // Avoid keeping hidden cached settings windows alive when all TopBar windows have exited.
                _window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                {
                    if (!ShouldAllowSettingsWindowHideOnClose() && ActiveInstancesCountZero())
                    {
                        TopBarSettingsFastReuse.CloseHiddenWindows();
                    }
                }));
            }
        }

        private static bool ActiveInstancesCountZero()
        {
            lock (LifecycleSync)
            {
                return ActiveInstances.Count == 0;
            }
        }

        private void InvokeUpdateStatusIcons()
        {
            if (_updateStatusIconsMethod == null)
            {
                return;
            }

            _isUpdatingStatusIcons = true;
            try
            {
                ParameterInfo[] ups = _updateStatusIconsMethod.GetParameters();
                object?[] uargs = ups.Length == 0
                    ? Array.Empty<object?>()
                    : new object?[] { ups[0].IsOptional && ups[0].HasDefaultValue ? ups[0].DefaultValue : null };
                _updateStatusIconsMethod.Invoke(_window, uargs);
            }
            catch (Exception ex)
            {
                DiagnosticLog.Warn($"UpdateStatusIcons invoke failed: {ex.Message}");
            }
            finally
            {
                _isUpdatingStatusIcons = false;
            }
        }

        private void OnNotificationAlertSettingChanged(bool _)
        {
            if (_disposed || _window.Dispatcher.HasShutdownStarted)
            {
                return;
            }

            _window.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
            {
                _bridgeCoordinator.Sync(notifyOnChange: false);
                RefreshNotificationAlertVisual(allowImmediateShake: true);
            }));
        }

        private void OnNotificationIconSourceChanged(object? sender, EventArgs e)
        {
            if (_disposed || _isUpdatingStatusIcons)
            {
                return;
            }

            RefreshNotificationAlertVisual(allowImmediateShake: true);
        }

        private void OnNotificationButtonBackgroundChanged(object? sender, EventArgs e)
        {
            if (_disposed || _isUpdatingNotifVisual || !_notifAlertActive || _notificationButton == null)
            {
                return;
            }

            ApplyNotificationButtonPillTint();
        }

        private void OnNotificationAlertTimerTick(object? sender, EventArgs e)
        {
            if (_disposed || !_window.IsVisible)
            {
                return;
            }

            long now = Environment.TickCount64;
            _bridgeCoordinator.Sync(notifyOnChange: false);
            RefreshNotificationAlertVisual(allowImmediateShake: false);
            if (_notifAlertActive && now - _lastNotifShakeTick >= 1950)
            {
                TriggerNotificationShake(now);
            }
        }

        internal bool RefreshNotificationAlertVisual(bool allowImmediateShake)
        {
            if (_disposed || _notificationButton == null)
            {
                return false;
            }

            bool featureEnabled = AdaptiveSettingsStore.IsNotificationAlertAnimationEnabled;
            bool bridgeAlert = featureEnabled && _bridgeCoordinator.HasUnackedBellAlert;
            if ((bridgeAlert || _bridgeCoordinator.HasAnyActiveCard) &&
                AdaptiveSettingsStore.IsFastNotificationResponseEnabled &&
                FindFirstVisibleWindowByTitle(MessageCenterWindowTitle) == IntPtr.Zero)
            {
                ScheduleMessageCenterPrewarmIfNeeded();
            }

            bool sysUnread = _hasNotificationField?.GetValue(_window) is true;

            if (bridgeAlert && !sysUnread && _hasNotificationField != null)
            {
                _hasNotificationField.SetValue(_window, true);
                _weForcedHonorNotificationDot = true;
                InvokeUpdateStatusIcons();
                sysUnread = true;
            }
            else if (!bridgeAlert && _weForcedHonorNotificationDot)
            {
                _weForcedHonorNotificationDot = false;
                if (sysUnread && _hasNotificationField != null)
                {
                    _hasNotificationField.SetValue(_window, false);
                    InvokeUpdateStatusIcons();
                    sysUnread = false;
                }
            }

            bool shouldAlert = featureEnabled && (sysUnread || bridgeAlert);
            if (!shouldAlert)
            {
                ClearNotificationAlertVisual();
                return false;
            }

            bool wasActive = _notifAlertActive;
            _notifAlertActive = true;
            SvgIconThemer.SetElementAlertHex(_notificationIcon, NotificationAlertHex);
            ApplyNotificationButtonPillTint();

            if (!wasActive || allowImmediateShake)
            {
                long now = Environment.TickCount64;
                if (!wasActive || now - _lastNotifShakeTick >= 1950)
                {
                    TriggerNotificationShake(now);
                }
            }

            return true;
        }

        private void ApplyNotificationButtonPillTint()
        {
            if (_notificationButton == null)
            {
                return;
            }

            Brush desired = new SolidColorBrush(NotificationAlertPillColor);
            desired.Freeze();
            if (_notificationButton.Background is SolidColorBrush cur &&
                cur.Color == NotificationAlertPillColor)
            {
                return;
            }

            _isUpdatingNotifVisual = true;
            try
            {
                _notificationButton.Background = desired;
            }
            finally
            {
                _isUpdatingNotifVisual = false;
            }
        }

        private void ClearNotificationAlertVisual()
        {
            bool wasActive = _notifAlertActive;
            _notifAlertActive = false;

            if (_notifShakeRotate != null)
            {
                _notifShakeRotate.BeginAnimation(RotateTransform.AngleProperty, null);
                _notifShakeRotate.Angle = 0.0;
            }

            if (wasActive && _notificationIcon != null)
            {
                SvgIconThemer.SetElementAlertHex(_notificationIcon, null);
            }

            if (wasActive && _notificationButton != null)
            {
                _isUpdatingNotifVisual = true;
                try
                {
                    _notificationButton.Background = Brushes.Transparent;
                }
                finally
                {
                    _isUpdatingNotifVisual = false;
                }
            }
        }

        private void TriggerNotificationShake(long nowTick)
        {
            _lastNotifShakeTick = nowTick;
            UIElement? target = _notificationIcon ?? (UIElement?)_notificationButton;
            if (target == null)
            {
                return;
            }

            _notifShakeRotate ??= AttachShakeTransform(target);
            StartShakeKeyFrames(_notifShakeRotate);
        }

        private static RotateTransform AttachShakeTransform(UIElement target)
        {
            var rotate = new RotateTransform(0.0);
            target.RenderTransformOrigin = new Point(0.5, 0.25);
            if (target.RenderTransform is TransformGroup existingGroup)
            {
                existingGroup.Children.Add(rotate);
            }
            else if (target.RenderTransform != null && !target.RenderTransform.IsFrozen && target.RenderTransform != Transform.Identity)
            {
                var tg = new TransformGroup();
                tg.Children.Add(target.RenderTransform);
                tg.Children.Add(rotate);
                target.RenderTransform = tg;
            }
            else
            {
                target.RenderTransform = rotate;
            }

            return rotate;
        }

        private static void StartShakeKeyFrames(RotateTransform rotate)
        {
            var anim = new DoubleAnimationUsingKeyFrames
            {
                Duration = TimeSpan.FromMilliseconds(420),
                FillBehavior = FillBehavior.Stop
            };
            anim.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            anim.KeyFrames.Add(new LinearDoubleKeyFrame(-14.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(60))));
            anim.KeyFrames.Add(new LinearDoubleKeyFrame(14.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(130))));
            anim.KeyFrames.Add(new LinearDoubleKeyFrame(-10.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(200))));
            anim.KeyFrames.Add(new LinearDoubleKeyFrame(8.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(270))));
            anim.KeyFrames.Add(new LinearDoubleKeyFrame(-4.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(340))));
            anim.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(420))));

            rotate.BeginAnimation(RotateTransform.AngleProperty, anim, HandoffBehavior.SnapshotAndReplace);
        }
    }

    /// <summary>
    /// Converts close on TopBarSettingsWindow into Hide() when FastSettingsResponse is enabled so
    /// Honor's existing WeakReference reuse opens settings almost instantaneously on subsequent clicks.
    /// </summary>
    internal static class TopBarSettingsFastReuse
    {
        private static readonly object Sync = new();
        private static readonly HashSet<Window> Attached = new();
        private static readonly HashSet<Window> ForceCloseSet = new();
        private static bool _subscribed;

        public static void Attach(Window settingsWindow)
        {
            if (settingsWindow == null)
            {
                return;
            }

            lock (Sync)
            {
                if (!Attached.Add(settingsWindow))
                {
                    return;
                }

                if (!_subscribed)
                {
                    _subscribed = true;
                    AdaptiveSettingsStore.FastSettingsChanged += OnFastSettingsChanged;
                }
            }

            settingsWindow.Closing += OnSettingsWindowClosing;
            settingsWindow.Closed += OnSettingsWindowClosed;
            settingsWindow.Dispatcher.ShutdownStarted += OnDispatcherShutdownStarted;
        }

        public static void CloseHiddenWindows()
        {
            List<Window> toClose = new();
            lock (Sync)
            {
                foreach (Window w in Attached)
                {
                    if (!w.IsVisible)
                    {
                        ForceCloseSet.Add(w);
                        toClose.Add(w);
                    }
                }
            }

            foreach (Window w in toClose)
            {
                if (w.Dispatcher.HasShutdownStarted)
                {
                    continue;
                }

                w.Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() =>
                {
                    try
                    {
                        w.Close();
                    }
                    catch
                    {
                        // Window already closed.
                    }
                }));
            }
        }

        private static void OnFastSettingsChanged(bool enabled)
        {
            if (!enabled)
            {
                CloseHiddenWindows();
            }
        }

        private static void OnDispatcherShutdownStarted(object? sender, EventArgs e)
        {
            CloseHiddenWindows();
        }

        private static void OnSettingsWindowClosing(object? sender, CancelEventArgs e)
        {
            if (sender is not Window w || e.Cancel)
            {
                return;
            }

            lock (Sync)
            {
                if (ForceCloseSet.Remove(w))
                {
                    return;
                }
            }

            if (!AdaptiveSettingsStore.IsFastSettingsResponseEnabled ||
                w.Dispatcher.HasShutdownStarted ||
                Environment.HasShutdownStarted ||
                !TopBarUiEnhancer.ShouldAllowSettingsWindowHideOnClose())
            {
                return;
            }

            e.Cancel = true;
            w.Hide();
            DiagnosticLog.Info("TopBarSettingsFastReuse hid settings window instead of closing for instant reopen.");
        }

        private static void OnSettingsWindowClosed(object? sender, EventArgs e)
        {
            if (sender is not Window w)
            {
                return;
            }

            w.Closing -= OnSettingsWindowClosing;
            w.Closed -= OnSettingsWindowClosed;
            w.Dispatcher.ShutdownStarted -= OnDispatcherShutdownStarted;

            lock (Sync)
            {
                Attached.Remove(w);
                ForceCloseSet.Remove(w);
            }
        }
    }
}
