using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace TopBarAdaptiveColor
{
    /// <summary>
    /// Independently controls Honor Magic Vision's TopBar (MagicTaskbarWpf.TopBarWindow) and Bottom Dock
    /// (MagicTaskbarWpf.MainWindow) hosted inside magictaskbar-ui.exe (MagicTaskbarWpf.HostApp), allowing
    /// users to freely combine Desktop / TopBar / Dock without modifying any official binaries:
    /// - Disabling TopBar: sets HostApp._launchTopBar = false, cleanly closes all TopBarWindow instances
    ///   (releasing top AppBar workarea via TopBarWindow_Closed) without exiting HostApp, and displays a
    ///   lightweight native system tray icon ("Magic 视界工具箱") so the user can always reopen Settings
    ///   or re-enable TopBar with one click.
    /// - Disabling Dock: sets HostApp._launchDock = false, cleanly closes all Dock MainWindow instances
    ///   (releasing bottom AppBar & restoring native Windows Shell_TrayWnd via ShellTaskbarController),
    ///   and guards taskbar visibility across startup races and display topology changes.
    /// - Re-enabling either component restores _launchTopBar / _launchDock = true and invokes HostApp's
    ///   official ReconcileTopBarWindows / ReconcileDockWindows across all monitors.
    /// </summary>
    internal static class MagicComponentController
    {
        private const string TopBarWindowTypeName = "MagicTaskbarWpf.TopBarWindow";
        private const string DockMainWindowTypeName = "MagicTaskbarWpf.MainWindow";
        private const string TopBarSettingsWindowTypeName = "MagicTaskbarWpf.TopBarSettingsWindow";

        private static int _initialized;
        private static int _processExiting;

        private static Application? _hostApp;
        private static Dispatcher? _uiDispatcher;

        // Cached HostApp reflection handles
        private static FieldInfo? _launchTopBarField;
        private static FieldInfo? _launchDockField;
        private static FieldInfo? _topBarWindowsField;
        private static FieldInfo? _dockWindowsField;
        private static MethodInfo? _hostWindowClosedMethod;
        private static MethodInfo? _getOrderedMonitorsMethod;
        private static MethodInfo? _reconcileTopBarMethod;
        private static MethodInfo? _reconcileDockMethod;

        // Cached SettingsStateService so Settings can always reopen even when all TopBarWindows are closed
        private static object? _cachedSettingsStateService;
        private static object? _cachedHonorMenuService;
        private static DispatcherTimer? _settingsPrewarmTimer;
        private static bool _isPrewarmingSettings;
        private static bool _prewarmSavedShowInTaskbar;
        private static bool _prewarmSavedShowActivated;
        private static double _prewarmSavedSettingsLeft;
        private static double _prewarmSavedSettingsTop;
        private static WindowStartupLocation _prewarmSavedSettingsStartupLocation;
        private static bool _prewarmHasSavedSettingsBounds;
        private static bool _prewarmSettingsPrecreated;
        private static bool _isPrewarmingHonorPopupWindow;
        private static bool _honorPopupPrewarmAttempted;
        private static bool _topBarWindowPrewarmTriggered;

        // Lightweight native tray icon shown ONLY while TopBar is disabled
        private static ToolboxHelperTrayIcon? _helperTrayIcon;

        public static void Initialize(Application? hostApp)
        {
            if (hostApp == null || Interlocked.Exchange(ref _initialized, 1) == 1)
            {
                return;
            }

            _hostApp = hostApp;
            _uiDispatcher = hostApp.Dispatcher;

            // Keep magictaskbar-ui alive even if both TopBar and Dock windows are disabled by user choice.
            try
            {
                hostApp.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            }
            catch
            {
            }

            BindHostAppReflection(hostApp);

            AdaptiveSettingsStore.DisableTopBarChanged += OnDisableTopBarChanged;
            AdaptiveSettingsStore.DisableDockChanged += OnDisableDockChanged;
            AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
            try
            {
                SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            }
            catch (Exception ex)
            {
                DiagnosticLog.Warn($"MagicComponentController DisplaySettingsChanged hook skipped: {ex.Message}");
            }

            bool disableTopBar = AdaptiveSettingsStore.IsTopBarDisabled;
            bool disableDock = AdaptiveSettingsStore.IsDockDisabled;

            if (disableTopBar)
            {
                ApplyTopBarStateOnUi(disableTopBar: true, isStartup: true);
            }

            if (disableDock)
            {
                ApplyDockStateOnUi(disableDock: true, isStartup: true);
            }

            DiagnosticLog.Info(
                $"MagicComponentController initialized (disableTopBar={disableTopBar}, disableDock={disableDock}, " +
                $"reconcileTopBar={_reconcileTopBarMethod != null}, reconcileDock={_reconcileDockMethod != null}).");

            ScheduleSettingsPrewarm();
        }

        internal static void OnTopBarWindowAttached(Window topBarWindow)
        {
            if (topBarWindow == null || _topBarWindowPrewarmTriggered)
            {
                return;
            }

            _topBarWindowPrewarmTriggered = true;
            try
            {
                CaptureSettingsServiceFromWindow(topBarWindow);
                if (!AdaptiveSettingsStore.IsFastSettingsResponseEnabled)
                {
                    return;
                }

                DateTime start = DateTime.UtcNow;
                PrewarmSettingsWindowOnUi();
                PrewarmHonorPopupOnUi(topBarWindow);
                try
                {
                    topBarWindow.Dispatcher.Invoke(DispatcherPriority.ContextIdle, new Action(() => { }));
                }
                catch
                {
                }
                DiagnosticLog.Info($"MagicComponentController: synchronous startup prewarm finished in {(DateTime.UtcNow - start).TotalMilliseconds:F1}ms.");
            }
            catch (Exception ex)
            {
                DiagnosticLog.Warn($"OnTopBarWindowAttached prewarm failed: {ex.Message}");
            }
        }

        internal static bool IsPrewarmingSettingsWindow => _isPrewarmingSettings;

        internal static bool IsPrewarmingHonorPopup => _isPrewarmingHonorPopupWindow;

        public static void OnPrewarmSettingsWindowLoaded(Window settingsWindow)
        {
            if (!_isPrewarmingSettings || settingsWindow == null)
            {
                return;
            }

            bool precreated = _prewarmSettingsPrecreated;
            try
            {
                if (!precreated)
                {
                    _prewarmSavedShowInTaskbar = settingsWindow.ShowInTaskbar;
                    _prewarmSavedShowActivated = settingsWindow.ShowActivated;
                    _prewarmSavedSettingsLeft = settingsWindow.Left;
                    _prewarmSavedSettingsTop = settingsWindow.Top;
                    _prewarmSavedSettingsStartupLocation = settingsWindow.WindowStartupLocation;
                    _prewarmHasSavedSettingsBounds = true;
                    settingsWindow.Opacity = 0.0;
                    settingsWindow.ShowInTaskbar = false;
                    settingsWindow.ShowActivated = false;
                    MoveWindowOffAllMonitors(settingsWindow);
                }
            }
            catch
            {
            }

            settingsWindow.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                try
                {
                    settingsWindow.Hide();
                    settingsWindow.Opacity = 1.0;
                    settingsWindow.ShowInTaskbar = _prewarmSavedShowInTaskbar;
                    settingsWindow.ShowActivated = _prewarmSavedShowActivated;
                    if (precreated)
                    {
                        double width = settingsWindow.ActualWidth > 1.0
                            ? settingsWindow.ActualWidth
                            : (!double.IsNaN(settingsWindow.Width) && settingsWindow.Width > 1.0 ? settingsWindow.Width : 800.0);
                        double height = settingsWindow.ActualHeight > 1.0
                            ? settingsWindow.ActualHeight
                            : (!double.IsNaN(settingsWindow.Height) && settingsWindow.Height > 1.0 ? settingsWindow.Height : 500.0);
                        settingsWindow.WindowStartupLocation = WindowStartupLocation.Manual;
                        settingsWindow.Left = Math.Max(0.0, (SystemParameters.PrimaryScreenWidth - width) / 2.0);
                        settingsWindow.Top = Math.Max(0.0, (SystemParameters.PrimaryScreenHeight - height) / 2.0);
                        _prewarmSettingsPrecreated = false;
                    }
                    else if (_prewarmHasSavedSettingsBounds)
                    {
                        if (!double.IsNaN(_prewarmSavedSettingsLeft) && !double.IsInfinity(_prewarmSavedSettingsLeft))
                        {
                            settingsWindow.Left = _prewarmSavedSettingsLeft;
                        }
                        if (!double.IsNaN(_prewarmSavedSettingsTop) && !double.IsInfinity(_prewarmSavedSettingsTop))
                        {
                            settingsWindow.Top = _prewarmSavedSettingsTop;
                        }
                        settingsWindow.WindowStartupLocation = _prewarmSavedSettingsStartupLocation;
                        _prewarmHasSavedSettingsBounds = false;
                    }
                    DiagnosticLog.Info("MagicComponentController: prewarmed TopBarSettingsWindow hidden for fast first open.");
                }
                catch
                {
                }
                finally
                {
                    _isPrewarmingSettings = false;
                }
            }));
        }

        private static void MoveWindowOffAllMonitors(Window window)
        {
            double width = window.ActualWidth > 0.0
                ? window.ActualWidth
                : (double.IsNaN(window.Width) ? 0.0 : window.Width);
            double height = window.ActualHeight > 0.0
                ? window.ActualHeight
                : (double.IsNaN(window.Height) ? 0.0 : window.Height);
            double margin = Math.Max(4000.0, Math.Max(width, height) + 256.0);
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = SystemParameters.VirtualScreenLeft - margin;
            window.Top = SystemParameters.VirtualScreenTop - margin;
        }

        private static void ScheduleSettingsPrewarm()
        {
            try
            {
                if (!AdaptiveSettingsStore.IsFastSettingsResponseEnabled)
                {
                    return;
                }

                Dispatcher? dispatcher = _uiDispatcher ?? Application.Current?.Dispatcher;
                if (dispatcher == null)
                {
                    return;
                }

                _settingsPrewarmTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
                {
                    Interval = TimeSpan.FromMilliseconds(2600)
                };
                _settingsPrewarmTimer.Tick += OnSettingsPrewarmTimerTick;
                _settingsPrewarmTimer.Start();
            }
            catch (Exception ex)
            {
                DiagnosticLog.Warn($"ScheduleSettingsPrewarm failed: {ex.Message}");
            }
        }

        private static void OnSettingsPrewarmTimerTick(object? sender, EventArgs e)
        {
            if (_settingsPrewarmTimer != null)
            {
                _settingsPrewarmTimer.Stop();
                _settingsPrewarmTimer.Tick -= OnSettingsPrewarmTimerTick;
                _settingsPrewarmTimer = null;
            }
            PrewarmSettingsWindowOnUi();
            Dispatcher? dispatcher = _uiDispatcher ?? Application.Current?.Dispatcher;
            if (dispatcher != null)
            {
                dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => PrewarmHonorPopupOnUi()));
            }
        }

        private static void PrewarmHonorPopupOnUi(Window? explicitTopBarWindow = null)
        {
            if (_honorPopupPrewarmAttempted || !AdaptiveSettingsStore.IsFastSettingsResponseEnabled)
            {
                return;
            }

            _honorPopupPrewarmAttempted = true;
            try
            {
                Application? app = _hostApp ?? Application.Current;
                Window? topBarWindow = explicitTopBarWindow;
                if (topBarWindow == null && app != null)
                {
                    foreach (Window w in app.Windows)
                    {
                        if (string.Equals(w.GetType().FullName, TopBarWindowTypeName, StringComparison.Ordinal))
                        {
                            topBarWindow = w;
                            break;
                        }
                    }
                }

                if (topBarWindow == null)
                {
                    _honorPopupPrewarmAttempted = false;
                    return;
                }

                const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                Type t = topBarWindow.GetType();
                FieldInfo? popupField = t.GetField("_honorAcrylicPopupWindow", flags);
                object? popupWindow = popupField?.GetValue(topBarWindow);
                DateTime start = DateTime.UtcNow;
                if (popupWindow == null)
                {
                    MethodInfo? ensureMethod = t.GetMethod("EnsureHonorAcrylicPopupWindow", flags);
                    if (ensureMethod == null)
                    {
                        return;
                    }
                    ensureMethod.Invoke(topBarWindow, null);
                    popupWindow = popupField?.GetValue(topBarWindow);
                }

                if (popupWindow == null)
                {
                    return;
                }

                MethodInfo? prewarmMethod = popupWindow.GetType().GetMethod("PrewarmBackdrop", flags);
                if (prewarmMethod == null)
                {
                    return;
                }

                prewarmMethod.Invoke(popupWindow, null);
                DiagnosticLog.Info($"MagicComponentController: prewarmed Honor popup backdrop in {(DateTime.UtcNow - start).TotalMilliseconds:F1}ms.");

                if (popupWindow is Window honorPopupWindow && !honorPopupWindow.IsVisible)
                {
                    honorPopupWindow.Opacity = 0.0;
                    MoveWindowOffAllMonitors(honorPopupWindow);
                    honorPopupWindow.ShowActivated = false;
                    honorPopupWindow.ShowInTaskbar = false;
                    _isPrewarmingHonorPopupWindow = true;
                    try
                    {
                        honorPopupWindow.Show();
                        honorPopupWindow.UpdateLayout();
                    }
                    catch
                    {
                        _isPrewarmingHonorPopupWindow = false;
                        throw;
                    }
                    honorPopupWindow.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                    {
                        try
                        {
                            honorPopupWindow.Hide();
                            honorPopupWindow.Opacity = 1.0;
                            DiagnosticLog.Info("MagicComponentController: prewarmed Honor popup window hidden for fast first open.");
                        }
                        catch
                        {
                        }
                        finally
                        {
                            _isPrewarmingHonorPopupWindow = false;
                        }
                    }));
                }
            }
            catch (Exception ex)
            {
                _honorPopupPrewarmAttempted = false;
                DiagnosticLog.Warn($"PrewarmHonorPopupOnUi failed: {ex.Message}");
            }
        }

        private static void PrewarmSettingsWindowOnUi()
        {
            if (_isPrewarmingSettings || !AdaptiveSettingsStore.IsFastSettingsResponseEnabled)
            {
                return;
            }

            try
            {
                Application? app = _hostApp ?? Application.Current;
                if (app == null)
                {
                    return;
                }

                foreach (Window w in app.Windows)
                {
                    if (string.Equals(w.GetType().FullName, TopBarSettingsWindowTypeName, StringComparison.Ordinal))
                    {
                        return;
                    }
                }

                object? menuSvc = _cachedHonorMenuService;
                if (menuSvc == null)
                {
                    foreach (Window w in app.Windows)
                    {
                        if (string.Equals(w.GetType().FullName, TopBarWindowTypeName, StringComparison.Ordinal))
                        {
                            CaptureSettingsServiceFromWindow(w);
                            menuSvc = _cachedHonorMenuService;
                            if (menuSvc != null)
                            {
                                break;
                            }
                        }
                    }
                }

                if (menuSvc == null)
                {
                    return;
                }

                const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

                Type serviceType = menuSvc.GetType();
                Type? settingsType = serviceType.Assembly.GetType(TopBarSettingsWindowTypeName, false);
                FieldInfo? settingsRefField = serviceType.GetField(
                    "s_settingsWindowRef",
                    BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (settingsType != null &&
                    settingsRefField != null &&
                    typeof(Window).IsAssignableFrom(settingsType))
                {
                    Window? prewarmWindow = null;
                    object? weakRef = null;
                    try
                    {
                        prewarmWindow = Activator.CreateInstance(
                            settingsType,
                            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                            null,
                            Array.Empty<object>(),
                            null) as Window;
                        if (prewarmWindow != null)
                        {
                            weakRef = Activator.CreateInstance(
                                settingsRefField.FieldType,
                                new object[] { prewarmWindow });
                            settingsRefField.SetValue(null, weakRef);
                            FieldInfo capturedField = settingsRefField;
                            object capturedWeak = weakRef!;
                            prewarmWindow.Closed += (_, _) =>
                            {
                                try
                                {
                                    if (ReferenceEquals(capturedField.GetValue(null), capturedWeak))
                                    {
                                        capturedField.SetValue(null, null);
                                    }
                                }
                                catch
                                {
                                }
                            };

                            _prewarmSavedShowInTaskbar = prewarmWindow.ShowInTaskbar;
                            _prewarmSavedShowActivated = prewarmWindow.ShowActivated;
                            _prewarmSettingsPrecreated = true;
                            _isPrewarmingSettings = true;
                            prewarmWindow.Opacity = 0.0;
                            prewarmWindow.ShowInTaskbar = false;
                            prewarmWindow.ShowActivated = false;
                            MoveWindowOffAllMonitors(prewarmWindow);

                            DateTime precreateStart = DateTime.UtcNow;
                            prewarmWindow.Show();
                            prewarmWindow.UpdateLayout();
                            DiagnosticLog.Info($"MagicComponentController: settings prewarm created window in {(DateTime.UtcNow - precreateStart).TotalMilliseconds:F1}ms.");
                            return;
                        }
                    }
                    catch (Exception ex)
                    {
                        _isPrewarmingSettings = false;
                        _prewarmSettingsPrecreated = false;
                        try
                        {
                            if (weakRef != null && ReferenceEquals(settingsRefField.GetValue(null), weakRef))
                            {
                                settingsRefField.SetValue(null, null);
                            }
                        }
                        catch
                        {
                        }
                        try
                        {
                            prewarmWindow?.Close();
                        }
                        catch
                        {
                        }
                        DiagnosticLog.Warn($"Settings prewarm precreate failed, falling back to ShowSettingsWindow: {ex.Message}");
                    }
                }

                MethodInfo? showMethod = null;
                object?[] invokeArgs = Array.Empty<object?>();
                var candidateInfo = new StringBuilder();
                foreach (MethodInfo m in menuSvc.GetType().GetMethods(flags))
                {
                    if (!string.Equals(m.Name, "ShowSettingsWindow", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    ParameterInfo[] ps = m.GetParameters();
                    candidateInfo.Append("(");
                    for (int i = 0; i < ps.Length; i++)
                    {
                        if (i > 0)
                        {
                            candidateInfo.Append(",");
                        }
                        candidateInfo.Append(ps[i].ParameterType.Name);
                    }
                    candidateInfo.Append(")");

                    if (showMethod == null)
                    {
                        if (ps.Length == 0)
                        {
                            showMethod = m;
                            invokeArgs = Array.Empty<object?>();
                        }
                        else if (ps.Length == 1 && (ps[0].ParameterType.IsEnum || ps[0].HasDefaultValue))
                        {
                            showMethod = m;
                            object? arg = ps[0].HasDefaultValue
                                ? ps[0].DefaultValue
                                : (ps[0].ParameterType.IsEnum
                                    ? Enum.ToObject(ps[0].ParameterType, 0)
                                    : Activator.CreateInstance(ps[0].ParameterType));
                            invokeArgs = new object?[] { arg };
                        }
                    }
                }
                if (showMethod == null)
                {
                    DiagnosticLog.Warn("Settings prewarm skipped: ShowSettingsWindow not found; candidates=" + candidateInfo);
                    return;
                }

                DateTime start = DateTime.UtcNow;
                _isPrewarmingSettings = true;
                showMethod.Invoke(menuSvc, invokeArgs);
                DiagnosticLog.Info($"MagicComponentController: settings prewarm created window in {(DateTime.UtcNow - start).TotalMilliseconds:F1}ms.");
            }
            catch (Exception ex)
            {
                _isPrewarmingSettings = false;
                DiagnosticLog.Warn($"PrewarmSettingsWindowOnUi failed: {ex.Message}");
            }
        }

        public static void CaptureSettingsServiceFromWindow(Window window)
        {
            if (window == null)
            {
                return;
            }

            try
            {
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                Type t = window.GetType();
                string? fullName = t.FullName;

                if (string.Equals(fullName, TopBarWindowTypeName, StringComparison.Ordinal))
                {
                    object? menuSvc = t.GetField("_honorMenuService", flags)?.GetValue(window);
                    if (menuSvc != null)
                    {
                        if (_cachedHonorMenuService == null)
                        {
                            _cachedHonorMenuService = menuSvc;
                        }
                        if (_cachedSettingsStateService == null)
                        {
                            object? stateSvc = menuSvc.GetType().GetProperty("SettingsStateService", flags)?.GetValue(menuSvc)
                                ?? menuSvc.GetType().GetField("_settingsStateService", flags)?.GetValue(menuSvc);
                            if (stateSvc != null)
                            {
                                _cachedSettingsStateService = stateSvc;
                            }
                        }
                    }
                }
                else if (string.Equals(fullName, TopBarSettingsWindowTypeName, StringComparison.Ordinal) &&
                         _cachedSettingsStateService == null)
                {
                    object? stateSvc = t.GetField("_settingsService", flags)?.GetValue(window);
                    if (stateSvc != null)
                    {
                        _cachedSettingsStateService = stateSvc;
                    }
                }
            }
            catch
            {
            }
        }

        /// <summary>
        /// Called from TopBarHookCoordinator when any window loads, catching in-flight startup windows
        /// created just before _launchTopBar / _launchDock was set to false.
        /// </summary>
        public static bool ShouldSuppressWindow(Window window)
        {
            if (window == null || Volatile.Read(ref _processExiting) == 1)
            {
                return false;
            }

            CaptureSettingsServiceFromWindow(window);

            string? fullName = window.GetType().FullName;
            if (string.Equals(fullName, TopBarWindowTypeName, StringComparison.Ordinal) &&
                AdaptiveSettingsStore.IsTopBarDisabled)
            {
                DiagnosticLog.Info("MagicComponentController: suppressing TopBarWindow created while DisableTopBar=true.");
                CloseManagedHostWindow(window, isTopBar: true);
                EnsureHelperTrayIconState();
                return true;
            }

            if (string.Equals(fullName, DockMainWindowTypeName, StringComparison.Ordinal) &&
                AdaptiveSettingsStore.IsDockDisabled)
            {
                DiagnosticLog.Info("MagicComponentController: suppressing Dock MainWindow created while DisableDock=true.");
                CloseManagedHostWindow(window, isTopBar: false);
                ScheduleNativeShellTaskbarVerify(delayMs: 250);
                return true;
            }

            return false;
        }

        private static void BindHostAppReflection(Application hostApp)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            Type t = hostApp.GetType();
            _launchTopBarField = t.GetField("_launchTopBar", flags);
            _launchDockField = t.GetField("_launchDock", flags);
            _topBarWindowsField = t.GetField("_topBarWindows", flags);
            _dockWindowsField = t.GetField("_dockWindows", flags);
            _hostWindowClosedMethod = t.GetMethod("Window_Closed", flags);
            _getOrderedMonitorsMethod = t.GetMethod("GetOrderedDisplayMonitors", flags);
            _reconcileTopBarMethod = t.GetMethod("ReconcileTopBarWindows", flags);
            _reconcileDockMethod = t.GetMethod("ReconcileDockWindows", flags);
        }

        private static void OnDisableTopBarChanged(bool disabled)
        {
            if (Volatile.Read(ref _processExiting) == 1)
            {
                return;
            }

            DispatchToUi(() => ApplyTopBarStateOnUi(disabled, isStartup: false));
        }

        private static void OnDisableDockChanged(bool disabled)
        {
            if (Volatile.Read(ref _processExiting) == 1)
            {
                return;
            }

            DispatchToUi(() => ApplyDockStateOnUi(disabled, isStartup: false));
        }

        private static void OnDisplaySettingsChanged(object? sender, EventArgs e)
        {
            if (Volatile.Read(ref _processExiting) == 1)
            {
                return;
            }

            if (AdaptiveSettingsStore.IsDockDisabled)
            {
                // HostApp.SyncDisplayWindows can momentarily hide Shell_TrayWnd during display topology transitions.
                ScheduleNativeShellTaskbarVerify(delayMs: 400);
                ScheduleNativeShellTaskbarVerify(delayMs: 1200);
            }
        }

        private static void OnProcessExit(object? sender, EventArgs e)
        {
            Volatile.Write(ref _processExiting, 1);
            try
            {
                SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            }
            catch
            {
            }

            try
            {
                _helperTrayIcon?.Dispose();
                _helperTrayIcon = null;
            }
            catch
            {
            }
        }

        private static void ApplyTopBarStateOnUi(bool disableTopBar, bool isStartup)
        {
            Application? app = _hostApp;
            if (app == null || Volatile.Read(ref _processExiting) == 1)
            {
                return;
            }

            try
            {
                SetHostBoolField(_launchTopBarField, !disableTopBar);

                if (disableTopBar)
                {
                    List<Window> topBars = CollectHostWindows(_topBarWindowsField, TopBarWindowTypeName);
                    foreach (Window w in topBars)
                    {
                        CaptureSettingsServiceFromWindow(w);
                        CloseManagedHostWindow(w, isTopBar: true);
                    }

                    EnsureHelperTrayIconState();
                    DiagnosticLog.Info($"MagicComponentController: TopBar disabled (closed={topBars.Count}, startup={isStartup}).");
                }
                else
                {
                    EnsureHelperTrayIconState();

                    List<Window> existing = CollectHostWindows(_topBarWindowsField, TopBarWindowTypeName);
                    if (existing.Count == 0)
                    {
                        InvokeReconcileMethod(_reconcileTopBarMethod, "toolbox-topbar-enable");
                    }

                    DiagnosticLog.Info($"MagicComponentController: TopBar enabled (existingBefore={existing.Count}).");
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog.Warn($"MagicComponentController ApplyTopBarStateOnUi(disable={disableTopBar}) failed: {ex}");
            }
        }

        private static void ApplyDockStateOnUi(bool disableDock, bool isStartup)
        {
            Application? app = _hostApp;
            if (app == null || Volatile.Read(ref _processExiting) == 1)
            {
                return;
            }

            try
            {
                SetHostBoolField(_launchDockField, !disableDock);

                if (disableDock)
                {
                    List<Window> docks = CollectHostWindows(_dockWindowsField, DockMainWindowTypeName);
                    foreach (Window d in docks)
                    {
                        CloseManagedHostWindow(d, isTopBar: false);
                    }

                    RestoreNativeShellTaskbarsBestEffort();
                    ScheduleNativeShellTaskbarVerify(delayMs: isStartup ? 800 : 300);
                    if (isStartup)
                    {
                        ScheduleNativeShellTaskbarVerify(delayMs: 2000);
                    }

                    DiagnosticLog.Info($"MagicComponentController: Dock disabled & native taskbar restored (closed={docks.Count}, startup={isStartup}).");
                }
                else
                {
                    List<Window> existing = CollectHostWindows(_dockWindowsField, DockMainWindowTypeName);
                    if (existing.Count == 0)
                    {
                        InvokeReconcileMethod(_reconcileDockMethod, "toolbox-dock-enable");
                    }

                    DiagnosticLog.Info($"MagicComponentController: Dock enabled (existingBefore={existing.Count}).");
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog.Warn($"MagicComponentController ApplyDockStateOnUi(disable={disableDock}) failed: {ex}");
            }
        }

        private static void SetHostBoolField(FieldInfo? field, bool value)
        {
            if (field == null || _hostApp == null)
            {
                return;
            }

            try
            {
                field.SetValue(_hostApp, value);
            }
            catch (Exception ex)
            {
                DiagnosticLog.Warn($"MagicComponentController SetHostBoolField({field.Name}={value}) failed: {ex.Message}");
            }
        }

        private static List<Window> CollectHostWindows(FieldInfo? listField, string fullTypeName)
        {
            var result = new List<Window>();
            if (_hostApp != null && listField?.GetValue(_hostApp) is IEnumerable items)
            {
                foreach (object? obj in items)
                {
                    if (obj is Window w && !result.Contains(w))
                    {
                        result.Add(w);
                    }
                }
            }

            if (_hostApp != null)
            {
                foreach (Window w in _hostApp.Windows)
                {
                    if (string.Equals(w.GetType().FullName, fullTypeName, StringComparison.Ordinal) &&
                        !result.Contains(w))
                    {
                        result.Add(w);
                    }
                }
            }

            return result;
        }

        private static void CloseManagedHostWindow(Window window, bool isTopBar)
        {
            Application? app = _hostApp;
            if (app == null || window == null)
            {
                return;
            }

            try
            {
                // Keep app alive when closing the last TopBar/Dock window by removing HostApp.Window_Closed first.
                if (_hostWindowClosedMethod != null)
                {
                    try
                    {
                        var del = (EventHandler)Delegate.CreateDelegate(typeof(EventHandler), app, _hostWindowClosedMethod);
                        window.Closed -= del;
                    }
                    catch
                    {
                    }
                }

                // Remove from HostApp tracking list before Close() so HostApp never triggers RequestGracefulExit.
                FieldInfo? listField = isTopBar ? _topBarWindowsField : _dockWindowsField;
                if (listField?.GetValue(app) is IList list)
                {
                    try
                    {
                        list.Remove(window);
                    }
                    catch
                    {
                    }
                }

                if (!isTopBar)
                {
                    // Ensure Dock MainWindow.OnClosed restores Shell_TrayWnd via _shellTaskbar.Dispose().
                    try
                    {
                        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                        window.GetType().GetField("_skipShellTaskbarRestoreOnClose", flags)?.SetValue(window, false);
                    }
                    catch
                    {
                    }
                }

                if (ReferenceEquals(app.MainWindow, window))
                {
                    try
                    {
                        app.MainWindow = null;
                    }
                    catch
                    {
                    }
                }

                window.Close();
            }
            catch (Exception ex)
            {
                DiagnosticLog.Warn($"MagicComponentController CloseManagedHostWindow({window.GetType().Name}) error: {ex.Message}");
            }
        }

        private static void InvokeReconcileMethod(MethodInfo? reconcileMethod, string reason)
        {
            if (_hostApp == null || reconcileMethod == null || _getOrderedMonitorsMethod == null)
            {
                DiagnosticLog.Warn($"MagicComponentController: reconcile reflection unavailable for {reason}.");
                return;
            }

            try
            {
                object? monitors = _getOrderedMonitorsMethod.Invoke(
                    _getOrderedMonitorsMethod.IsStatic ? null : _hostApp,
                    null);
                if (monitors == null)
                {
                    DiagnosticLog.Warn($"MagicComponentController: GetOrderedDisplayMonitors returned null for {reason}.");
                    return;
                }

                ParameterInfo[] ps = reconcileMethod.GetParameters();
                object?[] args = new object?[ps.Length];
                if (ps.Length >= 1) args[0] = monitors;
                if (ps.Length >= 2) args[1] = reason;
                if (ps.Length >= 3) args[2] = Convert.ChangeType(0, ps[2].ParameterType);

                reconcileMethod.Invoke(_hostApp, args);
            }
            catch (Exception ex)
            {
                DiagnosticLog.Warn($"MagicComponentController InvokeReconcileMethod({reason}) failed: {ex}");
            }
        }

        private static void ScheduleNativeShellTaskbarVerify(int delayMs)
        {
            ThreadPool.UnsafeQueueUserWorkItem(_ =>
            {
                try
                {
                    Thread.Sleep(delayMs);
                    if (Volatile.Read(ref _processExiting) == 0 && AdaptiveSettingsStore.IsDockDisabled)
                    {
                        RestoreNativeShellTaskbarsBestEffort();
                    }
                }
                catch
                {
                }
            }, null);
        }

        private static void RestoreNativeShellTaskbarsBestEffort()
        {
            try
            {
                // First invoke Honor's own ShellTaskbarController.RestoreShellTaskbarsBestEffort() if loaded
                // so any PrivilegedHelper taskbar visual lease is cleanly released as well.
                Assembly? dockAsm = AppDomain.CurrentDomain.GetAssemblies()
                    .FirstOrDefault(a => string.Equals(a.GetName().Name, "MagicTaskbar.Dock", StringComparison.OrdinalIgnoreCase));
                Type? shellCtrlType = dockAsm?.GetType("MagicTaskbarWpf.ShellTaskbarController");
                MethodInfo? restoreMethod = shellCtrlType?.GetMethod(
                    "RestoreShellTaskbarsBestEffort",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                restoreMethod?.Invoke(null, null);
            }
            catch
            {
            }

            try
            {
                EnumWindows((hwnd, lParam) =>
                {
                    string cls = GetWindowClassName(hwnd);
                    if (string.Equals(cls, "Shell_TrayWnd", StringComparison.Ordinal) ||
                        string.Equals(cls, "Shell_SecondaryTrayWnd", StringComparison.Ordinal))
                    {
                        if (!IsWindowVisible(hwnd))
                        {
                            _ = ShowWindowAsync(hwnd, SwShow);
                        }
                    }
                    return true;
                }, IntPtr.Zero);
            }
            catch
            {
            }
        }

        private static void EnsureHelperTrayIconState()
        {
            bool needTray = AdaptiveSettingsStore.IsTopBarDisabled && Volatile.Read(ref _processExiting) == 0;
            if (needTray)
            {
                if (_helperTrayIcon == null)
                {
                    _helperTrayIcon = new ToolboxHelperTrayIcon();
                }
            }
            else if (_helperTrayIcon != null)
            {
                try
                {
                    _helperTrayIcon.Dispose();
                }
                catch
                {
                }
                _helperTrayIcon = null;
            }
        }

        internal static void OpenToolboxSettingsWindowOnUi()
        {
            DispatchToUi(() =>
            {
                DateTime openStart = DateTime.UtcNow;
                try
                {
                    Application? app = _hostApp ?? Application.Current;
                    if (app == null)
                    {
                        return;
                    }

                    // 1. Reuse existing TopBarSettingsWindow if already instantiated (visible or hidden).
                    Window? existing = null;
                    foreach (Window w in app.Windows)
                    {
                        if (string.Equals(w.GetType().FullName, TopBarSettingsWindowTypeName, StringComparison.Ordinal))
                        {
                            existing = w;
                            break;
                        }
                    }

                    if (existing != null)
                    {
                        CaptureSettingsServiceFromWindow(existing);
                        TopBarSettingsInjector.Attach(existing);
                        if (!existing.IsVisible)
                        {
                            existing.Show();
                        }
                        if (existing.WindowState == WindowState.Minimized)
                        {
                            existing.WindowState = WindowState.Normal;
                        }
                        BringWindowToForeground(existing);
                        TopBarSettingsInjector.TrySelectToolboxTab(existing);
                        DiagnosticLog.Info($"MagicComponentController: reopened TopBarSettingsWindow in {(DateTime.UtcNow - openStart).TotalMilliseconds:F1}ms.");
                        return;
                    }

                    // 2. Otherwise instantiate TopBarSettingsWindow directly using cached or fresh SettingsStateService.
                    // Note: when DisableTopBar=true at startup, MagicTaskbar.TopBar.dll may not be loaded yet,
                    // so explicitly load it from AppContext.BaseDirectory if absent from the AppDomain.
                    Assembly? topBarAsm = EnsureTopBarAssemblyLoaded();
                    Type? settingsWinType = topBarAsm?.GetType(TopBarSettingsWindowTypeName);
                    if (settingsWinType == null)
                    {
                        DiagnosticLog.Warn("MagicComponentController: TopBarSettingsWindow type not loaded.");
                        return;
                    }

                    ConstructorInfo? ctor = settingsWinType
                        .GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                        .OrderBy(c => c.GetParameters().Length)
                        .FirstOrDefault();
                    if (ctor == null)
                    {
                        return;
                    }

                    ParameterInfo[] ctorParams = ctor.GetParameters();
                    object?[] args = new object?[ctorParams.Length];
                    if (ctorParams.Length == 1)
                    {
                        object? svc = _cachedSettingsStateService;
                        if (svc == null || !ctorParams[0].ParameterType.IsInstanceOfType(svc))
                        {
                            svc = Activator.CreateInstance(ctorParams[0].ParameterType, nonPublic: true);
                            _cachedSettingsStateService = svc;
                        }
                        args[0] = svc;
                    }

                    if (ctor.Invoke(args) is Window newSettingsWin)
                    {
                        newSettingsWin.Loaded += (_, _) =>
                        {
                            TopBarSettingsInjector.Attach(newSettingsWin);
                            TopBarSettingsInjector.TrySelectToolboxTab(newSettingsWin);
                            BringWindowToForeground(newSettingsWin);
                        };
                        newSettingsWin.Show();
                        BringWindowToForeground(newSettingsWin);
                        DiagnosticLog.Info($"MagicComponentController: opened TopBarSettingsWindow from toolbox recovery entry in {(DateTime.UtcNow - openStart).TotalMilliseconds:F1}ms.");
                    }
                }
                catch (Exception ex)
                {
                    DiagnosticLog.Warn($"MagicComponentController OpenToolboxSettingsWindowOnUi failed: {ex}");
                }
            });
        }

        private static Assembly? EnsureTopBarAssemblyLoaded()
        {
            Assembly? loaded = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => string.Equals(a.GetName().Name, "MagicTaskbar.TopBar", StringComparison.OrdinalIgnoreCase));
            if (loaded != null)
            {
                return loaded;
            }

            try
            {
                return Assembly.Load("MagicTaskbar.TopBar");
            }
            catch
            {
            }

            try
            {
                string dllPath = Path.Combine(AppContext.BaseDirectory, "MagicTaskbar.TopBar.dll");
                if (File.Exists(dllPath))
                {
                    return Assembly.LoadFrom(dllPath);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog.Warn($"MagicComponentController EnsureTopBarAssemblyLoaded failed: {ex.Message}");
            }

            return null;
        }

        private static void BringWindowToForeground(Window window)
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    _ = AllowSetForegroundWindow(AsfwAny);
                    _ = SetForegroundWindow(hwnd);
                }

                bool wasTopmost = window.Topmost;
                if (!wasTopmost)
                {
                    window.Topmost = true;
                    window.Topmost = false;
                }

                window.Activate();
            }
            catch
            {
            }
        }

        /// <summary>
        /// When TopBar is disabled while the bottom Dock remains active (which hides Windows' native Shell_TrayWnd),
        /// injects native-styled recovery items ("Magic 视界工具箱设置" & "恢复顶部状态栏") into Honor's
        /// DockAcrylicMenuWindow so right-clicking any Dock icon always offers 1-click access to Settings & restore.
        /// Leaves Dock menus completely untouched when TopBar is enabled.
        /// </summary>
        internal static void AttachDockMenuWindow(Window menuWindow)
        {
            if (menuWindow == null || !AdaptiveSettingsStore.IsTopBarDisabled || Volatile.Read(ref _processExiting) == 1)
            {
                return;
            }

            EventHandler? onContentRendered = null;
            onContentRendered = (s, _) =>
            {
                menuWindow.ContentRendered -= onContentRendered;
                InjectDockMenuRecoveryItems(menuWindow);
            };
            menuWindow.ContentRendered += onContentRendered;
        }

        private static void InjectDockMenuRecoveryItems(Window menuWindow)
        {
            if (!AdaptiveSettingsStore.IsTopBarDisabled || !menuWindow.IsVisible || Volatile.Read(ref _processExiting) == 1)
            {
                return;
            }

            try
            {
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
                Type menuType = menuWindow.GetType();
                if (menuType.GetField("_panel", flags)?.GetValue(menuWindow) is not Border panel ||
                    panel.Child is not StackPanel stack)
                {
                    return;
                }

                const string injectedTag = "MagicToolboxDockRecoveryItem";
                foreach (UIElement child in stack.Children)
                {
                    if (child is FrameworkElement fe && Equals(fe.Tag, injectedTag))
                    {
                        return;
                    }
                }

                Brush dividerBrush = ReadMenuBrush(menuType, menuWindow, "DividerBrush", flags)
                    ?? new SolidColorBrush(Color.FromArgb(48, 255, 255, 255));
                Brush fgBrush = ReadMenuBrush(menuType, menuWindow, "MenuForeground", flags)
                    ?? Brushes.White;
                Brush hoverBg = ReadMenuBrush(menuType, menuWindow, "ItemHover", flags)
                    ?? new SolidColorBrush(Color.FromArgb(30, 255, 255, 255));
                Brush hoverBorder = ReadMenuBrush(menuType, menuWindow, "ItemBorderHover", flags)
                    ?? new SolidColorBrush(Color.FromArgb(40, 255, 255, 255));

                double heightBefore = menuWindow.ActualHeight;
                bool isZh = CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);

                var divider = new Border
                {
                    Tag = injectedTag,
                    Height = 1,
                    Margin = new Thickness(8, 4, 8, 4),
                    Background = dividerBrush
                };
                stack.Children.Add(divider);

                stack.Children.Add(CreateDockRecoveryMenuItem(
                    injectedTag,
                    isZh ? "Magic 视界工具箱设置 (Ctrl+Alt+M)" : "Magic Toolbox Settings (Ctrl+Alt+M)",
                    fgBrush,
                    hoverBg,
                    hoverBorder,
                    () =>
                    {
                        try { menuWindow.Hide(); } catch { }
                        OpenToolboxSettingsWindowOnUi();
                    }));

                stack.Children.Add(CreateDockRecoveryMenuItem(
                    injectedTag,
                    isZh ? "恢复顶部状态栏" : "Restore Top Status Bar",
                    fgBrush,
                    hoverBg,
                    hoverBorder,
                    () =>
                    {
                        try { menuWindow.Hide(); } catch { }
                        AdaptiveSettingsStore.SetModuleEnabled(ToolboxModuleIds.DisableTopBar, false);
                    }));

                stack.InvalidateMeasure();
                panel.InvalidateMeasure();
                menuWindow.InvalidateMeasure();
                menuWindow.UpdateLayout();

                double deltaDip = menuWindow.ActualHeight - heightBefore;
                if (deltaDip > 0.5)
                {
                    double newTop = menuWindow.Top - deltaDip;
                    double minTop = SystemParameters.VirtualScreenTop + 8;
                    menuWindow.Top = Math.Max(minTop, newTop);
                }

                menuType.GetMethod("SyncBackdrop", flags, null, Type.EmptyTypes, null)?.Invoke(menuWindow, null);
                menuType.GetMethod("PromoteToTop", flags, null, Type.EmptyTypes, null)?.Invoke(menuWindow, null);
            }
            catch (Exception ex)
            {
                DiagnosticLog.Warn($"MagicComponentController InjectDockMenuRecoveryItems failed: {ex.Message}");
            }
        }

        private static Brush? ReadMenuBrush(Type menuType, Window menuWindow, string propertyName, BindingFlags flags)
        {
            PropertyInfo? prop = menuType.GetProperty(propertyName, flags);
            if (prop?.GetMethod == null)
            {
                return null;
            }

            return prop.GetValue(prop.GetMethod.IsStatic ? null : menuWindow) as Brush;
        }

        private static Border CreateDockRecoveryMenuItem(
            string tag,
            string label,
            Brush foreground,
            Brush hoverBackground,
            Brush hoverBorder,
            Action onClick)
        {
            var border = new Border
            {
                Tag = tag,
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                MinHeight = 36,
                Cursor = Cursors.Hand
            };

            var text = new TextBlock
            {
                Text = label,
                Foreground = foreground,
                FontFamily = new FontFamily("HONOR Sans Design"),
                FontSize = 14,
                Margin = new Thickness(14, 0, 14, 0),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };

            border.Child = text;
            border.MouseEnter += (_, _) =>
            {
                border.Background = hoverBackground;
                border.BorderBrush = hoverBorder;
            };
            border.MouseLeave += (_, _) =>
            {
                border.Background = Brushes.Transparent;
                border.BorderBrush = Brushes.Transparent;
            };
            border.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                onClick();
            };

            return border;
        }

        private static void DispatchToUi(Action action)
        {
            try
            {
                Dispatcher? disp = _uiDispatcher ?? Application.Current?.Dispatcher;
                if (disp == null || disp.HasShutdownStarted || disp.HasShutdownFinished)
                {
                    return;
                }

                if (disp.CheckAccess())
                {
                    action();
                }
                else
                {
                    disp.BeginInvoke(DispatcherPriority.Normal, action);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog.Warn($"MagicComponentController DispatchToUi skipped: {ex.Message}");
            }
        }

        private static string GetWindowClassName(IntPtr hwnd)
        {
            var sb = new StringBuilder(128);
            int len = GetClassNameW(hwnd, sb, sb.Capacity);
            return len > 0 ? sb.ToString() : string.Empty;
        }

        /// <summary>
        /// Zero-dependency native Win32 Shell_NotifyIconW helper shown ONLY when TopBar is disabled so the
        /// user always retains a 1-click entry to open Magic Vision Toolbox Settings or restore components.
        /// </summary>
        private sealed class ToolboxHelperTrayIcon : IDisposable
        {
            private const uint TrayIconId = 0x5442; // 'TB'
            private const uint WmTrayCallback = 0x8000 + 0x42; // WM_APP + 0x42
            private const int HotkeyId = 0x5442;
            private const uint CmdOpenSettings = 1001;
            private const uint CmdRestoreTopBar = 1002;
            private const uint CmdRestoreDock = 1003;
            private const uint CmdRestoreDesktop = 1004;

            private readonly HwndSource _hwndSource;
            private readonly uint _taskbarCreatedMsg;
            private IntPtr _iconHandle;
            private bool _ownsIconHandle;
            private bool _added;
            private bool _hotkeyRegistered;
            private string _hotkeyLabel = "Ctrl+Alt+M";
            private bool _disposed;

            public ToolboxHelperTrayIcon()
            {
                var p = new HwndSourceParameters("MagicToolboxHelperTraySink")
                {
                    Width = 0,
                    Height = 0,
                    PositionX = 0,
                    PositionY = 0,
                    WindowStyle = 0,
                    ExtendedWindowStyle = 0
                };
                _hwndSource = new HwndSource(p);
                _hwndSource.AddHook(WndProc);
                _taskbarCreatedMsg = RegisterWindowMessageW("TaskbarCreated");

                LoadTrayIconHandle();
                RegisterRecoveryHotkey();
                RegisterIcon();
            }

            private void RegisterRecoveryHotkey()
            {
                if (_disposed || _hwndSource.Handle == IntPtr.Zero)
                {
                    return;
                }

                if (RegisterHotKey(_hwndSource.Handle, HotkeyId, ModControl | ModAlt | ModNoRepeat, VkM))
                {
                    _hotkeyRegistered = true;
                    _hotkeyLabel = "Ctrl+Alt+M";
                }
                else if (RegisterHotKey(_hwndSource.Handle, HotkeyId, ModControl | ModAlt | ModShift | ModNoRepeat, VkM))
                {
                    _hotkeyRegistered = true;
                    _hotkeyLabel = "Ctrl+Shift+Alt+M";
                }
                else
                {
                    _hotkeyRegistered = false;
                }

                DiagnosticLog.Info(
                    $"MagicComponentController: global settings hotkey registered (ok={_hotkeyRegistered}, key={_hotkeyLabel}).");
            }

            private void UnregisterRecoveryHotkey()
            {
                if (!_hotkeyRegistered || _hwndSource.Handle == IntPtr.Zero)
                {
                    return;
                }

                _hotkeyRegistered = false;
                _ = UnregisterHotKey(_hwndSource.Handle, HotkeyId);
            }

            private void LoadTrayIconHandle()
            {
                try
                {
                    string? exePath = Process.GetCurrentProcess().MainModule?.FileName;
                    if (!string.IsNullOrEmpty(exePath))
                    {
                        ushort iconIndex = 0;
                        IntPtr hIcon = ExtractAssociatedIconW(IntPtr.Zero, new StringBuilder(exePath, 260), ref iconIndex);
                        if (hIcon != IntPtr.Zero)
                        {
                            _iconHandle = hIcon;
                            _ownsIconHandle = true;
                            return;
                        }
                    }
                }
                catch
                {
                }

                _iconHandle = LoadIconW(IntPtr.Zero, new IntPtr(IdiApplication));
                _ownsIconHandle = false;
            }

            private void RegisterIcon()
            {
                if (_disposed || _hwndSource.Handle == IntPtr.Zero)
                {
                    return;
                }

                bool isZh = CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
                var nid = new NOTIFYICONDATAW
                {
                    cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
                    hWnd = _hwndSource.Handle,
                    uID = TrayIconId,
                    uFlags = NifMessage | NifIcon | NifTip,
                    uCallbackMessage = WmTrayCallback,
                    hIcon = _iconHandle,
                    szTip = isZh
                        ? $"Magic 视界工具箱（点击或按 {_hotkeyLabel} 打开设置）"
                        : $"Magic Vision Toolbox (Click or {_hotkeyLabel} for Settings)"
                };

                _added = Shell_NotifyIconW(NimAdd, ref nid);
                DiagnosticLog.Info($"MagicComponentController: helper tray icon registered (ok={_added}).");
            }

            private void UnregisterIcon()
            {
                if (!_added || _hwndSource.Handle == IntPtr.Zero)
                {
                    return;
                }

                _added = false;
                var nid = new NOTIFYICONDATAW
                {
                    cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
                    hWnd = _hwndSource.Handle,
                    uID = TrayIconId
                };
                _ = Shell_NotifyIconW(NimDelete, ref nid);
            }

            private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
            {
                if (_disposed)
                {
                    return IntPtr.Zero;
                }

                if (msg == WmHotkey && wParam.ToInt32() == HotkeyId)
                {
                    handled = true;
                    DiagnosticLog.Info($"MagicComponentController: opening Settings via global hotkey ({_hotkeyLabel}).");
                    OpenToolboxSettingsWindowOnUi();
                    return IntPtr.Zero;
                }

                if (_taskbarCreatedMsg != 0 && (uint)msg == _taskbarCreatedMsg)
                {
                    RegisterIcon();
                    return IntPtr.Zero;
                }

                if ((uint)msg == WmTrayCallback)
                {
                    int mouseMsg = unchecked((int)(lParam.ToInt64() & 0xFFFF));
                    if (mouseMsg == WmLButtonUp || mouseMsg == WmLButtonDblClk)
                    {
                        handled = true;
                        OpenToolboxSettingsWindowOnUi();
                    }
                    else if (mouseMsg == WmRButtonUp || mouseMsg == WmContextMenu)
                    {
                        handled = true;
                        ShowContextMenu();
                    }
                }

                return IntPtr.Zero;
            }

            private void ShowContextMenu()
            {
                if (_disposed || _hwndSource.Handle == IntPtr.Zero)
                {
                    return;
                }

                IntPtr hMenu = CreatePopupMenu();
                if (hMenu == IntPtr.Zero)
                {
                    return;
                }

                try
                {
                    bool isZh = CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
                    _ = AppendMenuW(hMenu, MfString, new UIntPtr(CmdOpenSettings), isZh ? "打开 Magic 视界工具箱设置" : "Open Magic Toolbox Settings");
                    _ = SetMenuDefaultItem(hMenu, CmdOpenSettings, fByPos: 0);
                    _ = AppendMenuW(hMenu, MfSeparator, UIntPtr.Zero, null);
                    _ = AppendMenuW(hMenu, MfString, new UIntPtr(CmdRestoreTopBar), isZh ? "恢复顶部状态栏" : "Restore Top Status Bar");

                    if (AdaptiveSettingsStore.IsDockDisabled)
                    {
                        _ = AppendMenuW(hMenu, MfString, new UIntPtr(CmdRestoreDock), isZh ? "恢复底部 Dock 栏" : "Restore Bottom Dock");
                    }

                    if (AdaptiveSettingsStore.IsNativeWindowsDesktopEnabled)
                    {
                        _ = AppendMenuW(hMenu, MfString, new UIntPtr(CmdRestoreDesktop), isZh ? "恢复荣耀桌面接管" : "Restore HONOR Desktop");
                    }

                    _ = GetCursorPos(out POINT pt);
                    _ = SetForegroundWindow(_hwndSource.Handle);
                    uint cmd = TrackPopupMenuEx(
                        hMenu,
                        TpmReturnCmd | TpmRightButton | TpmNonotify,
                        pt.X,
                        pt.Y,
                        _hwndSource.Handle,
                        IntPtr.Zero);
                    _ = PostMessageW(_hwndSource.Handle, 0, IntPtr.Zero, IntPtr.Zero);

                    switch (cmd)
                    {
                        case CmdOpenSettings:
                            OpenToolboxSettingsWindowOnUi();
                            break;
                        case CmdRestoreTopBar:
                            AdaptiveSettingsStore.SetModuleEnabled(ToolboxModuleIds.DisableTopBar, false);
                            break;
                        case CmdRestoreDock:
                            AdaptiveSettingsStore.SetModuleEnabled(ToolboxModuleIds.DisableDock, false);
                            break;
                        case CmdRestoreDesktop:
                            AdaptiveSettingsStore.SetModuleEnabled(ToolboxModuleIds.NativeWindowsDesktop, false);
                            break;
                    }
                }
                finally
                {
                    _ = DestroyMenu(hMenu);
                }
            }

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                UnregisterRecoveryHotkey();
                UnregisterIcon();
                try
                {
                    _hwndSource.RemoveHook(WndProc);
                    _hwndSource.Dispose();
                }
                catch
                {
                }

                if (_ownsIconHandle && _iconHandle != IntPtr.Zero)
                {
                    _ = DestroyIcon(_iconHandle);
                    _iconHandle = IntPtr.Zero;
                    _ownsIconHandle = false;
                }
            }
        }

        #region Win32 Interop

        private const int SwShow = 5;
        private const int IdiApplication = 32512;

        private const uint NimAdd = 0x00000000;
        private const uint NimDelete = 0x00000002;
        private const uint NifMessage = 0x00000001;
        private const uint NifIcon = 0x00000002;
        private const uint NifTip = 0x00000004;

        private const int WmLButtonUp = 0x0202;
        private const int WmLButtonDblClk = 0x0203;
        private const int WmRButtonUp = 0x0205;
        private const int WmContextMenu = 0x007B;
        private const int WmHotkey = 0x0312;

        private const uint ModAlt = 0x0001;
        private const uint ModControl = 0x0002;
        private const uint ModShift = 0x0004;
        private const uint ModNoRepeat = 0x4000;
        private const uint VkM = 0x4D;
        private const uint AsfwAny = 0xFFFFFFFFu;

        private const uint MfString = 0x00000000;
        private const uint MfSeparator = 0x00000800;
        private const uint TpmRightButton = 0x0002;
        private const uint TpmNonotify = 0x0080;
        private const uint TpmReturnCmd = 0x0100;

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NOTIFYICONDATAW
        {
            public uint cbSize;
            public IntPtr hWnd;
            public uint uID;
            public uint uFlags;
            public uint uCallbackMessage;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szTip;
            public uint dwState;
            public uint dwStateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string szInfo;
            public uint uVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
            public string szInfoTitle;
            public uint dwInfoFlags;
            public Guid guidItem;
            public IntPtr hBalloonIcon;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr ExtractAssociatedIconW(IntPtr hInst, StringBuilder lpIconPath, ref ushort lpiIcon);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint RegisterWindowMessageW(string lpString);

        [DllImport("user32.dll")]
        private static extern IntPtr CreatePopupMenu();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, UIntPtr uIDNewItem, string? lpNewItem);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetMenuDefaultItem(IntPtr hMenu, uint uItem, uint fByPos);

        [DllImport("user32.dll")]
        private static extern uint TrackPopupMenuEx(IntPtr hMenu, uint uFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyMenu(IntPtr hMenu);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AllowSetForegroundWindow(uint dwProcessId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        #endregion
    }
}
