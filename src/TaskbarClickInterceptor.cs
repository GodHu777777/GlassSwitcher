using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Automation;

namespace GlassSwitcher
{
    internal class TaskbarButtonInfo
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
        public string AppId;
        public string RawName;
        public string CleanName;
        public int ReportedCount;
        public string MatchedAppKey;
        public int LiveWindowCount;
    }

    /// <summary>
    /// Brings macOS Dock one-click behavior to the Windows 10/11 taskbar:
    /// Left-clicking any multi-window app icon on the taskbar immediately raises ALL windows
    /// of that app to the front in one click instead of popping up Windows' thumbnail picker.
    ///
    /// Performance &amp; safety design:
    /// - UI Automation scanning runs strictly on a dedicated background STA thread.
    /// - WH_MOUSE_LL performs ONLY an in-memory rect check (~5 ns outside taskbar, ~0.5 us on taskbar)
    ///   with zero COM/UIA/IPC calls inside the mouse hook.
    /// - Unlaunched pinned icons, single-window apps, Shift+Click, Middle-Click, Right-Click,
    ///   hover previews, Start/Tray/System buttons are 100% untouched.
    /// </summary>
    internal class TaskbarClickInterceptor : IDisposable
    {
        private const uint WM_QUIT = 0x0012;
        private static readonly Regex RunningCountRegex = new Regex(
            @"\s*[-–—]\s*(\d+)\s*(?:个运行窗口|个正在运行的窗口|running\s+windows?)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex PinnedSuffixRegex = new Regex(
            @"\s*(?:已固定|[-–—]?\s*Pinned)\s*$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly AppConfig _config;
        private readonly WindowTracker _tracker;
        private readonly Action<string, string, string> _onMultiWindowClick;

        private readonly AutoResetEvent _refreshSignal = new AutoResetEvent(false);
        private readonly ManualResetEvent _hookReady = new ManualResetEvent(false);
        private readonly Thread _refreshThread;
        private readonly Thread _hookThread;

        private NativeMethods.LowLevelMouseProc _mouseProc;
        private IntPtr _mouseHookId = IntPtr.Zero;
        private uint _hookThreadId;

        private volatile NativeMethods.RECT[] _taskbarRects = new NativeMethods.RECT[0];
        private volatile TaskbarButtonInfo[] _buttons = new TaskbarButtonInfo[0];
        private volatile int _lastRefreshRequestTick;
        private volatile bool _swallowNextLButtonUp;
        private volatile int _swallowUpExpireTick;
        private volatile bool _disposed;

        public TaskbarClickInterceptor(AppConfig config, WindowTracker tracker, Action<string, string, string> onMultiWindowClick)
        {
            _config = config;
            _tracker = tracker;
            _onMultiWindowClick = onMultiWindowClick;

            _refreshThread = new Thread(RefreshLoopMain);
            _refreshThread.IsBackground = true;
            _refreshThread.SetApartmentState(ApartmentState.STA);
            _refreshThread.Name = "GlassSwitcher_TaskbarUIA";
            _refreshThread.Start();

            _hookThread = new Thread(MouseHookThreadMain);
            _hookThread.IsBackground = true;
            _hookThread.Priority = ThreadPriority.Highest;
            _hookThread.Name = "GlassSwitcher_MouseHook";
            _hookThread.Start();
            _hookReady.WaitOne(2000);

            _tracker.OnWindowsChanged += OnTrackerWindowsChanged;
            RequestRefresh(0);
        }

        private void OnTrackerWindowsChanged()
        {
            RequestRefresh(220);
        }

        public void RequestRefresh(int minIntervalMs)
        {
            if (_disposed) return;
            int now = Environment.TickCount;
            if (minIntervalMs > 0 && unchecked(now - _lastRefreshRequestTick) < minIntervalMs)
                return;
            _lastRefreshRequestTick = now;
            try { _refreshSignal.Set(); } catch { }
        }

        public TaskbarButtonInfo[] RefreshSnapshotSync()
        {
            RefreshSnapshotInternal();
            return _buttons;
        }

        private void RefreshLoopMain()
        {
            while (!_disposed)
            {
                _refreshSignal.WaitOne(4000);
                if (_disposed) break;
                try
                {
                    RefreshSnapshotInternal();
                }
                catch { }
            }
        }

        private void RefreshSnapshotInternal()
        {
            List<IntPtr> trayHwnds = new List<IntPtr>();
            List<NativeMethods.RECT> rects = new List<NativeMethods.RECT>();

            IntPtr primaryTray = NativeMethods.FindWindow("Shell_TrayWnd", null);
            if (primaryTray != IntPtr.Zero)
            {
                trayHwnds.Add(primaryTray);
                NativeMethods.RECT r;
                if (NativeMethods.GetWindowRect(primaryTray, out r))
                    rects.Add(r);
            }

            IntPtr secTray = IntPtr.Zero;
            while (true)
            {
                secTray = NativeMethods.FindWindowEx(IntPtr.Zero, secTray, "Shell_SecondaryTrayWnd", null);
                if (secTray == IntPtr.Zero) break;
                trayHwnds.Add(secTray);
                NativeMethods.RECT r;
                if (NativeMethods.GetWindowRect(secTray, out r))
                    rects.Add(r);
            }

            _taskbarRects = rects.ToArray();

            if (!_config.TaskbarOneClick || trayHwnds.Count == 0)
            {
                _buttons = new TaskbarButtonInfo[0];
                return;
            }

            List<AppGroup> liveGroups = _tracker.GetAppGroups();
            List<TaskbarButtonInfo> result = new List<TaskbarButtonInfo>();

            CacheRequest cr = new CacheRequest();
            cr.Add(AutomationElement.AutomationIdProperty);
            cr.Add(AutomationElement.NameProperty);
            cr.Add(AutomationElement.BoundingRectangleProperty);

            System.Windows.Automation.Condition win11Cond = new PropertyCondition(
                AutomationElement.ClassNameProperty,
                "Taskbar.TaskListButtonAutomationPeer");

            foreach (IntPtr trayHwnd in trayHwnds)
            {
                try
                {
                    AutomationElement root = AutomationElement.FromHandle(trayHwnd);
                    if (root == null) continue;

                    AutomationElementCollection found = null;
                    using (cr.Activate())
                    {
                        found = root.FindAll(TreeScope.Descendants, win11Cond);
                    }

                    // Windows 10 fallback if Win11 XAML taskbar peer isn't present
                    if (found == null || found.Count == 0)
                    {
                        AutomationElement listEl = root.FindFirst(TreeScope.Descendants,
                            new PropertyCondition(AutomationElement.ClassNameProperty, "MSTaskListWClass"));
                        if (listEl != null)
                        {
                            using (cr.Activate())
                            {
                                found = listEl.FindAll(TreeScope.Children,
                                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
                            }
                        }
                    }

                    if (found == null) continue;

                    for (int i = 0; i < found.Count; i++)
                    {
                        try
                        {
                            AutomationElement el = found[i];
                            Rect br = el.Cached.BoundingRectangle;
                            if (br.IsEmpty || br.Width <= 4 || br.Height <= 4) continue;

                            string autoId = el.Cached.AutomationId ?? string.Empty;
                            string appId = autoId;
                            if (appId.StartsWith("Appid:", StringComparison.OrdinalIgnoreCase))
                                appId = appId.Substring(6).Trim();

                            string rawName = el.Cached.Name ?? string.Empty;
                            int reportedCount;
                            string cleanName = ParseTaskbarButtonName(rawName, out reportedCount);

                            AppGroup matched = WindowTracker.FindMatchingAppGroup(liveGroups, appId, cleanName);

                            result.Add(new TaskbarButtonInfo
                            {
                                Left = (int)Math.Floor(br.Left),
                                Top = (int)Math.Floor(br.Top),
                                Right = (int)Math.Ceiling(br.Right),
                                Bottom = (int)Math.Ceiling(br.Bottom),
                                AppId = appId,
                                RawName = rawName,
                                CleanName = cleanName,
                                ReportedCount = reportedCount,
                                MatchedAppKey = matched != null ? matched.AppKey : null,
                                LiveWindowCount = matched != null ? matched.Windows.Count : 0
                            });
                        }
                        catch { }
                    }
                }
                catch { }
            }

            _buttons = result.ToArray();
        }

        internal static string ParseTaskbarButtonName(string rawName, out int runningCount)
        {
            runningCount = 0;
            if (string.IsNullOrWhiteSpace(rawName)) return string.Empty;

            string s = rawName.Trim();
            s = PinnedSuffixRegex.Replace(s, string.Empty).Trim();

            Match m = RunningCountRegex.Match(s);
            if (m.Success)
            {
                int n;
                if (int.TryParse(m.Groups[1].Value, out n))
                    runningCount = n;
                s = s.Substring(0, m.Index).Trim();
            }

            return s;
        }

        private void MouseHookThreadMain()
        {
            _hookThreadId = NativeMethods.GetCurrentThreadId();
            _mouseProc = new NativeMethods.LowLevelMouseProc(MouseHookCallback);
            IntPtr hMod = NativeMethods.GetModuleHandle(null);
            _mouseHookId = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _mouseProc, hMod, 0);
            _hookReady.Set();

            NativeMethods.MSG msg;
            while (NativeMethods.GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
            {
            }

            if (_mouseHookId != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_mouseHookId);
                _mouseHookId = IntPtr.Zero;
            }
        }

        private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode < 0 || _disposed || !_config.TaskbarOneClick)
                return NativeMethods.CallNextHookEx(_mouseHookId, nCode, wParam, lParam);

            int msg = wParam.ToInt32();
            if (msg != NativeMethods.WM_MOUSEMOVE &&
                msg != NativeMethods.WM_LBUTTONDOWN &&
                msg != NativeMethods.WM_LBUTTONUP)
            {
                return NativeMethods.CallNextHookEx(_mouseHookId, nCode, wParam, lParam);
            }

            NativeMethods.MSLLHOOKSTRUCT ms = (NativeMethods.MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(NativeMethods.MSLLHOOKSTRUCT));
            if ((ms.flags & NativeMethods.LLMHF_INJECTED) != 0)
                return NativeMethods.CallNextHookEx(_mouseHookId, nCode, wParam, lParam);

            if (msg == NativeMethods.WM_LBUTTONUP)
            {
                if (_swallowNextLButtonUp)
                {
                    _swallowNextLButtonUp = false;
                    if (unchecked(Environment.TickCount - _swallowUpExpireTick) < 0)
                        return new IntPtr(1);
                }
                return NativeMethods.CallNextHookEx(_mouseHookId, nCode, wParam, lParam);
            }

            int x = ms.pt.X;
            int y = ms.pt.Y;
            if (!IsPointInAnyTaskbar(x, y))
                return NativeMethods.CallNextHookEx(_mouseHookId, nCode, wParam, lParam);

            if (msg == NativeMethods.WM_MOUSEMOVE)
            {
                // Keep taskbar button rects fresh as soon as the pointer moves over the taskbar
                RequestRefresh(120);
                return NativeMethods.CallNextHookEx(_mouseHookId, nCode, wParam, lParam);
            }

            // WM_LBUTTONDOWN inside a taskbar strip
            // Preserve Shift+Click (new instance), Ctrl+Click, Alt+Click
            if ((NativeMethods.GetAsyncKeyState(NativeMethods.VK_SHIFT) & 0x8000) != 0 ||
                (NativeMethods.GetAsyncKeyState(0x11) & 0x8000) != 0 ||
                (NativeMethods.GetAsyncKeyState(NativeMethods.VK_MENU) & 0x8000) != 0)
            {
                return NativeMethods.CallNextHookEx(_mouseHookId, nCode, wParam, lParam);
            }

            TaskbarButtonInfo btn = FindButtonAt(x, y);
            if (btn != null && !string.IsNullOrEmpty(btn.MatchedAppKey) &&
                (btn.LiveWindowCount >= 2 || btn.ReportedCount >= 2))
            {
                _swallowNextLButtonUp = true;
                _swallowUpExpireTick = unchecked(Environment.TickCount + 2000);
                Action<string, string, string> cb = _onMultiWindowClick;
                if (cb != null)
                {
                    cb(btn.MatchedAppKey, btn.AppId, btn.CleanName);
                }
                return new IntPtr(1);
            }

            return NativeMethods.CallNextHookEx(_mouseHookId, nCode, wParam, lParam);
        }

        private bool IsPointInAnyTaskbar(int x, int y)
        {
            NativeMethods.RECT[] rects = _taskbarRects;
            for (int i = 0; i < rects.Length; i++)
            {
                NativeMethods.RECT r = rects[i];
                if (x >= r.Left && x <= r.Right && y >= r.Top && y <= r.Bottom)
                    return true;
            }
            return false;
        }

        private TaskbarButtonInfo FindButtonAt(int x, int y)
        {
            TaskbarButtonInfo[] btns = _buttons;
            for (int i = 0; i < btns.Length; i++)
            {
                TaskbarButtonInfo b = btns[i];
                if (x >= b.Left && x <= b.Right && y >= b.Top && y <= b.Bottom)
                    return b;
            }
            return null;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _tracker.OnWindowsChanged -= OnTrackerWindowsChanged;
            try { _refreshSignal.Set(); } catch { }
            if (_hookThreadId != 0)
            {
                NativeMethods.PostThreadMessage(_hookThreadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            }
            try { _hookThread.Join(500); } catch { }
            try { _refreshThread.Join(500); } catch { }
            _refreshSignal.Dispose();
            _hookReady.Dispose();
        }
    }
}
