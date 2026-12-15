using System;
using System.Linq.Expressions;
using Expression = System.Linq.Expressions.Expression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace TopBarAdaptiveColor
{
    /// <summary>
    /// Adds native Windows Quick Link menu (Win + X) when right-clicking the Windows Start button
    /// ("utility:start") on Honor Magic Vision's bottom Dock (MagicTaskbarWpf.MainWindow).
    /// Supports both the primary NativeCompositionDockWindow backend (ItemContextRequested event)
    /// and a WPF PreviewMouseRightButtonUp fallback, with zero modification of official binaries.
    /// </summary>
    internal sealed class DockStartRightClickEnhancer : IDisposable
    {
        private const string StartItemId = "utility:start";
        private const long TriggerDebounceMs = 280;
        private const int MaxInitialAttachPolls = 30;

        private readonly Window _dockWindow;
        private readonly FieldInfo? _compositionNativeWindowField;
        private readonly DispatcherTimer _attachPollTimer;
        private readonly MouseButtonEventHandler _wpfRightUpHandler;

        private object? _hookedCompositionWindow;
        private EventInfo? _hookedItemContextEvent;
        private Delegate? _hookedItemContextDelegate;
        private PropertyInfo? _dockItemIdProp;
        private int _initialAttachPolls;
        private long _lastTriggerTick;
        private bool _disposed;

        public DockStartRightClickEnhancer(Window dockWindow)
        {
            _dockWindow = dockWindow ?? throw new ArgumentNullException(nameof(dockWindow));

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            _compositionNativeWindowField = dockWindow.GetType().GetField("_compositionNativeWindow", flags);

            _attachPollTimer = new DispatcherTimer(DispatcherPriority.Background, dockWindow.Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(500)
            };
            _attachPollTimer.Tick += OnAttachPollTimerTick;

            _wpfRightUpHandler = new MouseButtonEventHandler(OnDockPreviewMouseRightButtonUp);

            _dockWindow.Loaded += OnDockWindowLifecycleSignal;
            _dockWindow.IsVisibleChanged += OnDockWindowIsVisibleChanged;
            _dockWindow.LayoutUpdated += OnDockWindowLayoutUpdated;
            _dockWindow.Closed += OnDockWindowClosed;
            _dockWindow.AddHandler(
                UIElement.PreviewMouseRightButtonUpEvent,
                _wpfRightUpHandler,
                handledEventsToo: true);

            if (!TryEnsureCompositionHook())
            {
                _attachPollTimer.Start();
            }

            DiagnosticLog.Info(
                $"DockStartRightClickEnhancer attached to MainWindow (compField={_compositionNativeWindowField != null}, hooked={_hookedCompositionWindow != null}).");
        }

        private void OnAttachPollTimerTick(object? sender, EventArgs e)
        {
            if (_disposed)
            {
                _attachPollTimer.Stop();
                return;
            }

            _initialAttachPolls++;
            if (TryEnsureCompositionHook() || _initialAttachPolls >= MaxInitialAttachPolls)
            {
                _attachPollTimer.Stop();
            }
        }

        private void OnDockWindowLifecycleSignal(object sender, RoutedEventArgs e)
        {
            if (!_disposed)
            {
                TryEnsureCompositionHook();
            }
        }

        private void OnDockWindowIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (!_disposed && e.NewValue is true)
            {
                TryEnsureCompositionHook();
            }
        }

        private void OnDockWindowLayoutUpdated(object? sender, EventArgs e)
        {
            if (_disposed || _compositionNativeWindowField == null)
            {
                return;
            }

            // Re-hook transparently if DirectComposition host was recreated (e.g., display change / device loss).
            object? current = _compositionNativeWindowField.GetValue(_dockWindow);
            if (current != null && !ReferenceEquals(current, _hookedCompositionWindow))
            {
                TryEnsureCompositionHook();
            }
        }

        private bool TryEnsureCompositionHook()
        {
            if (_disposed || _compositionNativeWindowField == null)
            {
                return false;
            }

            try
            {
                object? ncdw = _compositionNativeWindowField.GetValue(_dockWindow);
                if (ncdw == null)
                {
                    return false;
                }

                if (ReferenceEquals(ncdw, _hookedCompositionWindow))
                {
                    return true;
                }

                UnhookCurrentCompositionWindow();

                const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                EventInfo? evt = ncdw.GetType().GetEvent("ItemContextRequested", flags);
                MethodInfo? addMethod = evt?.GetAddMethod(nonPublic: true);
                if (evt?.EventHandlerType == null || addMethod == null)
                {
                    return false;
                }

                Delegate? handler = BuildItemContextDelegate(evt.EventHandlerType);
                if (handler == null)
                {
                    return false;
                }

                // Use GetAddMethod(nonPublic: true) so both public and internal events attach cleanly.
                addMethod.Invoke(ncdw, new object[] { handler });
                _hookedCompositionWindow = ncdw;
                _hookedItemContextEvent = evt;
                _hookedItemContextDelegate = handler;
                DiagnosticLog.Info("DockStartRightClickEnhancer hooked NativeCompositionDockWindow.ItemContextRequested.");
                return true;
            }
            catch (Exception ex)
            {
                DiagnosticLog.Warn($"DockStartRightClickEnhancer hook failed: {ex.Message}");
                return false;
            }
        }

        private Delegate? BuildItemContextDelegate(Type handlerType)
        {
            if (handlerType == typeof(Action<string>))
            {
                return (Action<string>)OnCompositionItemContextRequested;
            }

            MethodInfo? invoke = handlerType.GetMethod("Invoke");
            if (invoke == null)
            {
                return null;
            }

            ParameterInfo[] parameters = invoke.GetParameters();
            MethodInfo targetMethod = typeof(DockStartRightClickEnhancer).GetMethod(
                nameof(OnCompositionItemContextRequested),
                BindingFlags.Instance | BindingFlags.NonPublic)!;

            if (parameters.Length == 1)
            {
                ParameterExpression p0 = Expression.Parameter(parameters[0].ParameterType, "itemId");
                Expression argExpr = parameters[0].ParameterType == typeof(string)
                    ? (Expression)p0
                    : Expression.Convert(p0, typeof(string));
                MethodCallExpression call = Expression.Call(Expression.Constant(this), targetMethod, argExpr);
                return Expression.Lambda(handlerType, call, p0).Compile();
            }

            if (parameters.Length == 2)
            {
                ParameterExpression p0 = Expression.Parameter(parameters[0].ParameterType, "sender");
                ParameterExpression p1 = Expression.Parameter(parameters[1].ParameterType, "itemId");
                Expression argExpr = parameters[1].ParameterType == typeof(string)
                    ? (Expression)p1
                    : Expression.Convert(p1, typeof(string));
                MethodCallExpression call = Expression.Call(Expression.Constant(this), targetMethod, argExpr);
                return Expression.Lambda(handlerType, call, p0, p1).Compile();
            }

            return null;
        }

        private void UnhookCurrentCompositionWindow()
        {
            if (_hookedCompositionWindow != null && _hookedItemContextEvent != null && _hookedItemContextDelegate != null)
            {
                try
                {
                    MethodInfo? removeMethod = _hookedItemContextEvent.GetRemoveMethod(nonPublic: true);
                    removeMethod?.Invoke(_hookedCompositionWindow, new object[] { _hookedItemContextDelegate });
                }
                catch
                {
                }
            }

            _hookedCompositionWindow = null;
            _hookedItemContextEvent = null;
            _hookedItemContextDelegate = null;
        }

        private void OnCompositionItemContextRequested(string? itemId)
        {
            if (_disposed || !AdaptiveSettingsStore.IsDockStartNativeMenuEnabled)
            {
                return;
            }

            if (!string.Equals(itemId, StartItemId, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            TriggerNativeWinXMenu("composition");
        }

        private void OnDockPreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_disposed || !AdaptiveSettingsStore.IsDockStartNativeMenuEnabled)
            {
                return;
            }

            try
            {
                if (IsStartItemVisual(e.OriginalSource as DependencyObject))
                {
                    e.Handled = true;
                    TriggerNativeWinXMenu("wpf-fallback");
                }
            }
            catch
            {
            }
        }

        private bool IsStartItemVisual(DependencyObject? source)
        {
            DependencyObject? cur = source;
            for (int depth = 0; depth < 12 && cur != null; depth++)
            {
                if (cur is FrameworkElement fe && fe.DataContext != null)
                {
                    object dc = fe.DataContext;
                    if (_dockItemIdProp == null || _dockItemIdProp.DeclaringType != dc.GetType())
                    {
                        PropertyInfo? p = dc.GetType().GetProperty("Id", BindingFlags.Instance | BindingFlags.Public);
                        if (p?.PropertyType == typeof(string))
                        {
                            _dockItemIdProp = p;
                        }
                    }

                    if (_dockItemIdProp != null && _dockItemIdProp.DeclaringType == dc.GetType())
                    {
                        string? id = _dockItemIdProp.GetValue(dc) as string;
                        if (string.Equals(id, StartItemId, StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                }

                cur = VisualTreeHelper.GetParent(cur) ?? LogicalTreeHelper.GetParent(cur);
            }

            return false;
        }

        private void TriggerNativeWinXMenu(string source)
        {
            long now = Environment.TickCount64;
            long prev = Interlocked.Read(ref _lastTriggerTick);
            if (prev != 0 && now - prev < TriggerDebounceMs)
            {
                return;
            }

            Interlocked.Exchange(ref _lastTriggerTick, now);

            IntPtr dockHwnd = IntPtr.Zero;
            try
            {
                dockHwnd = new WindowInteropHelper(_dockWindow).Handle;
            }
            catch
            {
            }

            // Attempt the foreground hand-off immediately while the physical click input is freshest;
            // Windows silently drops SendInput destined for a higher-IL foreground window (UIPI).
            if (dockHwnd != IntPtr.Zero)
            {
                TryPromoteForegroundQuick(dockHwnd);
            }

            DiagnosticLog.Info(
                $"DockStartRightClickEnhancer: opening native Windows Start menu (Win+X) via {source} (dockHwnd=0x{dockHwnd.ToInt64():X}).");
            ThreadPool.UnsafeQueueUserWorkItem(_ => SendWinXChordOnWorker(dockHwnd), null);
        }

        private void TryPromoteForegroundQuick(IntPtr dockHwnd)
        {
            try
            {
                if (IsCurrentProcessElevated())
                {
                    return;
                }

                IntPtr fg = GetForegroundWindow();
                if (fg == IntPtr.Zero)
                {
                    return;
                }

                uint fgPid;
                _ = GetWindowThreadProcessId(fg, out fgPid);
                if (fgPid == 0 || fgPid == (uint)Environment.ProcessId || !IsPidInaccessible(fgPid))
                {
                    return;
                }

                _ = SetForegroundWindow(dockHwnd);
            }
            catch
            {
            }
        }

        private void SendWinXChordOnWorker(IntPtr dockHwnd)
        {
            try
            {
                // Wait briefly until the physical right mouse button is released so Explorer's Win+X menu
                // does not immediately misinterpret a lingering RMB state.
                for (int i = 0; i < 100; i++)
                {
                    if ((GetAsyncKeyState(VkRButton) & 0x8000) == 0)
                    {
                        break;
                    }
                    Thread.Sleep(2);
                }

                uint selfPid = (uint)Environment.ProcessId;
                bool elevated = IsCurrentProcessElevated();
                IntPtr fgBefore = GetForegroundWindow();
                uint fgBeforePid = 0;
                if (fgBefore != IntPtr.Zero)
                {
                    _ = GetWindowThreadProcessId(fgBefore, out fgBeforePid);
                }
                bool fgForeign = fgBeforePid != 0 && fgBeforePid != selfPid;
                bool fgInaccessible = fgForeign && IsForegroundWindowInaccessible();

                // Grant Shell / Explorer foreground permission so the native Win+X popup receives keyboard focus immediately.
                _ = AllowSetForegroundWindow(AsfwAny);
                IntPtr trayWnd = FindWindowW("Shell_TrayWnd", null);
                if (trayWnd != IntPtr.Zero)
                {
                    _ = GetWindowThreadProcessId(trayWnd, out uint shellPid);
                    if (shellPid != 0)
                    {
                        _ = AllowSetForegroundWindow(shellPid);
                    }
                }

                // UIPI silently discards SendInput targeting a higher-IL foreground window (e.g. an elevated terminal)
                // while still reporting all events as inserted. Move foreground to a dock window of our own process first,
                // retrying briefly because the foreground hand-off permission can lag behind the physical click.
                if (!elevated && fgForeign && fgInaccessible)
                {
                    IntPtr fallbackTarget = dockHwnd != IntPtr.Zero ? dockHwnd : FindWindowW("Progman", null);
                    if (fallbackTarget != IntPtr.Zero)
                    {
                        bool setOk = false;
                        bool setOkUi = false;
                        IntPtr fgAfter = fgBefore;
                        uint fgAfterPid = fgBeforePid;
                        int attempt = 0;
                        long deadline = Environment.TickCount64 + 700;
                        while (true)
                        {
                            attempt++;
                            if ((attempt & 1) == 1)
                            {
                                if (SetForegroundWindow(fallbackTarget))
                                {
                                    setOk = true;
                                }
                            }
                            else
                            {
                                int variant = (attempt / 2) % 3;
                                if (variant == 0)
                                {
                                    try
                                    {
                                        if (_dockWindow.Dispatcher.Invoke(
                                            () => SetForegroundWindow(fallbackTarget),
                                            DispatcherPriority.Send))
                                        {
                                            setOkUi = true;
                                        }
                                    }
                                    catch
                                    {
                                    }
                                }
                                else if (variant == 1)
                                {
                                    AttachForegroundThreadAndActivate(fallbackTarget);
                                }
                                else
                                {
                                    try
                                    {
                                        SwitchToThisWindow(fallbackTarget, true);
                                    }
                                    catch
                                    {
                                    }
                                }
                            }

                            fgAfter = GetForegroundWindow();
                            fgAfterPid = 0;
                            if (fgAfter != IntPtr.Zero)
                            {
                                _ = GetWindowThreadProcessId(fgAfter, out fgAfterPid);
                            }

                            bool ownForeground = fgAfterPid == selfPid;
                            bool accessibleForeground = fgAfterPid != 0 && !IsPidInaccessible(fgAfterPid);
                            if (ownForeground || accessibleForeground)
                            {
                                break;
                            }
                            if (attempt >= 14 || Environment.TickCount64 >= deadline)
                            {
                                break;
                            }
                            Thread.Sleep(12);
                        }

                        DiagnosticLog.Info(
                            $"DockStartRightClickEnhancer: foreground handoff selfPid={selfPid} elevated={elevated} fgBefore=0x{fgBefore.ToInt64():X}(pid={fgBeforePid}) attempts={attempt} setOk={setOk} setOkUi={setOkUi} target=0x{fallbackTarget.ToInt64():X} fgAfter=0x{fgAfter.ToInt64():X}(pid={fgAfterPid}) ownForeground={fgAfterPid == selfPid}.");
                    }
                }
                else
                {
                    DiagnosticLog.Info(
                        $"DockStartRightClickEnhancer: foreground state selfPid={selfPid} elevated={elevated} fg=0x{fgBefore.ToInt64():X}(pid={fgBeforePid}) foreign={fgForeign} inaccessible={fgInaccessible}.");
                }

                ushort lwinScan = (ushort)MapVirtualKeyW(VkLWin, 0);
                ushort xScan = (ushort)MapVirtualKeyW(VkX, 0);

                int popupsBefore = CountWinXPopups();

                INPUT[] downInputs =
                {
                    CreateKeyboardInput(VkLWin, lwinScan, KeyEventFExtendedKey),
                    CreateKeyboardInput(VkX, xScan, 0)
                };

                INPUT[] upInputs =
                {
                    CreateKeyboardInput(VkX, xScan, KeyEventFKeyUp),
                    CreateKeyboardInput(VkLWin, lwinScan, KeyEventFExtendedKey | KeyEventFKeyUp)
                };

                int inputSize = Marshal.SizeOf<INPUT>();
                uint sentDown = SendInput((uint)downInputs.Length, downInputs, inputSize);
                int downErr = sentDown == downInputs.Length ? 0 : Marshal.GetLastWin32Error();

                Thread.Sleep(25);

                uint sentUp = SendInput((uint)upInputs.Length, upInputs, inputSize);
                int upErr = sentUp == upInputs.Length ? 0 : Marshal.GetLastWin32Error();

                if (sentDown != downInputs.Length || sentUp != upInputs.Length)
                {
                    DiagnosticLog.Warn(
                        $"DockStartRightClickEnhancer: SendInput(Win+X) partial/failed down={sentDown}(err={downErr}) up={sentUp}(err={upErr}) cbSize={inputSize}.");
                }

                Thread.Sleep(250);
                int popupsAfter = CountWinXPopups();
                DiagnosticLog.Info(
                    $"DockStartRightClickEnhancer: Win+X sent down={sentDown}/{downInputs.Length} up={sentUp}/{upInputs.Length} popupsBefore={popupsBefore} popupsAfter={popupsAfter}.");
            }
            catch (Exception ex)
            {
                DiagnosticLog.Warn($"DockStartRightClickEnhancer: SendWinXChordOnWorker failed: {ex.Message}");
            }
        }

        private static void AttachForegroundThreadAndActivate(IntPtr target)
        {
            uint curTid = GetCurrentThreadId();
            IntPtr fg = GetForegroundWindow();
            uint fgTid = 0;
            if (fg != IntPtr.Zero)
            {
                uint fgPid;
                fgTid = GetWindowThreadProcessId(fg, out fgPid);
            }

            bool attached = false;
            try
            {
                if (fgTid != 0 && curTid != fgTid)
                {
                    attached = AttachThreadInput(curTid, fgTid, true);
                }
                _ = BringWindowToTop(target);
                _ = SetForegroundWindow(target);
                _ = SetFocus(target);
            }
            catch
            {
            }
            finally
            {
                if (attached && fgTid != 0)
                {
                    try
                    {
                        _ = AttachThreadInput(curTid, fgTid, false);
                    }
                    catch
                    {
                    }
                }
            }
        }

        private static int CountWinXPopups()
        {
            int count = 0;
            try
            {
                EnumWindows((h, l) =>
                {
                    if (IsWindowVisible(h))
                    {
                        var sb = new System.Text.StringBuilder(128);
                        if (GetClassNameW(h, sb, sb.Capacity) > 0 && sb.ToString().Contains("Xaml_WindowedPopupClass", StringComparison.Ordinal))
                        {
                            count++;
                        }
                    }
                    return true;
                }, IntPtr.Zero);
            }
            catch
            {
            }
            return count;
        }

        private static bool IsCurrentProcessElevated()
        {
            try
            {
                using WindowsIdentity id = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        private static bool IsPidInaccessible(uint pid)
        {
            if (pid == 0 || pid == (uint)Environment.ProcessId)
            {
                return false;
            }

            IntPtr hProc = OpenProcess(ProcessQueryInformation, false, pid);
            if (hProc == IntPtr.Zero)
            {
                return Marshal.GetLastWin32Error() == ErrorAccessDenied;
            }

            CloseHandle(hProc);
            return false;
        }

        private static bool IsForegroundWindowInaccessible()
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero)
            {
                return false;
            }

            _ = GetWindowThreadProcessId(fg, out uint fgPid);
            return IsPidInaccessible(fgPid);
        }

        private static INPUT CreateKeyboardInput(ushort vk, ushort scan, uint flags)
        {
            return new INPUT
            {
                type = InputKeyboard,
                U = new INPUTUNION
                {
                    ki = new KEYBDINPUT
                    {
                        wVk = vk,
                        wScan = scan,
                        dwFlags = flags,
                        time = 0,
                        dwExtraInfo = IntPtr.Zero
                    }
                }
            };
        }

        private void OnDockWindowClosed(object? sender, EventArgs e)
        {
            Dispose();
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _attachPollTimer.Stop();
            _attachPollTimer.Tick -= OnAttachPollTimerTick;
            _dockWindow.Loaded -= OnDockWindowLifecycleSignal;
            _dockWindow.IsVisibleChanged -= OnDockWindowIsVisibleChanged;
            _dockWindow.LayoutUpdated -= OnDockWindowLayoutUpdated;
            _dockWindow.Closed -= OnDockWindowClosed;
            _dockWindow.RemoveHandler(UIElement.PreviewMouseRightButtonUpEvent, _wpfRightUpHandler);
            UnhookCurrentCompositionWindow();
        }

        #region Win32 Interop

        private const uint InputKeyboard = 1;
        private const uint KeyEventFExtendedKey = 0x0001;
        private const uint KeyEventFKeyUp = 0x0002;
        private const ushort VkLWin = 0x5B;
        private const ushort VkX = 0x58;
        private const int VkRButton = 0x02;
        private const uint AsfwAny = 0xFFFFFFFFu;
        private const uint ProcessQueryInformation = 0x0400;
        private const int ErrorAccessDenied = 5;

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public INPUTUNION U;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct INPUTUNION
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, [In] INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKeyW(uint uCode, uint uMapType);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern bool AllowSetForegroundWindow(uint dwProcessId);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowW(string? lpClassName, string? lpWindowName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("user32.dll")]
        private static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr SetFocus(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern void SwitchToThisWindow(IntPtr hWnd, bool fAltTab);

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassNameW(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

        #endregion
    }
}
