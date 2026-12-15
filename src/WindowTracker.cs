using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GlassSwitcher
{
    public class WindowItem
    {
        public IntPtr Hwnd { get; set; }
        public string Title { get; set; }
        public bool IsMinimized { get; set; }
        public int MruRank { get; set; }
    }

    public class AppGroup
    {
        public string AppKey { get; set; }
        public string DisplayName { get; set; }
        public string WindowAppId { get; set; }
        public string Aumid { get; set; }
        public string ExePath { get; set; }
        public string ExeName { get; set; }
        public BitmapSource Icon { get; set; }
        public List<WindowItem> Windows { get; set; }
        public int BestMruRank { get; set; }

        public AppGroup()
        {
            Windows = new List<WindowItem>();
        }
    }

    internal class CachedAppMeta
    {
        public string DisplayName { get; set; }
        public BitmapSource Icon { get; set; }
    }

    internal class CachedHwndIdentity
    {
        public uint Pid;
        public string AppKey;
        public string WindowAppId;
        public string Aumid;
        public string ExePath;
    }

    internal class WindowTracker : IDisposable
    {
        private static readonly HashSet<string> SkipClassNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Shell_TrayWnd",
            "Shell_SecondaryTrayWnd",
            "DV2ControlHost",
            "MsgrIMEWindowClass",
            "SysShadow",
            "Button",
            "Windows.UI.Core.CoreWindow",
            "Dwm",
            "Progman",
            "WorkerW",
            "NotifyIconOverflowWindow",
            "TopLevelWindowForOverflowXamlIsland",
            "Xaml_WindowedPopupClass",
            "CEF-OSC-WIDGET"
        };

        private readonly object _mruLock = new object();
        private readonly List<IntPtr> _mruList = new List<IntPtr>(128);
        private readonly object _cacheLock = new object();
        private readonly Dictionary<string, CachedAppMeta> _metaCache = new Dictionary<string, CachedAppMeta>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<IntPtr, CachedHwndIdentity> _hwndCache = new Dictionary<IntPtr, CachedHwndIdentity>();

        private readonly uint _ownPid;
        private readonly NativeMethods.WinEventDelegate _fgDelegate;
        private readonly NativeMethods.WinEventDelegate _showDelegate;
        private IntPtr _fgHook;
        private IntPtr _showHook;
        private IntPtr _uncloakHook;
        private BitmapSource _defaultAppIcon;

        public event Action OnWindowsChanged;

        public WindowTracker()
        {
            _ownPid = (uint)Process.GetCurrentProcess().Id;

            _fgDelegate = new NativeMethods.WinEventDelegate(OnForegroundEvent);
            _showDelegate = new NativeMethods.WinEventDelegate(OnShowEvent);

            _fgHook = NativeMethods.SetWinEventHook(
                NativeMethods.EVENT_SYSTEM_FOREGROUND,
                NativeMethods.EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero,
                _fgDelegate,
                0,
                0,
                NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);

            _showHook = NativeMethods.SetWinEventHook(
                NativeMethods.EVENT_OBJECT_SHOW,
                NativeMethods.EVENT_OBJECT_SHOW,
                IntPtr.Zero,
                _showDelegate,
                0,
                0,
                NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);

            _uncloakHook = NativeMethods.SetWinEventHook(
                NativeMethods.EVENT_OBJECT_UNCLOAKED,
                NativeMethods.EVENT_OBJECT_UNCLOAKED,
                IntPtr.Zero,
                _showDelegate,
                0,
                0,
                NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);

            IntPtr fg = NativeMethods.GetForegroundWindow();
            if (fg != IntPtr.Zero) RecordMru(fg);

            WarmCache();
        }

        private void OnForegroundEvent(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
        {
            if (idObject != NativeMethods.OBJID_WINDOW || idChild != NativeMethods.CHILDID_SELF || hwnd == IntPtr.Zero)
                return;
            if (IsEligibleWindow(hwnd))
            {
                RecordMru(hwnd);
                WarmSingleWindow(hwnd);
                Action cb = OnWindowsChanged;
                if (cb != null) cb();
            }
        }

        private void OnShowEvent(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
        {
            if (idObject != NativeMethods.OBJID_WINDOW || idChild != NativeMethods.CHILDID_SELF || hwnd == IntPtr.Zero)
                return;
            if (IsEligibleWindow(hwnd))
            {
                WarmSingleWindow(hwnd);
                Action cb = OnWindowsChanged;
                if (cb != null) cb();
            }
        }

        private void RecordMru(IntPtr hwnd)
        {
            lock (_mruLock)
            {
                _mruList.Remove(hwnd);
                _mruList.Insert(0, hwnd);
                if (_mruList.Count > 128)
                    _mruList.RemoveRange(128, _mruList.Count - 128);
            }
        }

        private int GetMruRank(IntPtr hwnd)
        {
            lock (_mruLock)
            {
                return _mruList.IndexOf(hwnd);
            }
        }

        public void WarmCache()
        {
            NativeMethods.EnumWindows(delegate(IntPtr hwnd, IntPtr lParam)
            {
                if (IsEligibleWindow(hwnd))
                {
                    WarmSingleWindow(hwnd);
                }
                return true;
            }, IntPtr.Zero);
        }

        private void WarmSingleWindow(IntPtr hwnd)
        {
            try
            {
                uint realPid;
                string appKey;
                string winAppId;
                string aumid;
                string exePath;
                ResolveAppIdentity(hwnd, out realPid, out appKey, out winAppId, out aumid, out exePath);
                if (string.IsNullOrEmpty(appKey)) return;

                lock (_cacheLock)
                {
                    if (_metaCache.ContainsKey(appKey)) return;
                }

                CachedAppMeta meta = ResolveAppMeta(hwnd, aumid, exePath);
                lock (_cacheLock)
                {
                    _metaCache[appKey] = meta;
                }
            }
            catch { }
        }

        public bool IsEligibleWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || hwnd == NativeMethods.GetShellWindow())
                return false;

            uint pid;
            NativeMethods.GetWindowThreadProcessId(hwnd, out pid);
            if (pid == 0 || pid == _ownPid)
                return false;

            if (!NativeMethods.IsWindowVisible(hwnd))
                return false;

            NativeMethods.WINDOWINFO wi = new NativeMethods.WINDOWINFO();
            wi.cbSize = (uint)Marshal.SizeOf(typeof(NativeMethods.WINDOWINFO));
            if (!NativeMethods.GetWindowInfo(hwnd, ref wi))
                return false;

            if ((wi.dwStyle & NativeMethods.WS_VISIBLE) == 0)
                return false;

            if ((wi.dwExStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0)
                return false;

            if ((wi.dwExStyle & NativeMethods.WS_EX_TOPMOST) != 0 && (wi.dwExStyle & NativeMethods.WS_EX_APPWINDOW) == 0)
                return false;

            if ((wi.dwExStyle & NativeMethods.WS_EX_NOACTIVATE) != 0 && (wi.dwExStyle & NativeMethods.WS_EX_APPWINDOW) == 0)
                return false;

            IntPtr owner = NativeMethods.GetWindow(hwnd, NativeMethods.GW_OWNER);
            if (owner != IntPtr.Zero && owner != hwnd && (wi.dwExStyle & NativeMethods.WS_EX_APPWINDOW) == 0)
                return false;

            StringBuilder cls = new StringBuilder(256);
            NativeMethods.GetClassName(hwnd, cls, cls.Capacity);
            string className = cls.ToString();
            if (SkipClassNames.Contains(className))
                return false;

            // Check DWM cloaking (already covers windows on other Virtual Desktops + suspended UWP apps without slow COM IPC!)
            int cloaked = 0;
            if (NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED, out cloaked, sizeof(int)) == 0 && cloaked != 0)
                return false;

            // Skip completely empty/zero-area invisible helper windows unless minimized
            if (!NativeMethods.IsIconic(hwnd))
            {
                int w = wi.rcWindow.Right - wi.rcWindow.Left;
                int h = wi.rcWindow.Bottom - wi.rcWindow.Top;
                if (w <= 1 || h <= 1)
                    return false;
            }

            return true;
        }

        public List<AppGroup> GetAppGroups()
        {
            List<IntPtr> zOrderWindows = new List<IntPtr>();
            NativeMethods.EnumWindows(delegate(IntPtr hwnd, IntPtr lParam)
            {
                if (IsEligibleWindow(hwnd))
                {
                    zOrderWindows.Add(hwnd);
                }
                return true;
            }, IntPtr.Zero);

            Dictionary<string, AppGroup> groupMap = new Dictionary<string, AppGroup>(StringComparer.OrdinalIgnoreCase);
            List<AppGroup> groups = new List<AppGroup>();

            for (int z = 0; z < zOrderWindows.Count; z++)
            {
                IntPtr hwnd = zOrderWindows[z];
                uint realPid;
                string appKey;
                string winAppId;
                string aumid;
                string exePath;
                ResolveAppIdentity(hwnd, out realPid, out appKey, out winAppId, out aumid, out exePath);
                if (string.IsNullOrEmpty(appKey)) continue;

                int mruRank = GetMruRank(hwnd);
                // Windows not yet in MRU fall back to Z-order after MRU entries
                int effectiveRank = mruRank >= 0 ? mruRank : (1000 + z);

                AppGroup group;
                if (!groupMap.TryGetValue(appKey, out group))
                {
                    CachedAppMeta meta = GetOrResolveMeta(hwnd, appKey, aumid, exePath);
                    group = new AppGroup
                    {
                        AppKey = appKey,
                        DisplayName = meta.DisplayName,
                        WindowAppId = winAppId,
                        Aumid = aumid,
                        ExePath = exePath,
                        ExeName = !string.IsNullOrEmpty(exePath) ? Path.GetFileNameWithoutExtension(exePath) : null,
                        Icon = meta.Icon,
                        BestMruRank = effectiveRank
                    };
                    groupMap[appKey] = group;
                    groups.Add(group);
                }
                else
                {
                    if (effectiveRank < group.BestMruRank)
                        group.BestMruRank = effectiveRank;
                    if (string.IsNullOrEmpty(group.WindowAppId) && !string.IsNullOrEmpty(winAppId))
                        group.WindowAppId = winAppId;
                }

                string title = GetWindowTitle(hwnd);
                if (string.IsNullOrWhiteSpace(title))
                    title = group.DisplayName;

                group.Windows.Add(new WindowItem
                {
                    Hwnd = hwnd,
                    Title = title,
                    IsMinimized = NativeMethods.IsIconic(hwnd),
                    MruRank = effectiveRank
                });
            }

            // Sort windows inside each group by MRU, and sort groups by most-recently-used window
            foreach (AppGroup g in groups)
            {
                g.Windows.Sort(delegate(WindowItem a, WindowItem b) { return a.MruRank.CompareTo(b.MruRank); });
            }
            groups.Sort(delegate(AppGroup a, AppGroup b) { return a.BestMruRank.CompareTo(b.BestMruRank); });

            return groups;
        }

        public AppGroup GetActiveAppGroup()
        {
            List<AppGroup> groups = GetAppGroups();
            if (groups.Count == 0) return null;

            IntPtr fg = NativeMethods.GetForegroundWindow();
            if (fg != IntPtr.Zero)
            {
                foreach (AppGroup g in groups)
                {
                    foreach (WindowItem w in g.Windows)
                    {
                        if (w.Hwnd == fg) return g;
                    }
                }
            }
            return groups[0];
        }

        public void ActivateAppGroup(AppGroup group, bool restoreMinimized)
        {
            if (group == null || group.Windows.Count == 0) return;

            List<IntPtr> validWins = new List<IntPtr>();
            foreach (WindowItem wi in group.Windows)
            {
                if (NativeMethods.IsWindow(wi.Hwnd))
                    validWins.Add(wi.Hwnd);
            }
            if (validWins.Count == 0) return;

            // Phase 1: Restore minimized windows synchronously (when responsive) BEFORE stacking Z-order
            if (restoreMinimized)
            {
                for (int i = validWins.Count - 1; i >= 0; i--)
                {
                    RestoreIfMinimized(validWins[i]);
                }
            }
            else
            {
                // Always restore the primary (most recent) window if it is minimized
                RestoreIfMinimized(validWins[0]);
            }

            uint curThread = NativeMethods.GetCurrentThreadId();
            IntPtr fgWin = NativeMethods.GetForegroundWindow();
            uint fgPid;
            uint fgThread = fgWin != IntPtr.Zero ? NativeMethods.GetWindowThreadProcessId(fgWin, out fgPid) : 0;

            bool attachedFg = false;
            if (fgThread != 0 && fgThread != curThread && IsWindowResponsive(fgWin))
            {
                attachedFg = NativeMethods.AttachThreadInput(curThread, fgThread, true);
            }

            List<uint> attachedTargets = new List<uint>();
            try
            {
                NativeMethods.AllowSetForegroundWindow(-1);

                // Attach to all responsive target window threads (handles multi-thread apps like Windows Terminal & multi-process apps like cmd.exe)
                for (int i = 0; i < validWins.Count; i++)
                {
                    IntPtr w = validWins[i];
                    uint wPid;
                    uint wThread = NativeMethods.GetWindowThreadProcessId(w, out wPid);
                    if (wThread != 0 && wThread != curThread && wThread != fgThread && !attachedTargets.Contains(wThread) && IsWindowResponsive(w))
                    {
                        if (NativeMethods.AttachThreadInput(curThread, wThread, true))
                            attachedTargets.Add(wThread);
                    }
                }

                // Phase 2: Bring primary (most-recently-used) window to Z=0 and give it foreground focus FIRST
                IntPtr primary = validWins[0];
                NativeMethods.SetWindowPos(primary, NativeMethods.HWND_TOP, 0, 0, 0, 0,
                    NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOMOVE);
                NativeMethods.BringWindowToTop(primary);
                NativeMethods.SetForegroundWindow(primary);

                // Phase 3: Chain every remaining window of this app directly behind primary (Z=1, Z=2, ...)
                // Because primary is already at Z=0, inserting immediately below primary places ALL windows of this app
                // strictly above every other application without violating Windows' foreground lock or stealing focus!
                IntPtr prev = primary;
                for (int i = 1; i < validWins.Count; i++)
                {
                    IntPtr w = validWins[i];
                    if (!NativeMethods.IsWindow(w)) continue;
                    if (!restoreMinimized && NativeMethods.IsIconic(w)) continue;

                    NativeMethods.SetWindowPos(w, prev, 0, 0, 0, 0,
                        NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOACTIVATE);
                    prev = w;
                }

                // Re-assert primary focus in case restoring or chaining shifted focus
                if (NativeMethods.GetForegroundWindow() != primary)
                {
                    NativeMethods.SetForegroundWindow(primary);
                }
                RecordMru(primary);
            }
            finally
            {
                foreach (uint t in attachedTargets)
                {
                    NativeMethods.AttachThreadInput(curThread, t, false);
                }
                if (attachedFg)
                {
                    NativeMethods.AttachThreadInput(curThread, fgThread, false);
                }
            }
        }

        public void ActivateSingleWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd)) return;

            RestoreIfMinimized(hwnd);

            uint curThread = NativeMethods.GetCurrentThreadId();
            IntPtr fgWin = NativeMethods.GetForegroundWindow();
            uint fgPid;
            uint fgThread = fgWin != IntPtr.Zero ? NativeMethods.GetWindowThreadProcessId(fgWin, out fgPid) : 0;
            uint targetPid;
            uint targetThread = NativeMethods.GetWindowThreadProcessId(hwnd, out targetPid);

            bool attachedFg = fgThread != 0 && fgThread != curThread && NativeMethods.AttachThreadInput(curThread, fgThread, true);
            bool attachedTarget = targetThread != 0 && targetThread != curThread && targetThread != fgThread && NativeMethods.AttachThreadInput(curThread, targetThread, true);

            try
            {
                NativeMethods.AllowSetForegroundWindow(-1);
                NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOP, 0, 0, 0, 0, NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOMOVE);
                NativeMethods.BringWindowToTop(hwnd);
                NativeMethods.SetForegroundWindow(hwnd);
                RecordMru(hwnd);
            }
            finally
            {
                if (attachedTarget) NativeMethods.AttachThreadInput(curThread, targetThread, false);
                if (attachedFg) NativeMethods.AttachThreadInput(curThread, fgThread, false);
            }
        }

        public void CloseAppGroup(AppGroup group)
        {
            if (group == null) return;
            foreach (WindowItem wi in group.Windows)
            {
                if (NativeMethods.IsWindow(wi.Hwnd))
                {
                    NativeMethods.PostMessage(wi.Hwnd, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                }
            }
        }

        public void CloseWindow(IntPtr hwnd)
        {
            if (hwnd != IntPtr.Zero && NativeMethods.IsWindow(hwnd))
            {
                NativeMethods.PostMessage(hwnd, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            }
        }

        private static bool IsWindowResponsive(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            IntPtr res;
            return NativeMethods.SendMessageTimeout(hwnd, NativeMethods.WM_NULL, IntPtr.Zero, IntPtr.Zero, NativeMethods.SMTO_ABORTIFHUNG, 40, out res) != IntPtr.Zero;
        }

        private static void RestoreIfMinimized(IntPtr hwnd)
        {
            NativeMethods.WINDOWPLACEMENT wp = new NativeMethods.WINDOWPLACEMENT();
            wp.length = Marshal.SizeOf(typeof(NativeMethods.WINDOWPLACEMENT));
            if (NativeMethods.GetWindowPlacement(hwnd, ref wp) && wp.showCmd == NativeMethods.SW_SHOWMINIMIZED)
            {
                if (IsWindowResponsive(hwnd))
                    NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);
                else
                    NativeMethods.ShowWindowAsync(hwnd, NativeMethods.SW_RESTORE);
            }
        }

        public static AppGroup FindMatchingAppGroup(List<AppGroup> groups, string taskbarAppId, string cleanTaskbarName)
        {
            if (groups == null || groups.Count == 0) return null;

            string appId = taskbarAppId != null ? taskbarAppId.Trim() : string.Empty;
            string cleanName = cleanTaskbarName != null ? cleanTaskbarName.Trim() : string.Empty;

            // Tier 1: Exact AppUserModelID / AUMID / ExePath / Explorer ID match
            if (!string.IsNullOrEmpty(appId))
            {
                bool isExplorerId = appId.Equals("Microsoft.Windows.Explorer", StringComparison.OrdinalIgnoreCase);
                foreach (AppGroup g in groups)
                {
                    if (!string.IsNullOrEmpty(g.WindowAppId) && g.WindowAppId.Equals(appId, StringComparison.OrdinalIgnoreCase))
                        return g;
                    if (!string.IsNullOrEmpty(g.Aumid) && g.Aumid.Equals(appId, StringComparison.OrdinalIgnoreCase))
                        return g;
                    if (!string.IsNullOrEmpty(g.ExePath) && g.ExePath.Equals(appId, StringComparison.OrdinalIgnoreCase))
                        return g;
                    if (isExplorerId && !string.IsNullOrEmpty(g.ExeName) && g.ExeName.Equals("explorer", StringComparison.OrdinalIgnoreCase))
                        return g;
                }
            }

            // Tier 2: Exact DisplayName or ExeName match
            if (!string.IsNullOrEmpty(cleanName))
            {
                foreach (AppGroup g in groups)
                {
                    if (!string.IsNullOrEmpty(g.DisplayName) && g.DisplayName.Equals(cleanName, StringComparison.OrdinalIgnoreCase))
                        return g;
                    if (!string.IsNullOrEmpty(g.ExeName) && g.ExeName.Equals(cleanName, StringComparison.OrdinalIgnoreCase))
                        return g;
                }
            }

            // Tier 3: Normalized token match (strips spaces, hyphens, underscores, dots)
            string normName = NormalizeToken(cleanName);
            string normIdTail = NormalizeToken(GetAppIdTail(appId));
            foreach (AppGroup g in groups)
            {
                string normDisp = NormalizeToken(g.DisplayName);
                string normExe = NormalizeToken(g.ExeName);
                if (normName.Length >= 2 && (normName == normDisp || normName == normExe))
                    return g;
                if (normIdTail.Length >= 3 && (normIdTail == normDisp || normIdTail == normExe))
                    return g;
            }

            // Tier 4: Edition prefix match (e.g. "Microsoft Edge" <-> "Microsoft Edge Beta")
            if (cleanName.Length >= 3)
            {
                foreach (AppGroup g in groups)
                {
                    if (!string.IsNullOrEmpty(g.DisplayName) &&
                        (g.DisplayName.StartsWith(cleanName, StringComparison.OrdinalIgnoreCase) ||
                         cleanName.StartsWith(g.DisplayName, StringComparison.OrdinalIgnoreCase)))
                        return g;
                }
            }

            // Tier 5: Window title fallback
            if (cleanName.Length >= 3)
            {
                foreach (AppGroup g in groups)
                {
                    foreach (WindowItem wi in g.Windows)
                    {
                        if (!string.IsNullOrEmpty(wi.Title) &&
                            wi.Title.IndexOf(cleanName, StringComparison.OrdinalIgnoreCase) >= 0)
                            return g;
                    }
                }
            }

            return null;
        }

        private static string GetAppIdTail(string appId)
        {
            if (string.IsNullOrEmpty(appId)) return string.Empty;
            int slash = Math.Max(appId.LastIndexOf('\\'), appId.LastIndexOf('/'));
            string s = slash >= 0 ? appId.Substring(slash + 1) : appId;
            if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - 4);
            int dot = s.LastIndexOf('.');
            if (dot >= 0 && dot < s.Length - 1) s = s.Substring(dot + 1);
            return s;
        }

        private static string NormalizeToken(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            StringBuilder sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (char.IsLetterOrDigit(c))
                    sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        private void ResolveAppIdentity(IntPtr hwnd, out uint realPid, out string appKey, out string winAppId, out string aumid, out string exePath)
        {
            uint hostPid;
            NativeMethods.GetWindowThreadProcessId(hwnd, out hostPid);

            // Fast path: reuse cached HWND identity (avoids OpenProcess / QueryFullProcessImageName / AUMID calls every Alt+Tab)
            lock (_cacheLock)
            {
                CachedHwndIdentity cached;
                if (_hwndCache.TryGetValue(hwnd, out cached) && cached.Pid == hostPid)
                {
                    realPid = cached.Pid;
                    appKey = cached.AppKey;
                    winAppId = cached.WindowAppId;
                    aumid = cached.Aumid;
                    exePath = cached.ExePath;
                    return;
                }
            }

            realPid = hostPid;
            appKey = null;
            winAppId = GetWindowAppUserModelId(hwnd);
            aumid = null;
            exePath = null;

            string hostExe = GetProcessExePath(hostPid);
            if (!string.IsNullOrEmpty(hostExe) &&
                Path.GetFileName(hostExe).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
            {
                // UWP container window: find the real hosted CoreWindow PID
                uint childPid = 0;
                NativeMethods.EnumChildWindows(hwnd, delegate(IntPtr child, IntPtr lParam)
                {
                    uint cp;
                    NativeMethods.GetWindowThreadProcessId(child, out cp);
                    if (cp != 0 && cp != hostPid)
                    {
                        childPid = cp;
                        return false;
                    }
                    return true;
                }, IntPtr.Zero);

                if (childPid != 0)
                {
                    realPid = childPid;
                }
            }

            exePath = GetProcessExePath(realPid);
            aumid = GetProcessAumid(realPid);

            if (!string.IsNullOrEmpty(aumid))
            {
                appKey = "aumid:" + aumid;
            }
            else if (!string.IsNullOrEmpty(exePath))
            {
                appKey = "exe:" + exePath.ToLowerInvariant();
            }
            else
            {
                appKey = "pid:" + realPid.ToString();
            }

            lock (_cacheLock)
            {
                if (_hwndCache.Count > 512) _hwndCache.Clear();
                _hwndCache[hwnd] = new CachedHwndIdentity
                {
                    Pid = hostPid,
                    AppKey = appKey,
                    WindowAppId = winAppId,
                    Aumid = aumid,
                    ExePath = exePath
                };
            }
        }

        private static string GetWindowAppUserModelId(IntPtr hwnd)
        {
            try
            {
                Guid iid = NativeMethods.IID_IPropertyStore;
                NativeMethods.IPropertyStore store;
                if (NativeMethods.SHGetPropertyStoreForWindow(hwnd, ref iid, out store) != 0 || store == null)
                    return null;
                try
                {
                    NativeMethods.PROPERTYKEY pk = new NativeMethods.PROPERTYKEY
                    {
                        fmtid = NativeMethods.FMTID_AppUserModel,
                        pid = 5 // PKEY_AppUserModel_ID
                    };
                    NativeMethods.PROPVARIANT pv;
                    if (store.GetValue(ref pk, out pv) == 0)
                    {
                        try
                        {
                            if (pv.vt == 31 && pv.p1 != IntPtr.Zero) // VT_LPWSTR
                                return Marshal.PtrToStringUni(pv.p1);
                        }
                        finally
                        {
                            NativeMethods.PropVariantClear(ref pv);
                        }
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(store);
                }
            }
            catch { }
            return null;
        }

        private CachedAppMeta GetOrResolveMeta(IntPtr hwnd, string appKey, string aumid, string exePath)
        {
            lock (_cacheLock)
            {
                CachedAppMeta existing;
                if (_metaCache.TryGetValue(appKey, out existing))
                    return existing;
            }

            CachedAppMeta resolved = ResolveAppMeta(hwnd, aumid, exePath);
            lock (_cacheLock)
            {
                _metaCache[appKey] = resolved;
            }
            return resolved;
        }

        private CachedAppMeta ResolveAppMeta(IntPtr hwnd, string aumid, string exePath)
        {
            string name = null;
            BitmapSource icon = null;

            // 1. Packaged / UWP app via shell:AppsFolder\<AUMID>
            if (!string.IsNullOrEmpty(aumid))
            {
                string parsingName = "shell:AppsFolder\\" + aumid;
                TryGetShellItemMeta(parsingName, out name, out icon);
            }

            // 2. Classic Win32 app via exe path
            if (!string.IsNullOrEmpty(exePath))
            {
                bool isExplorer = Path.GetFileName(exePath).Equals("explorer.exe", StringComparison.OrdinalIgnoreCase);

                if (icon == null)
                {
                    if (isExplorer)
                    {
                        // Explorer's Shell icon gives the crisp modern Windows 11 folder icon
                        string dummyName;
                        TryGetShellItemMeta(exePath, out dummyName, out icon);
                    }
                    else
                    {
                        // Extract native transparent icon directly from exe first (avoids Shell gray thumbnail boxes on small icons)
                        icon = ExtractHighResExeIcon(exePath);
                        if (icon == null)
                        {
                            icon = ExtractWindowIcon(hwnd);
                        }
                        if (icon == null)
                        {
                            string dummyName;
                            TryGetShellItemMeta(exePath, out dummyName, out icon);
                        }
                    }
                }
                if (string.IsNullOrWhiteSpace(name))
                {
                    name = GetFriendlyExeName(exePath);
                }
            }

            // 3. Fallback to window HICON
            if (icon == null)
            {
                icon = ExtractWindowIcon(hwnd);
            }
            if (icon == null)
            {
                icon = GetDefaultAppIcon();
            }
            if (string.IsNullOrWhiteSpace(name))
            {
                name = GetWindowTitle(hwnd);
                if (string.IsNullOrWhiteSpace(name)) name = "Application";
            }

            return new CachedAppMeta
            {
                DisplayName = name.Trim(),
                Icon = icon
            };
        }

        private static bool TryGetShellItemMeta(string parsingName, out string displayName, out BitmapSource icon)
        {
            displayName = null;
            icon = null;
            IntPtr pItem = IntPtr.Zero;
            try
            {
                Guid iidItem = NativeMethods.IID_IShellItem;
                int hr = NativeMethods.SHCreateItemFromParsingName(parsingName, IntPtr.Zero, iidItem, out pItem);
                if (hr != 0 || pItem == IntPtr.Zero) return false;

                NativeMethods.IShellItem shellItem = (NativeMethods.IShellItem)Marshal.GetObjectForIUnknown(pItem);
                try
                {
                    try
                    {
                        string dn;
                        shellItem.GetDisplayName(NativeMethods.SIGDN.SIGDN_NORMALDISPLAY, out dn);
                        if (!string.IsNullOrWhiteSpace(dn))
                        {
                            // Strip trailing .exe if Shell returns filename
                            if (dn.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                                dn = dn.Substring(0, dn.Length - 4);
                            displayName = dn;
                        }
                    }
                    catch { }

                    NativeMethods.IShellItemImageFactory factory = shellItem as NativeMethods.IShellItemImageFactory;
                    if (factory != null)
                    {
                        IntPtr hbm = IntPtr.Zero;
                        NativeMethods.SIZE sz = new NativeMethods.SIZE(256, 256);
                        // Request ICONONLY first to get clean unplated transparent icons on Windows 11
                        int ihr = factory.GetImage(sz, NativeMethods.SIIGBF.SIIGBF_ICONONLY | NativeMethods.SIIGBF.SIIGBF_BIGGERSIZEOK, out hbm);
                        if (ihr != 0 || hbm == IntPtr.Zero)
                        {
                            ihr = factory.GetImage(sz, NativeMethods.SIIGBF.SIIGBF_BIGGERSIZEOK | NativeMethods.SIIGBF.SIIGBF_SCALEUP, out hbm);
                        }
                        if (ihr != 0 || hbm == IntPtr.Zero)
                        {
                            ihr = factory.GetImage(sz, NativeMethods.SIIGBF.SIIGBF_RESIZETOFIT, out hbm);
                        }
                        if (ihr == 0 && hbm != IntPtr.Zero)
                        {
                            try
                            {
                                icon = HBitmapToBitmapSource(hbm);
                            }
                            finally
                            {
                                NativeMethods.DeleteObject(hbm);
                            }
                        }
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(shellItem);
                }
                return icon != null;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (pItem != IntPtr.Zero) Marshal.Release(pItem);
            }
        }

        private static BitmapSource HBitmapToBitmapSource(IntPtr hbm)
        {
            try
            {
                BITMAP bm;
                if (GetObjectBitmap(hbm, Marshal.SizeOf(typeof(BITMAP)), out bm) == 0)
                    return null;

                int w = bm.bmWidth;
                int h = Math.Abs(bm.bmHeight);
                if (w <= 0 || h <= 0 || w > 1024 || h > 1024)
                    return null;

                int stride = w * 4;
                byte[] pixels = new byte[stride * h];

                BITMAPINFO bmi = new BITMAPINFO();
                bmi.bmiHeader.biSize = (uint)Marshal.SizeOf(typeof(BITMAPINFOHEADER));
                bmi.bmiHeader.biWidth = w;
                bmi.bmiHeader.biHeight = -h; // top-down
                bmi.bmiHeader.biPlanes = 1;
                bmi.bmiHeader.biBitCount = 32;
                bmi.bmiHeader.biCompression = 0; // BI_RGB

                IntPtr hdc = NativeMethods.GetDC(IntPtr.Zero);
                try
                {
                    int lines = GetDIBits(hdc, hbm, 0, (uint)h, pixels, ref bmi, 0);
                    if (lines == 0) return null;
                }
                finally
                {
                    NativeMethods.ReleaseDC(IntPtr.Zero, hdc);
                }

                // Check if alpha channel has any non-zero values; if all 0 (RGB-only bitmap), force opaque
                bool hasAlpha = false;
                for (int i = 3; i < pixels.Length; i += 4)
                {
                    if (pixels[i] != 0) { hasAlpha = true; break; }
                }
                if (!hasAlpha)
                {
                    for (int i = 3; i < pixels.Length; i += 4)
                        pixels[i] = 255;
                }

                // Detect if premultiplied or straight alpha; IShellItemImageFactory produces premultiplied BGRA
                BitmapSource src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
                src.Freeze();
                return src;
            }
            catch
            {
                return null;
            }
        }

        private static BitmapSource ExtractHighResExeIcon(string exePath)
        {
            int[] sizes = new int[] { 256, 128, 64, 48 };
            foreach (int sz in sizes)
            {
                try
                {
                    IntPtr[] icons = new IntPtr[1];
                    uint[] ids = new uint[1];
                    uint count = NativeMethods.PrivateExtractIcons(exePath, 0, sz, sz, icons, ids, 1, 0);
                    if (count > 0 && icons[0] != IntPtr.Zero)
                    {
                        try
                        {
                            BitmapSource bs = Imaging.CreateBitmapSourceFromHIcon(icons[0], Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                            bs.Freeze();
                            return bs;
                        }
                        finally
                        {
                            NativeMethods.DestroyIcon(icons[0]);
                        }
                    }
                }
                catch { }
            }
            return null;
        }

        private static BitmapSource ExtractWindowIcon(IntPtr hwnd)
        {
            try
            {
                IntPtr hIcon = IntPtr.Zero;
                IntPtr res;
                if (NativeMethods.SendMessageTimeout(hwnd, NativeMethods.WM_GETICON, new IntPtr(NativeMethods.ICON_BIG), IntPtr.Zero, NativeMethods.SMTO_ABORTIFHUNG, 60, out res) != IntPtr.Zero)
                    hIcon = res;
                if (hIcon == IntPtr.Zero)
                    hIcon = NativeMethods.GetClassLongPtr(hwnd, NativeMethods.GCLP_HICON);
                if (hIcon == IntPtr.Zero && NativeMethods.SendMessageTimeout(hwnd, NativeMethods.WM_GETICON, new IntPtr(NativeMethods.ICON_SMALL2), IntPtr.Zero, NativeMethods.SMTO_ABORTIFHUNG, 60, out res) != IntPtr.Zero)
                    hIcon = res;
                if (hIcon == IntPtr.Zero)
                    hIcon = NativeMethods.GetClassLongPtr(hwnd, NativeMethods.GCLP_HICONSM);

                if (hIcon != IntPtr.Zero)
                {
                    BitmapSource bs = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    bs.Freeze();
                    return bs;
                }
            }
            catch { }
            return null;
        }

        private BitmapSource GetDefaultAppIcon()
        {
            if (_defaultAppIcon == null)
            {
                using (Icon ic = SystemIcons.Application)
                {
                    BitmapSource bs = Imaging.CreateBitmapSourceFromHIcon(ic.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    bs.Freeze();
                    _defaultAppIcon = bs;
                }
            }
            return _defaultAppIcon;
        }

        private static string GetFriendlyExeName(string exePath)
        {
            string fileName = Path.GetFileNameWithoutExtension(exePath);
            if (fileName.Equals("explorer", StringComparison.OrdinalIgnoreCase))
                return "文件资源管理器";

            try
            {
                FileVersionInfo fvi = FileVersionInfo.GetVersionInfo(exePath);
                if (!string.IsNullOrWhiteSpace(fvi.FileDescription))
                {
                    string desc = fvi.FileDescription.Trim();
                    if (desc.Length > 0 && !desc.Equals("TODO: <File description>", StringComparison.OrdinalIgnoreCase))
                        return desc;
                }
                if (!string.IsNullOrWhiteSpace(fvi.ProductName))
                {
                    return fvi.ProductName.Trim();
                }
            }
            catch { }

            return fileName;
        }

        private static string GetProcessExePath(uint pid)
        {
            if (pid == 0) return null;
            IntPtr hProc = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc == IntPtr.Zero) return null;
            try
            {
                StringBuilder sb = new StringBuilder(1024);
                uint len = (uint)sb.Capacity;
                if (NativeMethods.QueryFullProcessImageName(hProc, 0, sb, ref len))
                    return sb.ToString();
            }
            catch { }
            finally
            {
                NativeMethods.CloseHandle(hProc);
            }
            return null;
        }

        private static string GetProcessAumid(uint pid)
        {
            if (pid == 0) return null;
            IntPtr hProc = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc == IntPtr.Zero) return null;
            try
            {
                uint len = 512;
                StringBuilder sb = new StringBuilder((int)len);
                int rc = NativeMethods.GetApplicationUserModelId(hProc, ref len, sb);
                if (rc == 0)
                    return sb.ToString();
            }
            catch { }
            finally
            {
                NativeMethods.CloseHandle(hProc);
            }
            return null;
        }

        private static string GetWindowTitle(IntPtr hwnd)
        {
            int len = NativeMethods.GetWindowTextLength(hwnd);
            if (len <= 0) return string.Empty;
            StringBuilder sb = new StringBuilder(len + 1);
            NativeMethods.GetWindowText(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAP
        {
            public int bmType;
            public int bmWidth;
            public int bmHeight;
            public int bmWidthBytes;
            public ushort bmPlanes;
            public ushort bmBitsPixel;
            public IntPtr bmBits;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public uint biSize;
            public int biWidth;
            public int biHeight;
            public ushort biPlanes;
            public ushort biBitCount;
            public uint biCompression;
            public uint biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public uint biClrUsed;
            public uint biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFO
        {
            public BITMAPINFOHEADER bmiHeader;
            public uint bmiColors;
        }

        [DllImport("gdi32.dll", EntryPoint = "GetObject")]
        private static extern int GetObjectBitmap(IntPtr hgdiobj, int cbBuffer, out BITMAP lpvObject);

        [DllImport("gdi32.dll")]
        private static extern int GetDIBits(IntPtr hdc, IntPtr hbmp, uint uStartScan, uint cScanLines, [Out] byte[] lpvBits, ref BITMAPINFO lpbi, uint uUsage);

        public void Dispose()
        {
            if (_fgHook != IntPtr.Zero) { NativeMethods.UnhookWinEvent(_fgHook); _fgHook = IntPtr.Zero; }
            if (_showHook != IntPtr.Zero) { NativeMethods.UnhookWinEvent(_showHook); _showHook = IntPtr.Zero; }
            if (_uncloakHook != IntPtr.Zero) { NativeMethods.UnhookWinEvent(_uncloakHook); _uncloakHook = IntPtr.Zero; }
        }
    }
}
