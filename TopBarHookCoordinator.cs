using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace TopBarAdaptiveColor
{
    internal static class TopBarHookCoordinator
    {
        private const string TopBarWindowTypeName = "MagicTaskbarWpf.TopBarWindow";
        private const string TopBarSettingsWindowTypeName = "MagicTaskbarWpf.TopBarSettingsWindow";
        private const string TopBarAcrylicPopupWindowTypeName = "MagicTaskbarWpf.TopBarAcrylicPopupWindow";
        private const string DockPreviewWindowTypeName = "MagicTaskbarWpf.DockPreviewWindow";
        private const string DockAcrylicMenuWindowTypeName = "MagicTaskbarWpf.DockAcrylicMenuWindow";
        private const string DockMainWindowTypeName = "MagicTaskbarWpf.MainWindow";

        private static readonly ConditionalWeakTable<Window, AdaptiveTopBarController> Controllers = new();
        private static readonly ConditionalWeakTable<Window, HiddenTrayPinEnhancer> HiddenTrayPinEnhancers = new();
        private static readonly ConditionalWeakTable<Window, DockPreviewEnhancer> DockPreviewEnhancers = new();
        private static readonly ConditionalWeakTable<Window, DockStartRightClickEnhancer> DockStartEnhancers = new();
        private static readonly ConditionalWeakTable<Window, DockMotionBoostEnhancer> DockMotionBoostEnhancers = new();
        private static Timer? _uiPollTimer;
        private static int _uiHooked;

        public static void ScheduleAttach()
        {
            _uiPollTimer = new Timer(_ => TryHookApplication(), null, 50, 100);
        }

        private static void TryHookApplication()
        {
            if (Volatile.Read(ref _uiHooked) == 1)
            {
                return;
            }

            try
            {
                Application? app = Application.Current;
                Dispatcher? dispatcher = app?.Dispatcher;
                if (app == null || dispatcher == null || dispatcher.HasShutdownStarted)
                {
                    return;
                }

                if (Interlocked.Exchange(ref _uiHooked, 1) == 1)
                {
                    return;
                }

                _uiPollTimer?.Dispose();
                _uiPollTimer = null;

                dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(AttachOnUiThread));
            }
            catch (Exception ex)
            {
                DiagnosticLog.Warn($"TryHookApplication error: {ex.GetType().Name}: {ex.Message}");
            }
        }

        private static void AttachOnUiThread()
        {
            try
            {
                EventManager.RegisterClassHandler(
                    typeof(Window),
                    FrameworkElement.LoadedEvent,
                    new RoutedEventHandler(OnAnyWindowLoaded),
                    handledEventsToo: true);

                Application? app = Application.Current;
                NativeDesktopController.Initialize();
                MagicComponentController.Initialize(app);
                DesktopRightClickAccelerator.Initialize(app?.Dispatcher);
                if (app != null)
                {
                    var snapshot = new System.Collections.Generic.List<Window>();
                    foreach (Window w in app.Windows)
                    {
                        snapshot.Add(w);
                    }
                    foreach (Window w in snapshot)
                    {
                        TryAttachWindow(w);
                    }
                }

                DiagnosticLog.Info("TopBarHookCoordinator registered Window.Loaded handler.");
            }
            catch (Exception ex)
            {
                DiagnosticLog.Warn($"AttachOnUiThread failed: {ex}");
            }
        }

        private static void OnAnyWindowLoaded(object sender, RoutedEventArgs e)
        {
            if (sender is Window w)
            {
                TryAttachWindow(w);
            }
        }

        private static void TryAttachWindow(Window w)
        {
            if (MagicComponentController.ShouldSuppressWindow(w))
            {
                return;
            }

            string? fullName = w.GetType().FullName;
            if (string.Equals(fullName, TopBarWindowTypeName, StringComparison.Ordinal))
            {
                if (!Controllers.TryGetValue(w, out _))
                {
                    var controller = new AdaptiveTopBarController(w);
                    Controllers.Add(w, controller);
                }
                if (!HiddenTrayPinEnhancers.TryGetValue(w, out _))
                {
                    HiddenTrayPinEnhancers.Add(w, new HiddenTrayPinEnhancer(w));
                }
                MagicComponentController.OnTopBarWindowAttached(w);
                return;
            }

            if (string.Equals(fullName, TopBarSettingsWindowTypeName, StringComparison.Ordinal))
            {
                if (MagicComponentController.IsPrewarmingSettingsWindow)
                {
                    MagicComponentController.OnPrewarmSettingsWindowLoaded(w);
                }
                TopBarSettingsInjector.Attach(w);
                TopBarSettingsFastReuse.Attach(w);
                return;
            }

            if (string.Equals(fullName, TopBarAcrylicPopupWindowTypeName, StringComparison.Ordinal))
            {
                TopBarAcrylicPopupClamper.Attach(w);
                return;
            }

            if (string.Equals(fullName, DockPreviewWindowTypeName, StringComparison.Ordinal))
            {
                if (!DockPreviewEnhancers.TryGetValue(w, out _))
                {
                    DockPreviewEnhancers.Add(w, new DockPreviewEnhancer(w));
                }
                return;
            }

            if (string.Equals(fullName, DockAcrylicMenuWindowTypeName, StringComparison.Ordinal))
            {
                MagicComponentController.AttachDockMenuWindow(w);
                return;
            }

            if (string.Equals(fullName, DockMainWindowTypeName, StringComparison.Ordinal))
            {
                ScheduleDockEnhancerAttach(w);
            }
        }

        private static void ScheduleDockEnhancerAttach(Window dockWindow)
        {
            Dispatcher? dispatcher = dockWindow.Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted)
            {
                return;
            }

            // Keep the first moments after TopBar appears completely free of heavy Dock hooking work
            // so the user's very first TopBar click is not queued behind reflection/composition setup.
            bool closed = false;
            dockWindow.Closed += (s, e) => closed = true;
            var timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(600)
            };
            timer.Tick += (s, e) =>
            {
                timer.Stop();
                if (closed || dispatcher.HasShutdownStarted)
                {
                    return;
                }

                if (!DockStartEnhancers.TryGetValue(dockWindow, out _))
                {
                    DockStartEnhancers.Add(dockWindow, new DockStartRightClickEnhancer(dockWindow));
                }
                if (!DockMotionBoostEnhancers.TryGetValue(dockWindow, out _))
                {
                    DockMotionBoostEnhancers.Add(dockWindow, new DockMotionBoostEnhancer(dockWindow));
                }
            };
            timer.Start();
        }
    }
}
