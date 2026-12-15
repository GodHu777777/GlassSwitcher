using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Threading;
using Microsoft.Win32;

namespace GlassSwitcher
{
    internal class Program
    {
        private const string MutexName = "Local\\GlassSwitcher_SingleInstance_Mutex_v1";

        private static AppConfig _config;
        private static WindowTracker _tracker;
        private static SwitcherWindow _window;
        private static KeyboardHook _hook;
        private static TaskbarClickInterceptor _taskbarInterceptor;
        private static NotifyIcon _trayIcon;
        private static System.Windows.Application _wpfApp;

        [STAThread]
        public static void Main(string[] args)
        {
            // Enable Per-Monitor V2 DPI awareness for razor-sharp icons and pixel-aligned glass blur
            try
            {
                NativeMethods.SetProcessDpiAwarenessContext(NativeMethods.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
            }
            catch { }

            // Optional taskbar UIA matching self-test
            if (args != null && args.Length >= 2 && args[0].Equals("--test-taskbar", StringComparison.OrdinalIgnoreCase))
            {
                RunTaskbarDiagnostic(args[1]);
                return;
            }

            // Optional benchmark mode to measure real end-to-end open + step latency
            if (args != null && args.Length >= 2 && args[0].Equals("--bench", StringComparison.OrdinalIgnoreCase))
            {
                RunBenchmark(args[1]);
                return;
            }

            // Optional preview mode for automated visual screenshot verification:
            //   GlassSwitcher.exe --preview light <outPngPath>
            //   GlassSwitcher.exe --preview dark <outPngPath>
            if (args != null && args.Length >= 3 &&
                (args[0].Equals("--preview", StringComparison.OrdinalIgnoreCase) || args[0].Equals("--preview-win", StringComparison.OrdinalIgnoreCase)))
            {
                RunPreviewCapture(args[0].Equals("--preview-win", StringComparison.OrdinalIgnoreCase), args[1], args[2]);
                return;
            }

            bool createdNew;
            using (Mutex mutex = new Mutex(true, MutexName, out createdNew))
            {
                if (!createdNew) return;

                _config = AppConfig.Load();
                _wpfApp = new System.Windows.Application();
                _wpfApp.ShutdownMode = ShutdownMode.OnExplicitShutdown;

                _tracker = new WindowTracker();
                _window = new SwitcherWindow(_config, OnItemClicked);
                _window.EnsureHandleCreated();

                SetupTrayIcon();
                _hook = new KeyboardHook(OnSwitchActionFromHook);
                _taskbarInterceptor = new TaskbarClickInterceptor(_config, _tracker, OnTaskbarMultiWindowClickFromHook);

                _wpfApp.Exit += delegate
                {
                    Cleanup();
                };

                _wpfApp.Run();
            }
        }

        private static void RunTaskbarDiagnostic(string outLogPath)
        {
            _config = AppConfig.Load();
            _config.TaskbarOneClick = true;
            _tracker = new WindowTracker();
            using (TaskbarClickInterceptor ti = new TaskbarClickInterceptor(_config, _tracker, null))
            {
                Stopwatch sw = Stopwatch.StartNew();
                TaskbarButtonInfo[] btns = ti.RefreshSnapshotSync();
                sw.Stop();
                List<string> lines = new List<string>();
                lines.Add(string.Format("Taskbar buttons={0} | RefreshMs={1:F2}", btns.Length, sw.Elapsed.TotalMilliseconds));
                foreach (TaskbarButtonInfo b in btns)
                {
                    bool willIntercept = !string.IsNullOrEmpty(b.MatchedAppKey) && (b.LiveWindowCount >= 2 || b.ReportedCount >= 2);
                    lines.Add(string.Format("[{0}] ({1,4},{2,4},{3,2}x{4,2}) | Live={5} Rep={6} | AppId={7} | Clean={8} -> Match={9}",
                        willIntercept ? "1-CLICK" : "NATIVE ",
                        b.Left, b.Top, b.Right - b.Left, b.Bottom - b.Top,
                        b.LiveWindowCount, b.ReportedCount, b.AppId, b.CleanName,
                        b.MatchedAppKey ?? "(none)"));
                }
                File.WriteAllLines(outLogPath, lines.ToArray());
            }
            _tracker.Dispose();
        }

        private static void OnTaskbarMultiWindowClickFromHook(string matchedAppKey, string taskbarAppId, string cleanName)
        {
            if (_wpfApp == null) return;
            _wpfApp.Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(delegate
            {
                try
                {
                    List<AppGroup> groups = _tracker.GetAppGroups();
                    AppGroup target = null;
                    if (!string.IsNullOrEmpty(matchedAppKey))
                    {
                        foreach (AppGroup g in groups)
                        {
                            if (g.AppKey.Equals(matchedAppKey, StringComparison.OrdinalIgnoreCase))
                            {
                                target = g;
                                break;
                            }
                        }
                    }
                    if (target == null)
                    {
                        target = WindowTracker.FindMatchingAppGroup(groups, taskbarAppId, cleanName);
                    }
                    if (target != null)
                    {
                        _tracker.ActivateAppGroup(target, _config.RestoreMinimized);
                        if (_taskbarInterceptor != null) _taskbarInterceptor.RequestRefresh(150);
                    }
                }
                catch { }
            }));
        }

        private static void RunBenchmark(string outLogPath)
        {
            _config = AppConfig.Load();
            _wpfApp = new System.Windows.Application();
            _wpfApp.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _tracker = new WindowTracker();
            _window = new SwitcherWindow(_config, null);
            _window.EnsureHandleCreated();

            DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            timer.Tick += delegate
            {
                timer.Stop();
                List<string> lines = new List<string>();
                for (int run = 0; run < 4; run++)
                {
                    Stopwatch swTotal = Stopwatch.StartNew();
                    Stopwatch swEnum = Stopwatch.StartNew();
                    List<AppGroup> groups = _tracker.GetAppGroups();
                    swEnum.Stop();

                    Stopwatch swShow = Stopwatch.StartNew();
                    _window.ShowApps(groups, groups.Count > 1 ? 1 : 0, false);
                    swShow.Stop();
                    swTotal.Stop();

                    Stopwatch swStep = Stopwatch.StartNew();
                    for (int s = 0; s < 10; s++) _window.StepSelection(1);
                    swStep.Stop();

                    _window.HideInstant();
                    lines.Add(string.Format("Run {0}: apps={1} | GetAppGroups={2:F2}ms | ShowApps={3:F2}ms | TotalOpen={4:F2}ms | AvgStep={5:F3}ms",
                        run, groups.Count, swEnum.Elapsed.TotalMilliseconds, swShow.Elapsed.TotalMilliseconds,
                        swTotal.Elapsed.TotalMilliseconds, swStep.Elapsed.TotalMilliseconds / 10.0));
                }
                File.WriteAllLines(outLogPath, lines.ToArray());
                _tracker.Dispose();
                _wpfApp.Shutdown();
            };
            timer.Start();
            _wpfApp.Run();
        }

        private static void RunPreviewCapture(bool winMode, string themeArg, string outPngPath)
        {
            _config = AppConfig.Load();
            bool isLight = !themeArg.Equals("dark", StringComparison.OrdinalIgnoreCase);

            _wpfApp = new System.Windows.Application();
            _wpfApp.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _tracker = new WindowTracker();
            _window = new SwitcherWindow(_config, null);
            _window.EnsureHandleCreated();

            DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            bool shown = false;
            timer.Tick += delegate
            {
                if (!shown)
                {
                    shown = true;
                    List<AppGroup> groups = _tracker.GetAppGroups();
                    if (groups.Count > 0)
                    {
                        if (winMode)
                        {
                            AppGroup target = groups[0];
                            foreach (AppGroup g in groups)
                            {
                                if (g.Windows.Count > 1) { target = g; break; }
                            }
                            _window.ShowWindows(target, target.Windows.Count > 1 ? 1 : 0, isLight);
                        }
                        else
                        {
                            int sel = groups.Count > 1 ? 1 : 0;
                            for (int i = 0; i < groups.Count; i++)
                            {
                                if (groups[i].Windows.Count > 1) { sel = i; break; }
                            }
                            _window.ShowApps(groups, sel, isLight);
                        }
                    }
                    timer.Interval = TimeSpan.FromMilliseconds(320);
                }
                else
                {
                    timer.Stop();
                    try
                    {
                        CaptureWindowRegionToPng(_window, outPngPath);
                    }
                    catch { }
                    _window.HideInstant();
                    _tracker.Dispose();
                    _wpfApp.Shutdown();
                }
            };
            timer.Start();
            _wpfApp.Run();
        }

        private static void CaptureWindowRegionToPng(Window win, string outPngPath)
        {
            double dpiX = 1.0, dpiY = 1.0;
            PresentationSource src = PresentationSource.FromVisual(win);
            if (src != null && src.CompositionTarget != null)
            {
                dpiX = src.CompositionTarget.TransformToDevice.M11;
                dpiY = src.CompositionTarget.TransformToDevice.M22;
            }

            int pad = 28;
            int x = Math.Max(0, (int)Math.Round(win.Left * dpiX) - pad);
            int y = Math.Max(0, (int)Math.Round(win.Top * dpiY) - pad);
            int w = (int)Math.Round(win.Width * dpiX) + pad * 2;
            int h = (int)Math.Round(win.Height * dpiY) + pad * 2;

            using (Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.CopyFromScreen(x, y, 0, 0, new System.Drawing.Size(w, h), CopyPixelOperation.SourceCopy);
                }
                bmp.Save(outPngPath, ImageFormat.Png);
            }
        }

        private static void OnSwitchActionFromHook(SwitchAction action)
        {
            if (_wpfApp == null) return;
            _wpfApp.Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(delegate
            {
                HandleSwitchAction(action);
            }));
        }

        private static void HandleSwitchAction(SwitchAction action)
        {
            switch (action)
            {
                case SwitchAction.AppNext:
                case SwitchAction.AppPrev:
                    if (!_window.IsShowing || _window.IsWindowMode)
                    {
                        List<AppGroup> groups = _tracker.GetAppGroups();
                        if (groups.Count == 0)
                        {
                            _hook.ResetActiveState();
                            return;
                        }
                        int startIdx = groups.Count > 1
                            ? (action == SwitchAction.AppNext ? 1 : groups.Count - 1)
                            : 0;
                        _window.ShowApps(groups, startIdx, null);
                    }
                    else
                    {
                        _window.StepSelection(action == SwitchAction.AppNext ? 1 : -1);
                    }
                    break;

                case SwitchAction.WindowNext:
                case SwitchAction.WindowPrev:
                    if (!_window.IsShowing || !_window.IsWindowMode)
                    {
                        AppGroup active = _tracker.GetActiveAppGroup();
                        if (active == null || active.Windows.Count == 0)
                        {
                            _hook.ResetActiveState();
                            return;
                        }
                        int startIdx = active.Windows.Count > 1
                            ? (action == SwitchAction.WindowNext ? 1 : active.Windows.Count - 1)
                            : 0;
                        _window.ShowWindows(active, startIdx, null);
                    }
                    else
                    {
                        _window.StepSelection(action == SwitchAction.WindowNext ? 1 : -1);
                    }
                    break;

                case SwitchAction.CloseSelected:
                    if (!_window.IsShowing) return;
                    if (_window.IsWindowMode)
                    {
                        WindowItem targetWin = _window.SelectedWindow;
                        if (targetWin != null)
                        {
                            _tracker.CloseWindow(targetWin.Hwnd);
                            DispatcherTimer refresh = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
                            refresh.Tick += delegate
                            {
                                refresh.Stop();
                                if (!_window.IsShowing) return;
                                AppGroup active = _tracker.GetActiveAppGroup();
                                if (active == null || active.Windows.Count == 0)
                                {
                                    _window.HideInstant();
                                    _hook.ResetActiveState();
                                }
                                else
                                {
                                    _window.ShowWindows(active, Math.Min(_window.SelectedIndex, active.Windows.Count - 1), null);
                                }
                            };
                            refresh.Start();
                        }
                    }
                    else
                    {
                        AppGroup targetApp = _window.SelectedApp;
                        if (targetApp != null)
                        {
                            _tracker.CloseAppGroup(targetApp);
                            DispatcherTimer refresh = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
                            refresh.Tick += delegate
                            {
                                refresh.Stop();
                                if (!_window.IsShowing) return;
                                List<AppGroup> groups = _tracker.GetAppGroups();
                                if (groups.Count == 0)
                                {
                                    _window.HideInstant();
                                    _hook.ResetActiveState();
                                }
                                else
                                {
                                    _window.ShowApps(groups, Math.Min(_window.SelectedIndex, groups.Count - 1), null);
                                }
                            };
                            refresh.Start();
                        }
                    }
                    break;

                case SwitchAction.Cancel:
                    _window.HideInstant();
                    break;

                case SwitchAction.Commit:
                    if (!_window.IsShowing) return;
                    bool winMode = _window.IsWindowMode;
                    AppGroup selApp = _window.SelectedApp;
                    WindowItem selWin = _window.SelectedWindow;
                    _window.HideInstant();
                    if (winMode)
                    {
                        if (selWin != null) _tracker.ActivateSingleWindow(selWin.Hwnd);
                    }
                    else
                    {
                        if (selApp != null) _tracker.ActivateAppGroup(selApp, _config.RestoreMinimized);
                    }
                    break;
            }
        }

        private static void OnItemClicked(int idx)
        {
            if (!_window.IsShowing) return;
            _hook.ResetActiveState();
            bool winMode = _window.IsWindowMode;
            AppGroup selApp = _window.SelectedApp;
            WindowItem selWin = _window.SelectedWindow;
            _window.HideInstant();
            if (winMode)
            {
                if (selWin != null) _tracker.ActivateSingleWindow(selWin.Hwnd);
            }
            else
            {
                if (selApp != null) _tracker.ActivateAppGroup(selApp, _config.RestoreMinimized);
            }
        }

        private static void SetupTrayIcon()
        {
            _trayIcon = new NotifyIcon
            {
                Icon = CreateModernTrayIcon(),
                Text = "GlassSwitcher · Mac 风格毛玻璃应用切换",
                Visible = true
            };

            ContextMenuStrip menu = new ContextMenuStrip();

            ToolStripMenuItem headerItem = new ToolStripMenuItem("GlassSwitcher (Mac 毛玻璃切换)");
            headerItem.Enabled = false;
            menu.Items.Add(headerItem);
            menu.Items.Add(new ToolStripSeparator());

            // Theme submenu
            ToolStripMenuItem themeMenu = new ToolStripMenuItem("外观主题");
            ToolStripMenuItem tAuto = new ToolStripMenuItem("跟随系统 (自动)");
            ToolStripMenuItem tLight = new ToolStripMenuItem("浅色毛玻璃 (Mac 亮色)");
            ToolStripMenuItem tDark = new ToolStripMenuItem("深色毛玻璃 (Mac 暗色)");
            themeMenu.DropDownItems.AddRange(new ToolStripItem[] { tAuto, tLight, tDark });

            Action syncThemeChecks = delegate
            {
                tAuto.Checked = _config.Theme == ThemeSetting.Auto;
                tLight.Checked = _config.Theme == ThemeSetting.Light;
                tDark.Checked = _config.Theme == ThemeSetting.Dark;
            };
            syncThemeChecks();

            tAuto.Click += delegate { _config.Theme = ThemeSetting.Auto; _config.Save(); syncThemeChecks(); };
            tLight.Click += delegate { _config.Theme = ThemeSetting.Light; _config.Save(); syncThemeChecks(); };
            tDark.Click += delegate { _config.Theme = ThemeSetting.Dark; _config.Save(); syncThemeChecks(); };
            menu.Items.Add(themeMenu);

            // Size submenu
            ToolStripMenuItem sizeMenu = new ToolStripMenuItem("图标尺寸");
            ToolStripMenuItem sCompact = new ToolStripMenuItem("精致小巧");
            ToolStripMenuItem sStd = new ToolStripMenuItem("标准 (推荐)");
            ToolStripMenuItem sLarge = new ToolStripMenuItem("大图标");
            sizeMenu.DropDownItems.AddRange(new ToolStripItem[] { sCompact, sStd, sLarge });

            Action syncSizeChecks = delegate
            {
                sCompact.Checked = _config.Size == SizePreset.Compact;
                sStd.Checked = _config.Size == SizePreset.Standard;
                sLarge.Checked = _config.Size == SizePreset.Large;
            };
            syncSizeChecks();

            sCompact.Click += delegate { _config.Size = SizePreset.Compact; _config.Save(); syncSizeChecks(); };
            sStd.Click += delegate { _config.Size = SizePreset.Standard; _config.Save(); syncSizeChecks(); };
            sLarge.Click += delegate { _config.Size = SizePreset.Large; _config.Save(); syncSizeChecks(); };
            menu.Items.Add(sizeMenu);

            // Restore minimized toggle
            ToolStripMenuItem restoreItem = new ToolStripMenuItem("切换时自动恢复最小化窗口");
            restoreItem.Checked = _config.RestoreMinimized;
            restoreItem.Click += delegate
            {
                _config.RestoreMinimized = !_config.RestoreMinimized;
                restoreItem.Checked = _config.RestoreMinimized;
                _config.Save();
            };
            menu.Items.Add(restoreItem);

            // macOS Dock one-click taskbar toggle
            ToolStripMenuItem taskbarItem = new ToolStripMenuItem("任务栏单击展开全部窗口 (Mac Dock)");
            taskbarItem.Checked = _config.TaskbarOneClick;
            taskbarItem.Click += delegate
            {
                _config.TaskbarOneClick = !_config.TaskbarOneClick;
                taskbarItem.Checked = _config.TaskbarOneClick;
                _config.Save();
                if (_taskbarInterceptor != null) _taskbarInterceptor.RequestRefresh(0);
            };
            menu.Items.Add(taskbarItem);

            // Auto-start with Windows toggle
            ToolStripMenuItem startupItem = new ToolStripMenuItem("开机自动启动");
            startupItem.Checked = IsStartupEnabled();
            startupItem.Click += delegate
            {
                bool target = !startupItem.Checked;
                SetStartupEnabled(target);
                startupItem.Checked = IsStartupEnabled();
            };
            menu.Items.Add(startupItem);

            // Native Windows 10/11 Edge tabs in Alt+Tab suppression toggle
            ToolStripMenuItem edgeTabsItem = new ToolStripMenuItem("隐藏原生 Edge 标签页占格");
            edgeTabsItem.Checked = IsEdgeAltTabHidden();
            edgeTabsItem.Click += delegate
            {
                bool target = !edgeTabsItem.Checked;
                SetEdgeAltTabHidden(target);
                edgeTabsItem.Checked = IsEdgeAltTabHidden();
            };
            menu.Items.Add(edgeTabsItem);

            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem openDirItem = new ToolStripMenuItem("打开安装与配置目录");
            openDirItem.Click += delegate
            {
                try { Process.Start("explorer.exe", AppDomain.CurrentDomain.BaseDirectory); } catch { }
            };
            menu.Items.Add(openDirItem);

            ToolStripMenuItem exitItem = new ToolStripMenuItem("退出 GlassSwitcher");
            exitItem.Click += delegate
            {
                _wpfApp.Shutdown();
            };
            menu.Items.Add(exitItem);

            _trayIcon.ContextMenuStrip = menu;
        }

        private static Icon CreateModernTrayIcon()
        {
            using (Bitmap bmp = new Bitmap(32, 32, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);

                    // Back frosted card
                    using (GraphicsPath p1 = RoundedRect(new RectangleF(3, 7, 17, 17), 5))
                    using (SolidBrush b1 = new SolidBrush(Color.FromArgb(175, 110, 168, 254)))
                    {
                        g.FillPath(b1, p1);
                    }

                    // Front glossy card
                    using (GraphicsPath p2 = RoundedRect(new RectangleF(11, 9, 18, 18), 5.5f))
                    using (LinearGradientBrush b2 = new LinearGradientBrush(
                        new PointF(11, 9), new PointF(29, 27),
                        Color.FromArgb(245, 76, 148, 255),
                        Color.FromArgb(245, 40, 108, 235)))
                    using (Pen rim = new Pen(Color.FromArgb(200, 255, 255, 255), 1.4f))
                    {
                        g.FillPath(b2, p2);
                        g.DrawPath(rim, p2);
                    }
                }
                IntPtr hIcon = bmp.GetHicon();
                Icon ic = Icon.FromHandle(hIcon);
                return (Icon)ic.Clone();
            }
        }

        private static GraphicsPath RoundedRect(RectangleF r, float rad)
        {
            float d = rad * 2f;
            GraphicsPath p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        private const string RunRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ExplorerAdvRegPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
        private const string StartupValueName = "GlassSwitcher";

        private static bool IsStartupEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunRegPath, false))
                {
                    if (key != null && key.GetValue(StartupValueName) != null)
                        return true;
                }
            }
            catch { }

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("schtasks.exe", "/Query /TN \"GlassSwitcher\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using (Process p = Process.Start(psi))
                {
                    if (p != null && p.WaitForExit(1500))
                        return p.ExitCode == 0;
                }
            }
            catch { }

            return false;
        }

        private static void SetStartupEnabled(bool enable)
        {
            string exePath = Process.GetCurrentProcess().MainModule.FileName;
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunRegPath, true))
                {
                    if (key != null)
                    {
                        if (enable)
                            key.SetValue(StartupValueName, "\"" + exePath + "\"", RegistryValueKind.String);
                        else
                            key.DeleteValue(StartupValueName, false);
                    }
                }
            }
            catch { }

            if (!enable)
            {
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo("schtasks.exe", "/Delete /TN \"GlassSwitcher\" /F")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false
                    };
                    using (Process p = Process.Start(psi))
                    {
                        if (p != null) p.WaitForExit(1500);
                    }
                }
                catch { }
            }
        }

        private static bool IsEdgeAltTabHidden()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(ExplorerAdvRegPath, false))
                {
                    if (key != null)
                    {
                        object v = key.GetValue("MultiTaskingAltTabFilter");
                        if (v is int) return ((int)v) == 3;
                    }
                }
            }
            catch { }
            return false;
        }

        private static void SetEdgeAltTabHidden(bool hide)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(ExplorerAdvRegPath, true))
                {
                    if (key != null)
                    {
                        key.SetValue("MultiTaskingAltTabFilter", hide ? 3 : 2, RegistryValueKind.DWord);
                    }
                }
            }
            catch { }
        }

        private static void Cleanup()
        {
            try { if (_taskbarInterceptor != null) _taskbarInterceptor.Dispose(); } catch { }
            try { if (_hook != null) _hook.Dispose(); } catch { }
            try { if (_tracker != null) _tracker.Dispose(); } catch { }
            try
            {
                if (_trayIcon != null)
                {
                    _trayIcon.Visible = false;
                    _trayIcon.Dispose();
                }
            }
            catch { }
        }
    }
}
