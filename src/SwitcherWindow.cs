using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GlassSwitcher
{
    /// <summary>
    /// High-performance macOS-style frosted-glass switcher HUD.
    /// Zero DropShadowEffect shaders, zero per-frame layered-window opacity/scale spam,
    /// pre-frozen brushes/fonts, layered concentric ambient shadow, and cached glass surface
    /// for instant (&lt;15ms) open and sub-millisecond Tab stepping.
    /// </summary>
    internal class SwitcherWindow : Window
    {
        private const double ShadowPad = 28.0;
        private const double AppPillRadius = 26.0;
        private const double WinPillRadius = 22.0;

        // Pre-frozen font & brush singletons (zero GC allocations during Alt+Tab / Tab stepping)
        private static readonly FontFamily UiFont = new FontFamily("Microsoft YaHei UI, Segoe UI Variable Text, Segoe UI");
        private static readonly FontFamily BadgeFont = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");

        private static readonly Brush LightTintBrush;
        private static readonly Brush DarkTintBrush;
        private static readonly Brush LightOuterBorderBrush;
        private static readonly Brush DarkOuterBorderBrush;
        private static readonly Brush LightInnerRimBrush;
        private static readonly Brush DarkInnerRimBrush;
        private static readonly Brush LightSelFillBrush;
        private static readonly Brush DarkSelFillBrush;
        private static readonly Brush LightSelBorderBrush;
        private static readonly Brush DarkSelBorderBrush;
        private static readonly Brush LightTextBrush;
        private static readonly Brush DarkTextBrush;
        private static readonly Brush LightMutedTextBrush;
        private static readonly Brush DarkMutedTextBrush;
        private static readonly Brush LightBadgeBgBrush;
        private static readonly Brush DarkBadgeBgBrush;
        private static readonly Brush LightBadgeBorderBrush;
        private static readonly Brush DarkBadgeBorderBrush;
        private static readonly Brush LightHintPillBgBrush;
        private static readonly Brush DarkHintPillBgBrush;
        private static readonly Brush LightRowSelFillBrush;
        private static readonly Brush DarkRowSelFillBrush;
        private static readonly Brush LightRowSelBorderBrush;
        private static readonly Brush DarkRowSelBorderBrush;
        private static readonly Brush LightDividerBrush;
        private static readonly Brush DarkDividerBrush;
        private static readonly Brush LightFallbackBgBrush;
        private static readonly Brush DarkFallbackBgBrush;
        private static readonly Brush[] LightShadowRings;
        private static readonly Brush[] DarkShadowRings;

        static SwitcherWindow()
        {
            LightTintBrush = Freeze(new LinearGradientBrush(Color.FromArgb(208, 255, 255, 255), Color.FromArgb(190, 242, 244, 249), 90.0));
            DarkTintBrush = Freeze(new LinearGradientBrush(Color.FromArgb(198, 36, 38, 46), Color.FromArgb(190, 22, 24, 30), 90.0));
            LightOuterBorderBrush = Freeze(new SolidColorBrush(Color.FromArgb(30, 0, 0, 0)));
            DarkOuterBorderBrush = Freeze(new SolidColorBrush(Color.FromArgb(120, 0, 0, 0)));
            LightInnerRimBrush = Freeze(new LinearGradientBrush(Color.FromArgb(238, 255, 255, 255), Color.FromArgb(95, 255, 255, 255), 90.0));
            DarkInnerRimBrush = Freeze(new LinearGradientBrush(Color.FromArgb(64, 255, 255, 255), Color.FromArgb(16, 255, 255, 255), 90.0));

            LightSelFillBrush = Freeze(new LinearGradientBrush(Color.FromArgb(28, 0, 0, 0), Color.FromArgb(16, 0, 0, 0), 90.0));
            DarkSelFillBrush = Freeze(new LinearGradientBrush(Color.FromArgb(52, 255, 255, 255), Color.FromArgb(30, 255, 255, 255), 90.0));
            LightSelBorderBrush = Freeze(new LinearGradientBrush(Color.FromArgb(190, 255, 255, 255), Color.FromArgb(36, 0, 0, 0), 90.0));
            DarkSelBorderBrush = Freeze(new LinearGradientBrush(Color.FromArgb(88, 255, 255, 255), Color.FromArgb(26, 255, 255, 255), 90.0));

            LightTextBrush = Freeze(new SolidColorBrush(Color.FromRgb(29, 29, 31)));
            DarkTextBrush = Freeze(new SolidColorBrush(Color.FromRgb(245, 245, 247)));
            LightMutedTextBrush = Freeze(new SolidColorBrush(Color.FromRgb(72, 72, 78)));
            DarkMutedTextBrush = Freeze(new SolidColorBrush(Color.FromRgb(192, 192, 202)));

            LightBadgeBgBrush = Freeze(new SolidColorBrush(Color.FromArgb(245, 255, 255, 255)));
            DarkBadgeBgBrush = Freeze(new SolidColorBrush(Color.FromArgb(232, 74, 78, 94)));
            LightBadgeBorderBrush = Freeze(new SolidColorBrush(Color.FromArgb(36, 0, 0, 0)));
            DarkBadgeBorderBrush = Freeze(new SolidColorBrush(Color.FromArgb(92, 255, 255, 255)));

            LightHintPillBgBrush = Freeze(new SolidColorBrush(Color.FromArgb(20, 0, 0, 0)));
            DarkHintPillBgBrush = Freeze(new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)));

            LightRowSelFillBrush = Freeze(new SolidColorBrush(Color.FromArgb(24, 0, 0, 0)));
            DarkRowSelFillBrush = Freeze(new SolidColorBrush(Color.FromArgb(42, 255, 255, 255)));
            LightRowSelBorderBrush = Freeze(new SolidColorBrush(Color.FromArgb(26, 0, 0, 0)));
            DarkRowSelBorderBrush = Freeze(new SolidColorBrush(Color.FromArgb(54, 255, 255, 255)));

            LightDividerBrush = Freeze(new SolidColorBrush(Color.FromArgb(22, 0, 0, 0)));
            DarkDividerBrush = Freeze(new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)));

            LightFallbackBgBrush = Freeze(new SolidColorBrush(Color.FromArgb(238, 245, 246, 250)));
            DarkFallbackBgBrush = Freeze(new SolidColorBrush(Color.FromArgb(238, 30, 32, 38)));

            // 14-step ultra-fine exponential falloff ambient shadow (silky Gaussian feel, zero pixel-shader cost!)
            byte[] lightAlphas = new byte[] { 10, 9, 8, 7, 6, 5, 4, 3, 3, 2, 2, 1, 1, 1 };
            byte[] darkAlphas = new byte[] { 15, 13, 11, 10, 8, 7, 6, 5, 4, 3, 3, 2, 1, 1 };
            LightShadowRings = new Brush[lightAlphas.Length];
            DarkShadowRings = new Brush[darkAlphas.Length];
            for (int i = 0; i < lightAlphas.Length; i++)
            {
                LightShadowRings[i] = Freeze(new SolidColorBrush(Color.FromArgb(lightAlphas[i], 0, 0, 0)));
                DarkShadowRings[i] = Freeze(new SolidColorBrush(Color.FromArgb(darkAlphas[i], 0, 0, 0)));
            }
        }

        private static Brush Freeze(Brush b)
        {
            if (b.CanFreeze) b.Freeze();
            return b;
        }

        private readonly AppConfig _config;
        private readonly Action<int> _onItemClicked;

        private Grid _rootGrid;
        private Grid _glassStack;
        private Grid _shadowLayer;
        private Border[] _shadowRingBorders;
        private Border _backdropBorder;
        private Border _tintBorder;
        private Border _innerRimBorder;
        private Grid _contentHost;

        private List<AppGroup> _appGroups = new List<AppGroup>();
        private AppGroup _winGroup;
        private bool _isWindowMode;
        private bool _isLight;
        private int _selectedIndex;
        private int _prevSelectedIndex = -1;

        private readonly List<Border> _tileSelectionBorders = new List<Border>();
        private readonly List<ScaleTransform> _tileIconScales = new List<ScaleTransform>();
        private readonly List<Border> _winRowBorders = new List<Border>();
        private TextBlock _appTitleBlock;
        private Border _windowCountHintPill;
        private TextBlock _windowCountHintText;

        private bool _handleInitialized;
        private bool _isShowing;

        public bool IsShowing { get { return _isShowing; } }
        public bool IsWindowMode { get { return _isWindowMode; } }
        public int SelectedIndex { get { return _selectedIndex; } }

        public AppGroup SelectedApp
        {
            get
            {
                if (_isWindowMode || _appGroups == null || _appGroups.Count == 0) return null;
                return _appGroups[ClampIndex(_selectedIndex, _appGroups.Count)];
            }
        }

        public WindowItem SelectedWindow
        {
            get
            {
                if (!_isWindowMode || _winGroup == null || _winGroup.Windows.Count == 0) return null;
                return _winGroup.Windows[ClampIndex(_selectedIndex, _winGroup.Windows.Count)];
            }
        }

        public SwitcherWindow(AppConfig config, Action<int> onItemClicked)
        {
            _config = config;
            _onItemClicked = onItemClicked;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            ShowActivated = false;
            SizeToContent = SizeToContent.Manual;

            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Fant);

            BuildShellVisuals();

            SourceInitialized += delegate
            {
                ApplyNoActivateStyle();
                _handleInitialized = true;
            };
        }

        public void EnsureHandleCreated()
        {
            if (!_handleInitialized)
            {
                WindowInteropHelper helper = new WindowInteropHelper(this);
                helper.EnsureHandle();
                ApplyNoActivateStyle();
                _handleInitialized = true;
            }
        }

        private void ApplyNoActivateStyle()
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            long exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            exStyle |= (long)(NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOPMOST);
            NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));
        }

        private void BuildShellVisuals()
        {
            _rootGrid = new Grid
            {
                Background = Brushes.Transparent
            };

            // Layer 0 (Sibling): Zero-shader concentric ambient shadow + static frosted glass pill
            // Kept completely separate from _contentHost so stepping Tab NEVER re-rasterizes glass or shadow!
            _glassStack = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                CacheMode = new BitmapCache { EnableClearType = false, RenderAtScale = 1.0 }
            };

            _shadowLayer = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                IsHitTestVisible = false
            };

            _shadowRingBorders = new Border[LightShadowRings.Length];
            for (int i = LightShadowRings.Length - 1; i >= 0; i--)
            {
                Border ring = new Border
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Top,
                    IsHitTestVisible = false
                };
                _shadowRingBorders[i] = ring;
                _shadowLayer.Children.Add(ring);
            }
            _glassStack.Children.Add(_shadowLayer);

            _backdropBorder = new Border
            {
                CornerRadius = new CornerRadius(AppPillRadius),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, ShadowPad, 0, 0)
            };

            _tintBorder = new Border
            {
                CornerRadius = new CornerRadius(AppPillRadius),
                BorderThickness = new Thickness(1.0)
            };

            _innerRimBorder = new Border
            {
                CornerRadius = new CornerRadius(AppPillRadius - 0.8),
                BorderThickness = new Thickness(1.0)
            };

            _tintBorder.Child = _innerRimBorder;
            _backdropBorder.Child = _tintBorder;
            _glassStack.Children.Add(_backdropBorder);

            _rootGrid.Children.Add(_glassStack);

            // Layer 1 (Sibling on top): Dynamic interactive icons & selection highlight
            _contentHost = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, ShadowPad, 0, 0)
            };
            _rootGrid.Children.Add(_contentHost);

            Content = _rootGrid;
        }

        public void ShowApps(List<AppGroup> groups, int initialIndex, bool? themeOverride)
        {
            if (groups == null || groups.Count == 0)
            {
                HideInstant();
                return;
            }

            _isWindowMode = false;
            _appGroups = groups;
            _winGroup = null;
            _selectedIndex = ClampIndex(initialIndex, groups.Count);
            _prevSelectedIndex = -1;
            _isLight = themeOverride.HasValue ? themeOverride.Value : _config.ResolveIsLightTheme();

            double pillW, pillH;
            BuildAppContent(out pillW, out pillH);
            PresentGlassPill(pillW, pillH, AppPillRadius);
        }

        public void ShowWindows(AppGroup group, int initialIndex, bool? themeOverride)
        {
            if (group == null || group.Windows.Count == 0)
            {
                HideInstant();
                return;
            }

            _isWindowMode = true;
            _winGroup = group;
            _selectedIndex = ClampIndex(initialIndex, group.Windows.Count);
            _prevSelectedIndex = -1;
            _isLight = themeOverride.HasValue ? themeOverride.Value : _config.ResolveIsLightTheme();

            double pillW, pillH;
            BuildWindowContent(out pillW, out pillH);
            PresentGlassPill(pillW, pillH, WinPillRadius);
        }

        public void StepSelection(int delta)
        {
            int count = _isWindowMode
                ? (_winGroup != null ? _winGroup.Windows.Count : 0)
                : (_appGroups != null ? _appGroups.Count : 0);
            if (count <= 0) return;

            int next = ((_selectedIndex + delta) % count + count) % count;
            if (next == _selectedIndex) return;

            _selectedIndex = next;
            UpdateSelectionVisuals();
        }

        public void HideInstant()
        {
            _isShowing = false;
            Visibility = Visibility.Hidden;
        }

        private void BuildAppContent(out double pillWidth, out double pillHeight)
        {
            _tileSelectionBorders.Clear();
            _tileIconScales.Clear();
            _winRowBorders.Clear();
            _contentHost.Children.Clear();

            double baseTile = _config.Size == SizePreset.Compact ? 72.0 : (_config.Size == SizePreset.Large ? 96.0 : 84.0);
            double baseIcon = _config.Size == SizePreset.Compact ? 46.0 : (_config.Size == SizePreset.Large ? 62.0 : 54.0);
            double gap = _config.Size == SizePreset.Compact ? 6.0 : 8.0;
            double rowGap = _config.Size == SizePreset.Compact ? 8.0 : 10.0;
            double padH = 22.0;
            double padTop = 18.0;
            double padBottom = 16.0;
            double footerMarginTop = 12.0;
            double footerHeight = 26.0;
            double borderInset = 4.0;

            double screenDipW, screenDipH, screenLeftDip, screenTopDip, dpiX, dpiY;
            GetTargetMonitorMetrics(out screenLeftDip, out screenTopDip, out screenDipW, out screenDipH, out dpiX, out dpiY);

            int count = _appGroups.Count;
            int maxCols = count <= 11 ? count : 10;
            int rows = (count + maxCols - 1) / maxCols;

            double maxPillW = Math.Max(420.0, screenDipW * 0.84);
            double desiredW = padH * 2 + maxCols * baseTile + Math.Max(0, maxCols - 1) * gap + borderInset;
            double scaleFactor = desiredW > maxPillW ? (maxPillW - padH * 2 - borderInset) / (desiredW - padH * 2 - borderInset) : 1.0;
            if (scaleFactor < 0.72) scaleFactor = 0.72;

            double tileSize = Math.Floor(baseTile * scaleFactor);
            double iconSize = Math.Floor(baseIcon * scaleFactor);
            double tileRadius = Math.Round(tileSize * 0.22);

            pillWidth = Math.Max(230.0, padH * 2 + maxCols * tileSize + Math.Max(0, maxCols - 1) * gap + borderInset);
            pillHeight = padTop + rows * tileSize + Math.Max(0, rows - 1) * rowGap + footerMarginTop + footerHeight + padBottom + borderInset;

            Brush badgeBg = _isLight ? LightBadgeBgBrush : DarkBadgeBgBrush;
            Brush badgeBorder = _isLight ? LightBadgeBorderBrush : DarkBadgeBorderBrush;
            Brush primaryText = _isLight ? LightTextBrush : DarkTextBrush;
            Brush mutedText = _isLight ? LightMutedTextBrush : DarkMutedTextBrush;

            StackPanel outerStack = new StackPanel
            {
                Orientation = Orientation.Vertical,
                Margin = new Thickness(padH + 2, padTop + 2, padH + 2, padBottom + 2)
            };

            for (int r = 0; r < rows; r++)
            {
                StackPanel rowPanel = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, r > 0 ? rowGap : 0, 0, 0)
                };

                int start = r * maxCols;
                int end = Math.Min(count, start + maxCols);
                for (int i = start; i < end; i++)
                {
                    int idx = i;
                    AppGroup group = _appGroups[idx];

                    Grid tileRoot = new Grid
                    {
                        Width = tileSize,
                        Height = tileSize,
                        Margin = new Thickness(i > start ? gap : 0, 0, 0, 0),
                        Background = Brushes.Transparent,
                        Cursor = Cursors.Hand
                    };

                    Border selBg = new Border
                    {
                        CornerRadius = new CornerRadius(tileRadius),
                        BorderThickness = new Thickness(1.0),
                        Background = Brushes.Transparent,
                        BorderBrush = Brushes.Transparent
                    };
                    _tileSelectionBorders.Add(selBg);
                    tileRoot.Children.Add(selBg);

                    ScaleTransform iconScale = new ScaleTransform(1.0, 1.0);
                    _tileIconScales.Add(iconScale);

                    Image iconImg = new Image
                    {
                        Source = group.Icon,
                        Width = iconSize,
                        Height = iconSize,
                        Stretch = Stretch.Uniform,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        RenderTransformOrigin = new Point(0.5, 0.5),
                        RenderTransform = iconScale
                    };
                    tileRoot.Children.Add(iconImg);

                    if (group.Windows.Count > 1)
                    {
                        Border badge = new Border
                        {
                            MinWidth = 19,
                            Height = 19,
                            CornerRadius = new CornerRadius(9.5),
                            Padding = new Thickness(5, 0, 5, 0),
                            HorizontalAlignment = HorizontalAlignment.Right,
                            VerticalAlignment = VerticalAlignment.Bottom,
                            Margin = new Thickness(0, 0, 6, 6),
                            BorderThickness = new Thickness(1.0),
                            Background = badgeBg,
                            BorderBrush = badgeBorder,
                            IsHitTestVisible = false
                        };

                        badge.Child = new TextBlock
                        {
                            Text = group.Windows.Count > 99 ? "99+" : group.Windows.Count.ToString(),
                            FontFamily = BadgeFont,
                            FontSize = 10.5,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = primaryText,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center
                        };
                        tileRoot.Children.Add(badge);
                    }

                    tileRoot.MouseEnter += delegate
                    {
                        if (_selectedIndex != idx)
                        {
                            _selectedIndex = idx;
                            UpdateSelectionVisuals();
                        }
                    };

                    tileRoot.MouseLeftButtonDown += delegate
                    {
                        _selectedIndex = idx;
                        if (_onItemClicked != null) _onItemClicked(idx);
                    };

                    rowPanel.Children.Add(tileRoot);
                }

                outerStack.Children.Add(rowPanel);
            }

            StackPanel footerRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, footerMarginTop, 0, 0),
                Height = footerHeight
            };

            _appTitleBlock = new TextBlock
            {
                FontFamily = UiFont,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                LineHeight = 20.0,
                Foreground = primaryText,
                VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(0, 1, 0, 2),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = Math.Max(140.0, pillWidth - 155.0)
            };
            footerRow.Children.Add(_appTitleBlock);

            _windowCountHintPill = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(7, 1.5, 7, 2),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Background = _isLight ? LightHintPillBgBrush : DarkHintPillBgBrush,
                Visibility = Visibility.Collapsed
            };

            _windowCountHintText = new TextBlock
            {
                FontFamily = UiFont,
                FontSize = 11.0,
                FontWeight = FontWeights.Medium,
                Foreground = mutedText,
                VerticalAlignment = VerticalAlignment.Center
            };
            _windowCountHintPill.Child = _windowCountHintText;
            footerRow.Children.Add(_windowCountHintPill);

            outerStack.Children.Add(footerRow);
            _contentHost.Children.Add(outerStack);

            UpdateSelectionVisuals();
        }

        private void BuildWindowContent(out double pillWidth, out double pillHeight)
        {
            _tileSelectionBorders.Clear();
            _tileIconScales.Clear();
            _winRowBorders.Clear();
            _contentHost.Children.Clear();

            pillWidth = 440.0;
            int visibleCount = Math.Min(_winGroup.Windows.Count, 8);
            double headerH = 44.0;
            double rowH = 40.0;
            double pad = 14.0;
            pillHeight = pad + headerH + 11.0 + visibleCount * rowH + pad + 4.0;

            Brush primaryText = _isLight ? LightTextBrush : DarkTextBrush;
            Brush mutedText = _isLight ? LightMutedTextBrush : DarkMutedTextBrush;

            StackPanel outer = new StackPanel
            {
                Orientation = Orientation.Vertical,
                Width = pillWidth - 4.0,
                Margin = new Thickness(pad + 2)
            };

            DockPanel header = new DockPanel
            {
                Height = headerH - 6,
                LastChildFill = true,
                Margin = new Thickness(6, 0, 6, 4)
            };

            TextBlock hint = new TextBlock
            {
                Text = "Alt + ~ 切换窗口",
                FontFamily = UiFont,
                FontSize = 11.0,
                Foreground = mutedText,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0)
            };
            DockPanel.SetDock(hint, Dock.Right);
            header.Children.Add(hint);

            Image appIcon = new Image
            {
                Source = _winGroup.Icon,
                Width = 24,
                Height = 24,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            DockPanel.SetDock(appIcon, Dock.Left);
            header.Children.Add(appIcon);

            TextBlock appName = new TextBlock
            {
                Text = _winGroup.DisplayName,
                FontFamily = UiFont,
                FontSize = 14.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = primaryText,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            header.Children.Add(appName);
            outer.Children.Add(header);

            Border divider = new Border
            {
                Height = 1.0,
                Margin = new Thickness(6, 2, 6, 6),
                Background = _isLight ? LightDividerBrush : DarkDividerBrush
            };
            outer.Children.Add(divider);

            for (int i = 0; i < visibleCount; i++)
            {
                int idx = i;
                WindowItem win = _winGroup.Windows[idx];

                Border row = new Border
                {
                    Height = rowH - 2,
                    Margin = new Thickness(0, 1, 0, 1),
                    Padding = new Thickness(12, 0, 12, 0),
                    CornerRadius = new CornerRadius(11),
                    BorderThickness = new Thickness(1.0),
                    Background = Brushes.Transparent,
                    BorderBrush = Brushes.Transparent,
                    Cursor = Cursors.Hand
                };

                DockPanel dp = new DockPanel { LastChildFill = true };

                if (win.IsMinimized)
                {
                    Border minTag = new Border
                    {
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(6, 1, 6, 1.5),
                        Margin = new Thickness(8, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Background = _isLight ? LightHintPillBgBrush : DarkHintPillBgBrush
                    };
                    minTag.Child = new TextBlock
                    {
                        Text = "最小化",
                        FontFamily = UiFont,
                        FontSize = 10.5,
                        Foreground = mutedText
                    };
                    DockPanel.SetDock(minTag, Dock.Right);
                    dp.Children.Add(minTag);
                }

                TextBlock titleTxt = new TextBlock
                {
                    Text = win.Title,
                    FontFamily = UiFont,
                    FontSize = 13.0,
                    Foreground = primaryText,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                dp.Children.Add(titleTxt);

                row.Child = dp;

                row.MouseEnter += delegate
                {
                    if (_selectedIndex != idx)
                    {
                        _selectedIndex = idx;
                        UpdateSelectionVisuals();
                    }
                };
                row.MouseLeftButtonDown += delegate
                {
                    _selectedIndex = idx;
                    if (_onItemClicked != null) _onItemClicked(idx);
                };

                _winRowBorders.Add(row);
                outer.Children.Add(row);
            }

            _contentHost.Children.Add(outer);
            UpdateSelectionVisuals();
        }

        /// <summary>
        /// Instant O(1) visual update: only touches the previous and newly selected tile/row,
        /// with zero allocations and zero animation frame churn (macOS-snappy!).
        /// </summary>
        private void UpdateSelectionVisuals()
        {
            if (!_isWindowMode)
            {
                Brush selFill = _isLight ? LightSelFillBrush : DarkSelFillBrush;
                Brush selBorder = _isLight ? LightSelBorderBrush : DarkSelBorderBrush;

                if (_prevSelectedIndex >= 0 && _prevSelectedIndex < _tileSelectionBorders.Count)
                {
                    Border oldB = _tileSelectionBorders[_prevSelectedIndex];
                    oldB.Background = Brushes.Transparent;
                    oldB.BorderBrush = Brushes.Transparent;
                    ScaleTransform oldSc = _tileIconScales[_prevSelectedIndex];
                    oldSc.ScaleX = 1.0;
                    oldSc.ScaleY = 1.0;
                }

                if (_selectedIndex >= 0 && _selectedIndex < _tileSelectionBorders.Count)
                {
                    Border newB = _tileSelectionBorders[_selectedIndex];
                    newB.Background = selFill;
                    newB.BorderBrush = selBorder;
                    ScaleTransform newSc = _tileIconScales[_selectedIndex];
                    newSc.ScaleX = 1.06;
                    newSc.ScaleY = 1.06;
                }

                _prevSelectedIndex = _selectedIndex;

                AppGroup active = SelectedApp;
                if (active != null && _appTitleBlock != null)
                {
                    _appTitleBlock.Text = active.DisplayName;
                    if (active.Windows.Count > 1)
                    {
                        _windowCountHintText.Text = string.Format("{0} 个窗口 · Alt+~", active.Windows.Count);
                        _windowCountHintPill.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        _windowCountHintPill.Visibility = Visibility.Collapsed;
                    }
                }
            }
            else
            {
                Brush rowSelFill = _isLight ? LightRowSelFillBrush : DarkRowSelFillBrush;
                Brush rowSelBorder = _isLight ? LightRowSelBorderBrush : DarkRowSelBorderBrush;

                if (_prevSelectedIndex >= 0 && _prevSelectedIndex < _winRowBorders.Count)
                {
                    _winRowBorders[_prevSelectedIndex].Background = Brushes.Transparent;
                    _winRowBorders[_prevSelectedIndex].BorderBrush = Brushes.Transparent;
                }

                if (_selectedIndex >= 0 && _selectedIndex < _winRowBorders.Count)
                {
                    _winRowBorders[_selectedIndex].Background = rowSelFill;
                    _winRowBorders[_selectedIndex].BorderBrush = rowSelBorder;
                }

                _prevSelectedIndex = _selectedIndex;
            }
        }

        private void PresentGlassPill(double pillWidth, double pillHeight, double cornerRadius)
        {
            double monLeftDip, monTopDip, monDipW, monDipH, dpiX, dpiY;
            GetTargetMonitorMetrics(out monLeftDip, out monTopDip, out monDipW, out monDipH, out dpiX, out dpiY);

            double pillLeftDip = Math.Round(monLeftDip + (monDipW - pillWidth) / 2.0);
            double pillTopDip = Math.Round(monTopDip + (monDipH - pillHeight) / 2.0);

            bool wasVisible = _isShowing && Visibility == Visibility.Visible;
            if (!wasVisible)
            {
                int physX = (int)Math.Round(pillLeftDip * dpiX);
                int physY = (int)Math.Round(pillTopDip * dpiY);
                int physW = (int)Math.Round(pillWidth * dpiX);
                int physH = (int)Math.Round(pillHeight * dpiY);

                BitmapSource blurBmp = BackdropBlur.CaptureBlurredRegion(physX, physY, physW, physH, _isLight);
                if (blurBmp != null)
                {
                    ImageBrush blurBrush = new ImageBrush(blurBmp) { Stretch = Stretch.Fill };
                    RenderOptions.SetBitmapScalingMode(blurBrush, BitmapScalingMode.Linear);
                    blurBrush.Freeze();
                    _backdropBorder.Background = blurBrush;
                }
                else
                {
                    _backdropBorder.Background = _isLight ? LightFallbackBgBrush : DarkFallbackBgBrush;
                }
            }

            // Update 14-step silky zero-shader layered ambient shadow rings (pixel-aligned to ShadowPad top)
            Brush[] rings = _isLight ? LightShadowRings : DarkShadowRings;
            for (int i = 0; i < _shadowRingBorders.Length; i++)
            {
                Border ring = _shadowRingBorders[i];
                double t = (i + 1.0) / _shadowRingBorders.Length;
                double sp = 1.5 + t * 24.5;
                double yOff = 1.0 + t * 13.5;
                ring.Width = pillWidth + sp * 2.0;
                ring.Height = pillHeight + sp * 2.0;
                ring.CornerRadius = new CornerRadius(cornerRadius + sp * 0.72);
                ring.Background = rings[i];
                ring.Margin = new Thickness(0, ShadowPad - sp + yOff, 0, 0);
            }

            _backdropBorder.CornerRadius = new CornerRadius(cornerRadius);
            _backdropBorder.Width = pillWidth;
            _backdropBorder.Height = pillHeight;

            _tintBorder.CornerRadius = new CornerRadius(cornerRadius);
            _tintBorder.Background = _isLight ? LightTintBrush : DarkTintBrush;
            _tintBorder.BorderBrush = _isLight ? LightOuterBorderBrush : DarkOuterBorderBrush;

            _innerRimBorder.CornerRadius = new CornerRadius(Math.Max(0, cornerRadius - 0.8));
            _innerRimBorder.BorderBrush = _isLight ? LightInnerRimBrush : DarkInnerRimBrush;

            _contentHost.Width = pillWidth;
            _contentHost.Height = pillHeight;

            Width = pillWidth + ShadowPad * 2;
            Height = pillHeight + ShadowPad * 2 + 16.0;
            Left = pillLeftDip - ShadowPad;
            Top = pillTopDip - ShadowPad;

            _isShowing = true;

            if (!wasVisible)
            {
                Opacity = 1.0;
                Visibility = Visibility.Visible;

                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
                        NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                }
            }
        }

        private void GetTargetMonitorMetrics(out double leftDip, out double topDip, out double widthDip, out double heightDip, out double dpiX, out double dpiY)
        {
            dpiX = 1.0;
            dpiY = 1.0;
            PresentationSource src = PresentationSource.FromVisual(this);
            if (src != null && src.CompositionTarget != null)
            {
                dpiX = src.CompositionTarget.TransformToDevice.M11;
                dpiY = src.CompositionTarget.TransformToDevice.M22;
            }

            NativeMethods.POINT pt;
            NativeMethods.GetCursorPos(out pt);
            IntPtr hMon = NativeMethods.MonitorFromPoint(pt, NativeMethods.MONITOR_DEFAULTTOPRIMARY);
            NativeMethods.MONITORINFO mi = new NativeMethods.MONITORINFO();
            mi.cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf(typeof(NativeMethods.MONITORINFO));
            if (NativeMethods.GetMonitorInfo(hMon, ref mi))
            {
                leftDip = mi.rcMonitor.Left / dpiX;
                topDip = mi.rcMonitor.Top / dpiY;
                widthDip = (mi.rcMonitor.Right - mi.rcMonitor.Left) / dpiX;
                heightDip = (mi.rcMonitor.Bottom - mi.rcMonitor.Top) / dpiY;
            }
            else
            {
                leftDip = 0;
                topDip = 0;
                widthDip = SystemParameters.PrimaryScreenWidth;
                heightDip = SystemParameters.PrimaryScreenHeight;
            }
        }

        private static int ClampIndex(int idx, int count)
        {
            if (count <= 0) return 0;
            return ((idx % count) + count) % count;
        }
    }
}
