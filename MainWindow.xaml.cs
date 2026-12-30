using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Lumora.Models;
using Lumora.Native;
using Lumora.Services;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;

namespace Lumora
{
    public partial class MainWindow : Window
    {
        private DashboardData _data;
        private DispatcherTimer _secondTimer;
        private DispatcherTimer _dataTimer;
        private DispatcherTimer _saveDebounceTimer;
        private System.Windows.Forms.NotifyIcon _trayIcon;
        private HwndSource _hwndSource;

        private readonly Dictionary<string, FrameworkElement> _widgetHosts = new Dictionary<string, FrameworkElement>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Border> _widgetBlurLayers = new Dictionary<string, Border>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Border> _widgetRimLayers = new Dictionary<string, Border>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Border> _widgetResizeHandles = new Dictionary<string, Border>(StringComparer.OrdinalIgnoreCase);
        private readonly List<KeyValuePair<Border, Border>> _iconBlurHosts = new List<KeyValuePair<Border, Border>>();
        private readonly List<DuplicateCardInstance> _duplicateCards = new List<DuplicateCardInstance>();

        private sealed class DuplicateCardInstance
        {
            public string Key { get; set; }
            public string Type { get; set; }
            public FrameworkElement Host { get; set; }
            public Border BlurLayer { get; set; }
            public Border RimLayer { get; set; }
            public Border ResizeHandle { get; set; }
            public Action RefreshAction { get; set; }
            public List<KeyValuePair<Border, Border>> IconPairs { get; set; }
        }

        private string _taskFilter = "All";
        private bool _arrangeMode;
        private string _selectedWidgetKey;
        private bool _isExiting;
        private bool _isInitializing = true;
        private bool _suppressPopupEvents;

        // Drag / Resize state
        private FrameworkElement _draggingElement;
        private string _draggingKey;
        private Point _dragStartMouse;
        private double _dragStartX;
        private double _dragStartY;

        private FrameworkElement _resizingElement;
        private string _resizingKey;
        private Point _resizeStartMouse;
        private double _resizeStartW;
        private double _resizeStartH;

        private int _lastRunningCount;

        private static readonly Color PaperAccentColor = Color.FromRgb(228, 131, 105); // #E48369 for Paper mode
        private static readonly Color VividCoralColor = Color.FromRgb(255, 94, 58);    // #FF5E3A high-intensity coral for Pure & Refract
        private static readonly Color PaperBgColor = Color.FromRgb(245, 241, 234);     // #F5F1EA warm dot-grid paper
        private static readonly Color PaperCardColor = Color.FromRgb(255, 253, 250);   // #FFFDFA crisp warm white
        private static readonly Color PaperBorderColor = Color.FromRgb(226, 217, 204); // #E2D9CC hairline sand border

        private bool IsPaperTheme()
        {
            return _data != null && _data.Settings != null &&
                string.Equals(_data.Settings.GlassMode, "Paper", StringComparison.OrdinalIgnoreCase);
        }

        private Color ActiveCoralColor()
        {
            return IsPaperTheme() ? PaperAccentColor : VividCoralColor;
        }

        private SolidColorBrush PrimaryInkBrush(byte alpha)
        {
            Color c = ActiveCoralColor();
            byte a = IsPaperTheme() ? alpha : Math.Max(alpha, (byte)228);
            return MakeBrush(c.R, c.G, c.B, a);
        }

        private Brush CreatePaperDotGridBrush()
        {
            DrawingGroup group = new DrawingGroup();
            // Warm cream paper base
            group.Children.Add(new GeometryDrawing(
                new SolidColorBrush(PaperBgColor),
                null,
                new RectangleGeometry(new Rect(0, 0, 80, 80))));

            // Subtle planner dot grid (4x4 dots per tile)
            SolidColorBrush dotBrush = new SolidColorBrush(Color.FromRgb(208, 200, 187));
            for (int y = 10; y < 80; y += 20)
            {
                for (int x = 10; x < 80; x += 20)
                {
                    group.Children.Add(new GeometryDrawing(dotBrush, null, new EllipseGeometry(new Point(x, y), 1.15, 1.15)));
                }
            }

            // Ultra-faint dashed guide line like the uploaded notebook/planner screen
            System.Windows.Media.Pen guidePen = new System.Windows.Media.Pen(new SolidColorBrush(Color.FromArgb(65, 190, 180, 166)), 1.0);
            guidePen.DashStyle = new DashStyle(new double[] { 3, 4 }, 0);
            group.Children.Add(new GeometryDrawing(null, guidePen, new LineGeometry(new Point(40, 0), new Point(40, 80))));

            DrawingBrush brush = new DrawingBrush(group);
            brush.TileMode = TileMode.Tile;
            brush.Viewport = new Rect(0, 0, 80, 80);
            brush.ViewportUnits = BrushMappingMode.Absolute;
            brush.Freeze();
            return brush;
        }

        public MainWindow()
        {
            InitializeComponent();
            _data = DataStore.Load();
            if (string.IsNullOrEmpty(_data.Settings.GlassMode) ||
                (_data.Settings.GlassMode != "Refract" && _data.Settings.GlassMode != "Pure" && _data.Settings.GlassMode != "Paper"))
            {
                _data.Settings.GlassMode = "Refract";
            }

            // Cover primary screen with 100% transparent click-through canvas
            this.Left = 0;
            this.Top = 0;
            this.Width = SystemParameters.PrimaryScreenWidth;
            this.Height = SystemParameters.PrimaryScreenHeight;

            RegisterWidgetMaps();
        }

        private void RegisterWidgetMaps()
        {
            _widgetHosts["TopBar"] = TopPillHost;
            _widgetBlurLayers["TopBar"] = TopPillBlur;

            _widgetHosts["Clock"] = ClockWidgetHost;
            _widgetBlurLayers["Clock"] = ClockBlurBg;
            _widgetRimLayers["Clock"] = ClockSelectionRim;
            _widgetResizeHandles["Clock"] = ClockResizeHandle;

            _widgetHosts["Stats"] = StatsWidgetHost;
            _widgetBlurLayers["Stats"] = StatsBlurBg;
            _widgetRimLayers["Stats"] = StatsSelectionRim;
            _widgetResizeHandles["Stats"] = StatsResizeHandle;

            _widgetHosts["Running"] = RunningWidgetHost;
            _widgetBlurLayers["Running"] = RunningBlurBg;
            _widgetRimLayers["Running"] = RunningSelectionRim;
            _widgetResizeHandles["Running"] = RunningResizeHandle;

            _widgetHosts["Schedule"] = ScheduleWidgetHost;
            _widgetBlurLayers["Schedule"] = ScheduleBlurBg;
            _widgetRimLayers["Schedule"] = ScheduleSelectionRim;
            _widgetResizeHandles["Schedule"] = ScheduleResizeHandle;

            _widgetHosts["Tasks"] = TasksWidgetHost;
            _widgetBlurLayers["Tasks"] = TasksBlurBg;
            _widgetRimLayers["Tasks"] = TasksSelectionRim;
            _widgetResizeHandles["Tasks"] = TasksResizeHandle;

            _widgetHosts["Reminders"] = RemindersWidgetHost;
            _widgetBlurLayers["Reminders"] = RemindersBlurBg;
            _widgetRimLayers["Reminders"] = RemindersSelectionRim;
            _widgetResizeHandles["Reminders"] = RemindersResizeHandle;

            _widgetHosts["RecentApps"] = RecentAppsWidgetHost;
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            InitializeHotkeyHook();
            InitializeTrayIcon();

            EventStartBox.Text = DateTime.Now.AddHours(1).ToString("HH:00");
            EventEndBox.Text = DateTime.Now.AddHours(2).ToString("HH:00");
            ReminderTimeBox.Text = DateTime.Now.AddMinutes(30).ToString("HH:mm");

            this.MouseMove += Canvas_MouseMove;
            this.MouseLeftButtonUp += Canvas_MouseLeftButtonUp;

            ApplyPinMode(_data.Settings.PinMode);
            ApplyAllLayouts();
            AttachContextMenusToPrimaryCards();
            RestoreDuplicateCards();
            SyncPopupCheckboxes();
            ApplyLockVisual();
            ApplyVisualTheme();
            UpdateGlassModeButtons();
            UpdateFilterButtons();

            UpdateClock();
            RefreshRunningApps();
            RenderSchedule();
            RenderTasks();
            RenderReminders();
            RefreshRecentApps();
            UpdateStats();

            this.UpdateLayout();
            UpdateAllRefractions();

            _secondTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _secondTimer.Tick += SecondTimer_Tick;
            _secondTimer.Start();

            _dataTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            _dataTimer.Tick += DataTimer_Tick;
            _dataTimer.Start();

            _saveDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
            _saveDebounceTimer.Tick += SaveDebounceTimer_Tick;

            _isInitializing = false;
        }

        // ==========================================
        // DEFAULT & SAVED LAYOUTS (ALL 7 WIDGETS)
        // ==========================================

        private List<WidgetLayout> BuildDefaultLayouts()
        {
            double sw = SystemParameters.PrimaryScreenWidth;
            double sh = SystemParameters.PrimaryScreenHeight;
            double totalW = Math.Min(1080, sw - 60);
            double startX = Math.Max(20, (sw - totalW) * 0.5);
            double gap = 22;

            // Row heights balanced nicely above taskbar
            double topY = Math.Max(18, Math.Min(30, sh * 0.03));
            double row1Y = topY + 62;
            double row1H = Math.Max(175, Math.Min(200, sh * 0.23));
            double row2Y = row1Y + row1H + 22;
            double row2H = Math.Max(250, Math.Min(296, sh * 0.34));
            double row3Y = Math.Min(sh - 155, row2Y + row2H + 26);

            double clockW = Math.Round(totalW * 0.27);
            double statsW = Math.Round(totalW * 0.34);
            double runW = totalW - clockW - statsW - gap * 2;
            double midW = Math.Round((totalW - gap * 2) / 3.0);

            return new List<WidgetLayout>
            {
                new WidgetLayout { Key = "TopBar", X = Math.Round((sw - 710) * 0.5), Y = Math.Round(topY), Width = 0, Height = 0, IsVisible = true },
                new WidgetLayout { Key = "Clock", X = Math.Round(startX), Y = Math.Round(row1Y), Width = clockW, Height = row1H, IsVisible = true },
                new WidgetLayout { Key = "Stats", X = Math.Round(startX + clockW + gap), Y = Math.Round(row1Y), Width = statsW, Height = row1H, IsVisible = true },
                new WidgetLayout { Key = "Running", X = Math.Round(startX + clockW + statsW + gap * 2), Y = Math.Round(row1Y), Width = runW, Height = row1H, IsVisible = true },
                new WidgetLayout { Key = "Schedule", X = Math.Round(startX), Y = Math.Round(row2Y), Width = midW, Height = row2H, IsVisible = true },
                new WidgetLayout { Key = "Tasks", X = Math.Round(startX + midW + gap), Y = Math.Round(row2Y), Width = midW, Height = row2H, IsVisible = true },
                new WidgetLayout { Key = "Reminders", X = Math.Round(startX + (midW + gap) * 2), Y = Math.Round(row2Y), Width = totalW - (midW + gap) * 2, Height = row2H, IsVisible = true },
                new WidgetLayout { Key = "RecentApps", X = Math.Round((sw - 876) * 0.5), Y = Math.Round(row3Y), Width = 0, Height = 0, IsVisible = true }
            };
        }

        private WidgetLayout GetOrCreateLayout(string key)
        {
            if (_data.Settings.Layouts == null) _data.Settings.Layouts = new List<WidgetLayout>();
            WidgetLayout found = _data.Settings.Layouts.FirstOrDefault(l => string.Equals(l.Key, key, StringComparison.OrdinalIgnoreCase));
            if (found != null) return found;

            WidgetLayout def = BuildDefaultLayouts().FirstOrDefault(l => string.Equals(l.Key, key, StringComparison.OrdinalIgnoreCase));
            if (def == null)
            {
                def = new WidgetLayout { Key = key, X = 100, Y = 100, Width = 300, Height = 200, IsVisible = true };
            }
            _data.Settings.Layouts.Add(def);
            return def;
        }

        private void ApplyAllLayouts()
        {
            double sw = SystemParameters.PrimaryScreenWidth;
            double sh = SystemParameters.PrimaryScreenHeight;

            foreach (KeyValuePair<string, FrameworkElement> kv in _widgetHosts)
            {
                WidgetLayout l = GetOrCreateLayout(kv.Key);
                FrameworkElement el = kv.Value;

                double clampedX = Math.Max(0, Math.Min(sw - 80, l.X));
                double clampedY = Math.Max(0, Math.Min(sh - 60, l.Y));
                Canvas.SetLeft(el, clampedX);
                Canvas.SetTop(el, clampedY);

                if (kv.Key != "TopBar" && kv.Key != "RecentApps")
                {
                    if (l.Width >= 190) el.Width = l.Width;
                    if (l.Height >= 130) el.Height = l.Height;
                }
                el.Visibility = (kv.Key == "TopBar" || l.IsVisible) ? Visibility.Visible : Visibility.Collapsed;
            }
            UpdateSelectionVisuals();
        }

        private void ResetLayoutBtn_Click(object sender, RoutedEventArgs e)
        {
            ClearDuplicateCards(false);
            _data.Settings.Layouts = BuildDefaultLayouts();
            ApplyAllLayouts();
            SyncPopupCheckboxes();
            this.UpdateLayout();
            UpdateAllRefractions();
            DataStore.Save(_data);
        }

        private void RemoveCopiesBtn_Click(object sender, RoutedEventArgs e)
        {
            ClearDuplicateCards(true);
            WidgetsPopup.IsOpen = false;
        }

        private void DuplicateFromPopupBtn_Click(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            if (btn == null || btn.Tag == null) return;
            DuplicateWidget(btn.Tag.ToString());
        }

        public void BringDashboardToFront()
        {
            ShowDashboard();
        }

        private void SyncPopupCheckboxes()
        {
            _suppressPopupEvents = true;
            ChkClock.IsChecked = GetOrCreateLayout("Clock").IsVisible;
            ChkStats.IsChecked = GetOrCreateLayout("Stats").IsVisible;
            ChkRunning.IsChecked = GetOrCreateLayout("Running").IsVisible;
            ChkSchedule.IsChecked = GetOrCreateLayout("Schedule").IsVisible;
            ChkTasks.IsChecked = GetOrCreateLayout("Tasks").IsVisible;
            ChkReminders.IsChecked = GetOrCreateLayout("Reminders").IsVisible;
            ChkRecentApps.IsChecked = GetOrCreateLayout("RecentApps").IsVisible;
            ChkSnapGrid.IsChecked = _data.Settings.SnapToGrid;
            _suppressPopupEvents = false;
        }

        private void WidgetVisibilityCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressPopupEvents) return;
            CheckBox chk = sender as CheckBox;
            if (chk == null || chk.Tag == null) return;
            string key = chk.Tag.ToString();
            WidgetLayout l = GetOrCreateLayout(key);
            l.IsVisible = chk.IsChecked == true;

            FrameworkElement host;
            if (_widgetHosts.TryGetValue(key, out host))
            {
                host.Visibility = l.IsVisible ? Visibility.Visible : Visibility.Collapsed;
            }
            this.UpdateLayout();
            UpdateAllRefractions();
            SaveSettingsDebounced();
        }

        private void SnapGridCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressPopupEvents) return;
            _data.Settings.SnapToGrid = ChkSnapGrid.IsChecked == true;
            SaveSettingsDebounced();
        }

        // ==========================================
        // SELECT, DRAG & RESIZE ANY WIDGET FREELY
        // ==========================================

        private void WidgetHost_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            FrameworkElement host = sender as FrameworkElement;
            if (host == null || host.Tag == null) return;
            if (e.OriginalSource is DependencyObject && IsInteractiveParent((DependencyObject)e.OriginalSource))
                return;

            string key = host.Tag.ToString();
            _selectedWidgetKey = key;
            UpdateSelectionVisuals();

            if (_data.Settings.IsLocked) return;

            _draggingElement = host;
            _draggingKey = key;
            _dragStartMouse = e.GetPosition(DesktopCanvas);
            _dragStartX = Canvas.GetLeft(host);
            _dragStartY = Canvas.GetTop(host);
            if (double.IsNaN(_dragStartX)) _dragStartX = 0;
            if (double.IsNaN(_dragStartY)) _dragStartY = 0;

            host.CaptureMouse();
            e.Handled = true;
        }

        private void ResizeHandle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_data.Settings.IsLocked) return;
            Border handle = sender as Border;
            if (handle == null || handle.Tag == null) return;
            string key = handle.Tag.ToString();
            FrameworkElement host;
            if (!_widgetHosts.TryGetValue(key, out host)) return;

            _selectedWidgetKey = key;
            _resizingElement = host;
            _resizingKey = key;
            _resizeStartMouse = e.GetPosition(DesktopCanvas);
            _resizeStartW = host.ActualWidth;
            _resizeStartH = host.ActualHeight;
            this.CaptureMouse();
            UpdateSelectionVisuals();
            e.Handled = true;
        }

        private void Canvas_MouseMove(object sender, MouseEventArgs e)
        {
            if (_resizingElement != null)
            {
                Point p = e.GetPosition(DesktopCanvas);
                double nw = Math.Max(220, _resizeStartW + (p.X - _resizeStartMouse.X));
                double nh = Math.Max(150, _resizeStartH + (p.Y - _resizeStartMouse.Y));
                if (_data.Settings.SnapToGrid)
                {
                    nw = Math.Round(nw / 12.0) * 12.0;
                    nh = Math.Round(nh / 12.0) * 12.0;
                }
                _resizingElement.Width = nw;
                _resizingElement.Height = nh;
                WidgetLayout l = GetOrCreateLayout(_resizingKey);
                l.Width = nw;
                l.Height = nh;
                UpdateSingleRefraction(_resizingKey);
                return;
            }

            if (_draggingElement != null)
            {
                Point p = e.GetPosition(DesktopCanvas);
                double nx = _dragStartX + (p.X - _dragStartMouse.X);
                double ny = _dragStartY + (p.Y - _dragStartMouse.Y);
                if (_data.Settings.SnapToGrid)
                {
                    nx = Math.Round(nx / 12.0) * 12.0;
                    ny = Math.Round(ny / 12.0) * 12.0;
                }

                double maxX = Math.Max(0, SystemParameters.PrimaryScreenWidth - _draggingElement.ActualWidth);
                double maxY = Math.Max(0, SystemParameters.PrimaryScreenHeight - _draggingElement.ActualHeight);
                nx = Math.Max(0, Math.Min(maxX, nx));
                ny = Math.Max(0, Math.Min(maxY, ny));

                Canvas.SetLeft(_draggingElement, nx);
                Canvas.SetTop(_draggingElement, ny);

                WidgetLayout l = GetOrCreateLayout(_draggingKey);
                l.X = nx;
                l.Y = ny;

                if (_draggingKey == "RecentApps") UpdateIconRefractions();
                else if (_draggingKey != null && _draggingKey.StartsWith("RecentApps_copy_", StringComparison.OrdinalIgnoreCase))
                {
                    DuplicateCardInstance d = _duplicateCards.FirstOrDefault(x => x.Key == _draggingKey);
                    if (d != null) UpdateIconPairsRefraction(d.IconPairs);
                }
                else UpdateSingleRefraction(_draggingKey);
            }
        }

        private void Canvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            bool changed = false;
            if (_draggingElement != null)
            {
                _draggingElement.ReleaseMouseCapture();
                _draggingElement = null;
                _draggingKey = null;
                changed = true;
            }
            if (_resizingElement != null)
            {
                this.ReleaseMouseCapture();
                _resizingElement = null;
                _resizingKey = null;
                changed = true;
            }
            if (changed) SaveSettingsDebounced();
        }

        private void UpdateSelectionVisuals()
        {
            Brush defaultRim = (Brush)Application.Current.Resources["WidgetRimBrush"];
            Brush selectedRim = MakeBrush(255, 255, 255, 255);

            foreach (KeyValuePair<string, Border> kv in _widgetRimLayers)
            {
                bool active = _arrangeMode || string.Equals(kv.Key, _selectedWidgetKey, StringComparison.OrdinalIgnoreCase);
                bool showRing = _arrangeMode && string.Equals(kv.Key, _selectedWidgetKey, StringComparison.OrdinalIgnoreCase);
                kv.Value.BorderBrush = showRing ? selectedRim : defaultRim;
                kv.Value.BorderThickness = showRing ? new Thickness(2.2) : new Thickness(1.35);

                Border handle;
                if (_widgetResizeHandles.TryGetValue(kv.Key, out handle))
                {
                    handle.Visibility = (_arrangeMode && !_data.Settings.IsLocked) ? Visibility.Visible : Visibility.Collapsed;
                }
                if (_arrangeMode && !active)
                {
                    kv.Value.BorderBrush = MakeBrush(255, 255, 255, 195);
                }
            }

            RecentAppsWidgetHost.BorderBrush = (_arrangeMode && _selectedWidgetKey == "RecentApps")
                ? MakeBrush(255, 255, 255, 210)
                : (_arrangeMode ? MakeBrush(255, 255, 255, 95) : Brushes.Transparent);
            RecentAppsWidgetHost.BorderThickness = _arrangeMode ? new Thickness(1.2) : new Thickness(0);
            SetSegmentActive(ArrangeToggleBtn, _arrangeMode);
        }

        private static bool IsInteractiveParent(DependencyObject source)
        {
            DependencyObject current = source;
            while (current != null)
            {
                if (current is Button || current is TextBox || current is CheckBox ||
                    current is System.Windows.Controls.Primitives.ScrollBar)
                    return true;
                // Allow app icon tiles to handle their own click
                Border bd = current as Border;
                if (bd != null && bd.Tag as string == "AppTile") return true;
                // Resize handles handle their own drag
                if (bd != null && bd.Cursor == Cursors.SizeNWSE) return true;
                current = VisualTreeHelper.GetParent(current);
            }
            return false;
        }

        // ==========================================
        // REAL-TIME PER-WIDGET WALLPAPER REFRACTION
        // ==========================================

        private void UpdateAllRefractions()
        {
            foreach (string key in _widgetBlurLayers.Keys)
            {
                UpdateSingleRefraction(key);
            }
            UpdateIconRefractions();
        }

        private void UpdateSingleRefraction(string key)
        {
            Border blurLayer;
            FrameworkElement host;
            if (!_widgetBlurLayers.TryGetValue(key, out blurLayer)) return;
            if (!_widgetHosts.TryGetValue(key, out host)) return;
            ApplyElementRefraction(blurLayer, host, MakeBrush(255, 255, 255, key == "TopBar" ? (byte)22 : (byte)18));
        }

        private void UpdateIconRefractions()
        {
            foreach (KeyValuePair<Border, Border> pair in _iconBlurHosts)
            {
                ApplyElementRefraction(pair.Value, pair.Key, MakeBrush(255, 255, 255, 22));
            }
            foreach (DuplicateCardInstance dup in _duplicateCards)
            {
                if (dup.Type == "RecentApps") UpdateIconPairsRefraction(dup.IconPairs);
            }
        }

        private void ApplyElementRefraction(Border blurLayer, FrameworkElement host, Brush pureFallback)
        {
            if (blurLayer == null || host == null) return;
            if (IsPaperTheme())
            {
                blurLayer.Background = new SolidColorBrush(PaperCardColor);
                return;
            }
            bool useRefract = string.Equals(_data.Settings.GlassMode, "Refract", StringComparison.OrdinalIgnoreCase);
            if (!useRefract)
            {
                blurLayer.Background = pureFallback;
                return;
            }
            if (host.Visibility != Visibility.Visible || host.ActualWidth <= 1 || host.ActualHeight <= 1) return;

            try
            {
                double sw = SystemParameters.PrimaryScreenWidth;
                double sh = SystemParameters.PrimaryScreenHeight;
                Point pos = host.TranslatePoint(new Point(0, 0), DesktopCanvas);
                ImageBrush brush = WallpaperBlurService.CreateWidgetBrush(pos.X, pos.Y, host.ActualWidth, host.ActualHeight, sw, sh);
                blurLayer.Background = brush != null ? (Brush)brush : pureFallback;
            }
            catch
            {
                blurLayer.Background = pureFallback;
            }
        }

        // ==========================================
        // TRAY, HOTKEY & TOP BAR CONTROLS
        // ==========================================

        private void InitializeHotkeyHook()
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            _hwndSource = HwndSource.FromHwnd(hwnd);
            if (_hwndSource != null)
            {
                _hwndSource.AddHook(WndProc);
                WindowGlass.RegisterHotKey(hwnd, WindowGlass.HOTKEY_ID, WindowGlass.MOD_CONTROL | WindowGlass.MOD_ALT, WindowGlass.VK_L);
            }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WindowGlass.WM_HOTKEY && wParam.ToInt32() == WindowGlass.HOTKEY_ID)
            {
                ToggleVisibility();
                handled = true;
            }
            return IntPtr.Zero;
        }

        private void InitializeTrayIcon()
        {
            _trayIcon = new System.Windows.Forms.NotifyIcon();
            _trayIcon.Text = "Lumora — Clear Liquid Glass";
            _trayIcon.Icon = CreateTrayIcon();
            _trayIcon.Visible = true;
            _trayIcon.DoubleClick += delegate { ShowDashboard(); };

            System.Windows.Forms.ContextMenu menu = new System.Windows.Forms.ContextMenu();
            menu.MenuItems.Add("Show / Hide (Ctrl+Alt+L)", delegate { ToggleVisibility(); });
            menu.MenuItems.Add("-");
            menu.MenuItems.Add("Glass: Refract (iPhone Blur)", delegate { SetGlassMode("Refract"); });
            menu.MenuItems.Add("Glass: Pure (Crystal Clear)", delegate { SetGlassMode("Pure"); });
            menu.MenuItems.Add("Theme: Paper (#E48369)", delegate { SetGlassMode("Paper"); });
            menu.MenuItems.Add("Reset Widget Positions", delegate { ResetLayoutBtn_Click(null, null); });
            menu.MenuItems.Add("Refresh Wallpaper & Apps", delegate { WallpaperBlurService.Invalidate(); UpdateAllRefractions(); RefreshRunningApps(); RefreshRecentApps(); });
            menu.MenuItems.Add("-");
            menu.MenuItems.Add("Pin to Desktop Layer", delegate { ApplyPinMode("Desktop"); SaveSettingsDebounced(); });
            menu.MenuItems.Add("Float Normally", delegate { ApplyPinMode("Normal"); SaveSettingsDebounced(); });
            menu.MenuItems.Add("Always on Top", delegate { ApplyPinMode("Top"); SaveSettingsDebounced(); });
            menu.MenuItems.Add("-");
            menu.MenuItems.Add("Open Data Folder", delegate { try { Process.Start("explorer.exe", DataStore.GetDataDirectory()); } catch { } });
            menu.MenuItems.Add("Exit Lumora", delegate { ExitApplication(); });
            _trayIcon.ContextMenu = menu;
        }

        private Icon CreateTrayIcon()
        {
            try
            {
                using (Bitmap bmp = new Bitmap(32, 32))
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    using (System.Drawing.Drawing2D.LinearGradientBrush bg = new System.Drawing.Drawing2D.LinearGradientBrush(
                        new System.Drawing.Rectangle(0, 0, 32, 32),
                        System.Drawing.Color.FromArgb(255, 86, 198, 255),
                        System.Drawing.Color.FromArgb(255, 68, 128, 238),
                        45f))
                    {
                        g.FillEllipse(bg, 2, 2, 28, 28);
                    }
                    using (System.Drawing.Pen ring = new System.Drawing.Pen(System.Drawing.Color.White, 2.4f))
                    {
                        g.DrawEllipse(ring, 9, 9, 14, 14);
                    }
                    return System.Drawing.Icon.FromHandle(bmp.GetHicon());
                }
            }
            catch { return SystemIcons.Application; }
        }

        private void ToggleVisibility()
        {
            if (this.Visibility == Visibility.Visible && this.WindowState != WindowState.Minimized) this.Hide();
            else ShowDashboard();
        }

        private void ShowDashboard()
        {
            this.Show();
            if (this.WindowState == WindowState.Minimized) this.WindowState = WindowState.Normal;
            if (string.Equals(_data.Settings.PinMode, "Desktop", StringComparison.OrdinalIgnoreCase))
                WindowGlass.SetPinMode(this, "Desktop");
            else
            {
                WindowGlass.BringToFront(this);
                this.Activate();
            }
            UpdateAllRefractions();
        }

        private void ExitApplication()
        {
            _isExiting = true;
            DataStore.Save(_data);
            if (_trayIcon != null) { _trayIcon.Visible = false; _trayIcon.Dispose(); _trayIcon = null; }
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero) WindowGlass.UnregisterHotKey(hwnd, WindowGlass.HOTKEY_ID);
            Application.Current.Shutdown();
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (!_isExiting) { e.Cancel = true; this.Hide(); }
        }

        private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (!_isInitializing) UpdateAllRefractions();
        }

        private void SetGlassMode(string mode)
        {
            _data.Settings.GlassMode = mode;
            ApplyVisualTheme();
            UpdateGlassModeButtons();
            UpdateFilterButtons();
            ApplyPinMode(_data.Settings.PinMode);
            UpdateAllRefractions();
            RefreshRunningApps();
            RenderSchedule();
            RenderTasks();
            RenderReminders();
            RefreshRecentApps();
            UpdateStats();
            RefreshAllDuplicates();
            UpdateSelectionVisuals();
            SaveSettingsDebounced();
        }

        private void ApplyVisualTheme()
        {
            bool paper = IsPaperTheme();
            ResourceDictionary res = Application.Current.Resources;

            if (paper)
            {
                // Keep the whole desktop background 100% transparent — apply Paper styling only to cards & icons
                DesktopCanvas.Background = Brushes.Transparent;

                SolidColorBrush accent = new SolidColorBrush(PaperAccentColor);
                SolidColorBrush accentSoft = MakeBrush(PaperAccentColor.R, PaperAccentColor.G, PaperAccentColor.B, 210);
                SolidColorBrush accentMuted = MakeBrush(PaperAccentColor.R, PaperAccentColor.G, PaperAccentColor.B, 165);
                SolidColorBrush paperBorder = new SolidColorBrush(PaperBorderColor);

                res["TextPrimaryBrush"] = accent;
                res["TextSecondaryBrush"] = accentSoft;
                res["TextMutedBrush"] = accentMuted;
                res["AccentBrush"] = accent;
                res["DividerBrush"] = MakeBrush(PaperAccentColor.R, PaperAccentColor.G, PaperAccentColor.B, 46);
                res["GlassFillBrush"] = MakeBrush(PaperAccentColor.R, PaperAccentColor.G, PaperAccentColor.B, 18);
                res["GlassHoverBrush"] = MakeBrush(PaperAccentColor.R, PaperAccentColor.G, PaperAccentColor.B, 38);
                res["GlassInputBrush"] = MakeBrush(245, 241, 234, 210);
                res["WidgetRimBrush"] = paperBorder;
                res["PillRimBrush"] = paperBorder;
                res["IconRimBrush"] = paperBorder;
                res["WidgetGlassOverlayBrush"] = Brushes.Transparent;
                res["IconGlassOverlayBrush"] = new SolidColorBrush(PaperCardColor);
                res["WidgetInnerLipBrush"] = Brushes.Transparent;

                ApplyTypographyTheme(DesktopCanvas, true);
                ApplyTypographyTheme(WidgetsPopup.Child, true);
                ApplyTypographyTheme(AddEventPanel, true);
                ApplyTypographyTheme(AddReminderPanel, true);
            }
            else
            {
                DesktopCanvas.Background = Brushes.Transparent;

                SolidColorBrush accent = new SolidColorBrush(VividCoralColor);
                SolidColorBrush accentSoft = MakeBrush(VividCoralColor.R, VividCoralColor.G, VividCoralColor.B, 244);
                SolidColorBrush accentMuted = MakeBrush(VividCoralColor.R, VividCoralColor.G, VividCoralColor.B, 220);

                res["TextPrimaryBrush"] = accent;
                res["TextSecondaryBrush"] = accentSoft;
                res["TextMutedBrush"] = accentMuted;
                res["AccentBrush"] = accent;
                res["DividerBrush"] = MakeBrush(255, 255, 255, 68);
                res["GlassFillBrush"] = MakeBrush(255, 255, 255, 34);
                res["GlassHoverBrush"] = MakeBrush(255, 255, 255, 68);
                res["GlassInputBrush"] = MakeBrush(16, 12, 10, 48);

                LinearGradientBrush wRim = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
                wRim.GradientStops.Add(new GradientStop(Color.FromArgb(235, 255, 255, 255), 0.0));
                wRim.GradientStops.Add(new GradientStop(Color.FromArgb(86, 255, 255, 255), 0.24));
                wRim.GradientStops.Add(new GradientStop(Color.FromArgb(34, 255, 255, 255), 0.52));
                wRim.GradientStops.Add(new GradientStop(Color.FromArgb(82, 226, 241, 255), 0.80));
                wRim.GradientStops.Add(new GradientStop(Color.FromArgb(186, 255, 255, 255), 1.0));
                res["WidgetRimBrush"] = wRim;

                LinearGradientBrush pRim = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
                pRim.GradientStops.Add(new GradientStop(Color.FromArgb(204, 255, 255, 255), 0.0));
                pRim.GradientStops.Add(new GradientStop(Color.FromArgb(64, 255, 255, 255), 0.5));
                pRim.GradientStops.Add(new GradientStop(Color.FromArgb(136, 255, 255, 255), 1.0));
                res["PillRimBrush"] = pRim;
                res["IconRimBrush"] = wRim;

                LinearGradientBrush wOv = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0.8, 1) };
                wOv.GradientStops.Add(new GradientStop(Color.FromArgb(42, 255, 255, 255), 0.0));
                wOv.GradientStops.Add(new GradientStop(Color.FromArgb(24, 14, 10, 12), 0.34));
                wOv.GradientStops.Add(new GradientStop(Color.FromArgb(36, 10, 10, 16), 0.74));
                wOv.GradientStops.Add(new GradientStop(Color.FromArgb(30, 255, 255, 255), 1.0));
                res["WidgetGlassOverlayBrush"] = wOv;

                LinearGradientBrush iOv = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
                iOv.GradientStops.Add(new GradientStop(Color.FromArgb(46, 255, 255, 255), 0.0));
                iOv.GradientStops.Add(new GradientStop(Color.FromArgb(13, 8, 18, 32), 0.50));
                iOv.GradientStops.Add(new GradientStop(Color.FromArgb(32, 255, 255, 255), 1.0));
                res["IconGlassOverlayBrush"] = iOv;

                LinearGradientBrush lip = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
                lip.GradientStops.Add(new GradientStop(Color.FromArgb(92, 255, 255, 255), 0.0));
                lip.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.32));
                lip.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.72));
                lip.GradientStops.Add(new GradientStop(Color.FromArgb(52, 255, 255, 255), 1.0));
                res["WidgetInnerLipBrush"] = lip;

                ApplyTypographyTheme(DesktopCanvas, false);
                ApplyTypographyTheme(WidgetsPopup.Child, false);
                ApplyTypographyTheme(AddEventPanel, false);
                ApplyTypographyTheme(AddReminderPanel, false);
            }

            // Update stats ring & bars cleanly (high-intensity vivid coral on Pure/Refract, #E48369 on Paper)
            Color activeInk = ActiveCoralColor();
            StatsRingPath.Stroke = new SolidColorBrush(activeInk);
            StatTasksBar.Background = new SolidColorBrush(activeInk);
            StatScheduleBar.Background = MakeBrush(activeInk.R, activeInk.G, activeInk.B, paper ? (byte)200 : (byte)242);
            StatFocusBar.Background = MakeBrush(activeInk.R, activeInk.G, activeInk.B, paper ? (byte)160 : (byte)222);

            // Popup surface
            Border popBorder = WidgetsPopup.Child as Border;
            if (popBorder != null)
            {
                popBorder.Background = paper ? new SolidColorBrush(PaperCardColor) : MakeBrush(255, 253, 250, 232);
                popBorder.BorderBrush = paper ? new SolidColorBrush(PaperBorderColor) : MakeBrush(255, 255, 255, 180);
            }
        }

        private static readonly System.Windows.Media.Effects.DropShadowEffect PaperCaptionHalo =
            new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 6,
                ShadowDepth = 0,
                Opacity = 0.92,
                Color = Colors.White
            };

        private static readonly System.Windows.Media.Effects.DropShadowEffect GlassCoralShadow =
            new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 5,
                ShadowDepth = 1,
                Direction = 270,
                Opacity = 0.62,
                Color = Color.FromRgb(18, 7, 4)
            };

        private void ApplyTypographyTheme(DependencyObject root, bool paper)
        {
            if (root == null) return;
            Color c = paper ? PaperAccentColor : VividCoralColor;
            Brush ink = new SolidColorBrush(c);
            System.Windows.Media.Effects.Effect textShadow = paper ? null : GlassCoralShadow;
            Style captionStyle = (Style)Application.Current.Resources["WidgetCaptionStyle"];

            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                TextBlock tb = child as TextBlock;
                if (tb != null)
                {
                    tb.Foreground = ink;
                    if (paper)
                    {
                        tb.Effect = (tb.Style == captionStyle) ? (System.Windows.Media.Effects.Effect)PaperCaptionHalo : null;
                    }
                    else
                    {
                        tb.Effect = textShadow;
                    }
                }
                else
                {
                    Button btn = child as Button;
                    if (btn != null) btn.Foreground = ink;
                    CheckBox chk = child as CheckBox;
                    if (chk != null) chk.Foreground = ink;
                    TextBox tbx = child as TextBox;
                    if (tbx != null) { tbx.Foreground = ink; tbx.CaretBrush = ink; }
                    Ellipse el = child as Ellipse;
                    if (el != null && el.Stroke != null && el.Width > 30) el.Stroke = MakeBrush(c.R, c.G, c.B, paper ? (byte)64 : (byte)86);
                    else if (el != null && el.Fill != null && el.Width <= 8)
                    {
                        el.Fill = (!paper && el.Margin.Right >= 6 && el.Width == 7) ? MakeBrush(167, 243, 208, 255) : ink;
                    }
                }
                ApplyTypographyTheme(child, paper);
            }
        }

        private void UpdateGlassModeButtons()
        {
            string mode = _data.Settings.GlassMode ?? "Refract";
            SetSegmentActive(GlassRefractBtn, string.Equals(mode, "Refract", StringComparison.OrdinalIgnoreCase));
            SetSegmentActive(GlassPureBtn, string.Equals(mode, "Pure", StringComparison.OrdinalIgnoreCase));
            SetSegmentActive(GlassPaperBtn, string.Equals(mode, "Paper", StringComparison.OrdinalIgnoreCase));
        }

        private void GlassPaperBtn_Click(object sender, RoutedEventArgs e) { SetGlassMode("Paper"); }

        private void ApplyPinMode(string mode)
        {
            _data.Settings.PinMode = mode;
            WindowGlass.SetPinMode(this, mode);
            SetSegmentActive(PinDesktopBtn, string.Equals(mode, "Desktop", StringComparison.OrdinalIgnoreCase));
            SetSegmentActive(PinNormalBtn, string.Equals(mode, "Normal", StringComparison.OrdinalIgnoreCase));
            SetSegmentActive(PinTopBtn, string.Equals(mode, "Top", StringComparison.OrdinalIgnoreCase));
        }

        private void SetSegmentActive(Button btn, bool active)
        {
            Color c = ActiveCoralColor();
            if (active)
            {
                btn.Background = MakeBrush(c.R, c.G, c.B, IsPaperTheme() ? (byte)34 : (byte)64);
                btn.BorderBrush = MakeBrush(c.R, c.G, c.B, IsPaperTheme() ? (byte)165 : (byte)220);
                btn.Foreground = new SolidColorBrush(c);
                btn.BorderThickness = new Thickness(0.9);
                btn.Opacity = 1.0;
            }
            else
            {
                btn.Background = Brushes.Transparent;
                btn.Foreground = MakeBrush(c.R, c.G, c.B, IsPaperTheme() ? (byte)224 : (byte)245);
                btn.BorderThickness = new Thickness(0);
                btn.Opacity = 0.88;
            }
        }

        private void ApplyLockVisual()
        {
            LockToggleBtn.Content = _data.Settings.IsLocked ? "\uE72E" : "\uE785";
            LockToggleBtn.Opacity = _data.Settings.IsLocked ? 1.0 : 0.85;
            if (_data.Settings.IsLocked && _arrangeMode)
            {
                _arrangeMode = false;
                UpdateSelectionVisuals();
            }
        }

        private void GlassRefractBtn_Click(object sender, RoutedEventArgs e) { SetGlassMode("Refract"); }
        private void GlassPureBtn_Click(object sender, RoutedEventArgs e) { SetGlassMode("Pure"); }
        private void WidgetsPickerBtn_Click(object sender, RoutedEventArgs e) { WidgetsPopup.IsOpen = !WidgetsPopup.IsOpen; }
        private void ArrangeToggleBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_data.Settings.IsLocked)
            {
                _data.Settings.IsLocked = false;
                ApplyLockVisual();
            }
            _arrangeMode = !_arrangeMode;
            UpdateSelectionVisuals();
        }
        private void PinDesktopBtn_Click(object sender, RoutedEventArgs e) { ApplyPinMode("Desktop"); SaveSettingsDebounced(); }
        private void PinNormalBtn_Click(object sender, RoutedEventArgs e) { ApplyPinMode("Normal"); SaveSettingsDebounced(); }
        private void PinTopBtn_Click(object sender, RoutedEventArgs e) { ApplyPinMode("Top"); SaveSettingsDebounced(); }
        private void LockToggleBtn_Click(object sender, RoutedEventArgs e) { _data.Settings.IsLocked = !_data.Settings.IsLocked; ApplyLockVisual(); SaveSettingsDebounced(); }
        private void RefreshAllBtn_Click(object sender, RoutedEventArgs e) { WallpaperBlurService.Invalidate(); UpdateAllRefractions(); RefreshRunningApps(); RefreshRecentApps(); UpdateStats(); }
        private void TrayBtn_Click(object sender, RoutedEventArgs e) { this.Hide(); }
        private void CloseBtn_Click(object sender, RoutedEventArgs e) { this.Hide(); }

        // ==========================================
        // TIMERS & CLOCK
        // ==========================================

        private void SecondTimer_Tick(object sender, EventArgs e)
        {
            UpdateClock();
            foreach (DuplicateCardInstance dup in _duplicateCards)
            {
                if (dup.Type == "Clock" && dup.RefreshAction != null) dup.RefreshAction();
            }
        }

        private void DataTimer_Tick(object sender, EventArgs e)
        {
            RefreshRunningApps();
            RefreshRecentApps();
            RenderSchedule();
            CheckAndRenderReminders();
            UpdateStats();
            RefreshAllDuplicates();
        }

        private void SaveDebounceTimer_Tick(object sender, EventArgs e)
        {
            _saveDebounceTimer.Stop();
            DataStore.Save(_data);
        }

        private void SaveSettingsDebounced()
        {
            if (_saveDebounceTimer == null) return;
            _saveDebounceTimer.Stop();
            _saveDebounceTimer.Start();
        }

        private void UpdateClock()
        {
            DateTime now = DateTime.Now;
            ClockText.Text = now.ToString("h:mm");
            ClockSecondsText.Text = now.ToString("ss");
            ClockAmPmText.Text = now.ToString("tt").ToUpperInvariant();
            DateSubtitleText.Text = now.ToString("dddd, MMM d, yyyy");
            TopBarStatusText.Text = string.Format("Lumora  •  {0}", now.ToString("h:mm tt"));

            string user = Environment.UserName;
            if (!string.IsNullOrEmpty(user) && user.Length > 1)
            {
                user = char.ToUpperInvariant(user[0]) + user.Substring(1).ToLowerInvariant();
                if (user.Contains(" ")) user = user.Split(' ')[0];
            }
            string period = now.Hour < 12 ? "Good morning" : (now.Hour < 17 ? "Good afternoon" : "Good evening");
            GreetingText.Text = string.Format("{0}, {1}", period, user);
        }

        // ==========================================
        // 2. TODAY'S PRODUCTIVITY STATISTICS
        // ==========================================

        private void UpdateStats()
        {
            int totalTasks = _data.Tasks.Count;
            int doneTasks = _data.Tasks.Count(t => t.IsCompleted);
            double taskRatio = totalTasks == 0 ? 1.0 : (double)doneTasks / totalTasks;

            TimeSpan now = DateTime.Now.TimeOfDay;
            int totalEvents = _data.Schedule.Count;
            int passedEvents = _data.Schedule.Count(s => s.ParsedEnd <= now);
            double schedRatio = totalEvents == 0 ? 0.5 : (double)passedEvents / totalEvents;

            double focusHours = _data.Schedule
                .Where(s => string.Equals(s.Category, "Focus", StringComparison.OrdinalIgnoreCase))
                .Sum(s => Math.Max(0, (s.ParsedEnd - s.ParsedStart).TotalHours));
            if (focusHours <= 0) focusHours = Math.Min(4.0, totalEvents * 0.5);
            double focusRatio = Math.Min(1.0, focusHours / 4.0);

            double score = (taskRatio * 0.60 + schedRatio * 0.40) * 100.0;
            int scorePct = (int)Math.Round(score);

            StatsScoreText.Text = string.Format("{0}%", scorePct);
            StatTasksValue.Text = string.Format("{0} / {1}", doneTasks, totalTasks);
            StatScheduleValue.Text = string.Format("{0} / {1}", passedEvents, totalEvents);
            StatFocusValue.Text = string.Format("{0:0.0}h • {1} open", focusHours, _lastRunningCount);

            double barMax = Math.Max(80, StatsWidgetHost.Width - 170);
            if (double.IsNaN(barMax) || barMax < 80) barMax = 180;
            StatTasksBar.Width = Math.Max(6, barMax * taskRatio);
            StatScheduleBar.Width = Math.Max(6, barMax * schedRatio);
            StatFocusBar.Width = Math.Max(6, barMax * focusRatio);

            DrawArc(StatsRingPath, 48, 48, 44.5, score / 100.0);
        }

        private static void DrawArc(Path target, double cx, double cy, double radius, double ratio)
        {
            if (ratio <= 0.001) { target.Data = null; return; }
            double angle = ratio >= 0.999 ? 359.9 : ratio * 360.0;
            double rad = (angle - 90.0) * Math.PI / 180.0;
            Point start = new Point(cx, cy - radius);
            Point end = new Point(cx + radius * Math.Cos(rad), cy + radius * Math.Sin(rad));
            PathFigure fig = new PathFigure { StartPoint = start };
            fig.Segments.Add(new ArcSegment
            {
                Point = end,
                Size = new System.Windows.Size(radius, radius),
                IsLargeArc = angle > 180.0,
                SweepDirection = SweepDirection.Clockwise
            });
            PathGeometry geom = new PathGeometry();
            geom.Figures.Add(fig);
            target.Data = geom;
        }

        // ==========================================
        // 3. CURRENTLY RUNNING APPLICATIONS
        // ==========================================

        private void RefreshRunningApps()
        {
            RunningAppsPanel.Children.Clear();
            List<RecentAppEntry> running = RecentAppsService.GetCurrentlyRunningApps(8);
            _lastRunningCount = running.Count;
            RunningCountText.Text = running.Count == 1 ? "1 open" : string.Format("{0} open", running.Count);

            if (running.Count == 0)
            {
                RunningAppsPanel.Children.Add(CreateEmptyMessage("No active windows"));
                return;
            }

            foreach (RecentAppEntry app in running)
            {
                RecentAppEntry captured = app;
                Border row = new Border
                {
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(7, 5, 7, 5),
                    Margin = new Thickness(0, 0, 0, 4),
                    Background = Brushes.Transparent,
                    Cursor = Cursors.Hand,
                    Tag = "AppTile",
                    ToolTip = "Click to switch to " + app.Name + "\n" + app.WindowTitle
                };
                row.MouseEnter += delegate { row.Background = MakeBrush(255, 255, 255, 36); };
                row.MouseLeave += delegate { row.Background = Brushes.Transparent; };
                row.MouseLeftButtonUp += delegate { WindowGlass.FocusAppWindow(captured.WindowHandle); };

                Grid g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                Border iconBox = new Border
                {
                    Width = 26,
                    Height = 26,
                    CornerRadius = new CornerRadius(8),
                    Background = MakeBrush(255, 255, 255, 26),
                    BorderBrush = MakeBrush(255, 255, 255, 80),
                    BorderThickness = new Thickness(0.7),
                    Margin = new Thickness(0, 0, 9, 0)
                };
                if (app.Icon != null)
                {
                    System.Windows.Controls.Image img = new System.Windows.Controls.Image
                    {
                        Source = app.Icon,
                        Width = 16,
                        Height = 16,
                        Stretch = Stretch.Uniform
                    };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    iconBox.Child = img;
                }
                else
                {
                    iconBox.Child = new TextBlock { Text = app.Monogram ?? "A", FontSize = 11, Foreground = PrimaryInkBrush(255), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                }
                Grid.SetColumn(iconBox, 0);
                g.Children.Add(iconBox);

                StackPanel textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                textStack.Children.Add(new TextBlock
                {
                    Text = app.Name,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = PrimaryInkBrush(255),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                textStack.Children.Add(new TextBlock
                {
                    Text = app.WindowTitle,
                    FontSize = 9.5,
                    Foreground = PrimaryInkBrush(190),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                Grid.SetColumn(textStack, 1);
                g.Children.Add(textStack);

                Ellipse dot = new Ellipse { Width = 6, Height = 6, Fill = MakeBrush(167, 243, 208, 255), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 2, 0) };
                Grid.SetColumn(dot, 2);
                g.Children.Add(dot);

                row.Child = g;
                RunningAppsPanel.Children.Add(row);
            }
        }

        // ==========================================
        // 4. TODAY'S SCHEDULE
        // ==========================================

        private void ToggleAddEventBtn_Click(object sender, RoutedEventArgs e)
        {
            AddEventPanel.Visibility = AddEventPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            if (AddEventPanel.Visibility == Visibility.Visible) EventTitleBox.Focus();
        }

        private void SaveEventBtn_Click(object sender, RoutedEventArgs e)
        {
            string title = (EventTitleBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(title)) return;
            TimeSpan ps, pe;
            string s = TimeSpan.TryParse((EventStartBox.Text ?? "").Trim(), out ps) ? ps.ToString(@"hh\:mm") : DateTime.Now.ToString("HH:mm");
            string end = TimeSpan.TryParse((EventEndBox.Text ?? "").Trim(), out pe) ? pe.ToString(@"hh\:mm") : DateTime.Now.AddHours(1).ToString("HH:mm");
            _data.Schedule.Add(new ScheduleItem
            {
                Id = Guid.NewGuid().ToString("N"),
                Title = title,
                StartTime = s,
                EndTime = end,
                Category = "Work",
                Location = "Today"
            });
            EventTitleBox.Text = "";
            AddEventPanel.Visibility = Visibility.Collapsed;
            DataStore.Save(_data);
            RenderSchedule();
            UpdateStats();
        }

        private void RenderSchedule()
        {
            ScheduleListPanel.Children.Clear();
            List<ScheduleItem> ordered = _data.Schedule.OrderBy(s => s.ParsedStart).ToList();
            TimeSpan now = DateTime.Now.TimeOfDay;

            ScheduleItem next = ordered.FirstOrDefault(s => s.ParsedEnd >= now);
            if (next != null)
            {
                if (now >= next.ParsedStart && now <= next.ParsedEnd) ScheduleNextText.Text = "Now • " + Shorten(next.Title, 14);
                else
                {
                    int mins = (int)Math.Ceiling((next.ParsedStart - now).TotalMinutes);
                    ScheduleNextText.Text = mins < 60 ? string.Format("Next in {0}m", mins) : string.Format("Next at {0}", next.StartTime);
                }
            }
            else
            {
                ScheduleNextText.Text = ordered.Count == 0 ? "Clear day" : "All done";
            }

            if (ordered.Count == 0) { ScheduleListPanel.Children.Add(CreateEmptyMessage("Clear day ahead")); return; }

            foreach (ScheduleItem item in ordered)
            {
                ScheduleItem captured = item;
                bool isPast = now > item.ParsedEnd;
                bool isLive = now >= item.ParsedStart && now <= item.ParsedEnd;

                Grid row = new Grid { Margin = new Thickness(0, 0, 0, 9), Opacity = isPast ? 0.56 : 1.0 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                TextBlock timeTxt = new TextBlock { Text = item.StartTime, FontSize = 11.2, FontWeight = isLive ? FontWeights.Bold : FontWeights.Medium, Foreground = PrimaryInkBrush(isLive ? (byte)255 : (byte)220), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(timeTxt, 0);
                row.Children.Add(timeTxt);

                Ellipse dot = new Ellipse { Width = 5, Height = 5, Fill = IsPaperTheme() ? PrimaryInkBrush(isLive ? (byte)255 : (byte)170) : (isLive ? MakeBrush(167, 243, 208, 255) : MakeBrush(255, 255, 255, 190)), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
                Grid.SetColumn(dot, 1);
                row.Children.Add(dot);

                StackPanel info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
                info.Children.Add(new TextBlock { Text = item.Title, FontSize = 12.2, FontWeight = FontWeights.Medium, Foreground = PrimaryInkBrush(255), TextTrimming = TextTrimming.CharacterEllipsis, Effect = IsPaperTheme() ? null : GlassCoralShadow });
                info.Children.Add(new TextBlock { Text = isLive ? "LIVE  •  until " + item.EndTime : item.Category + "  •  " + item.StartTime + "–" + item.EndTime, FontSize = 9.8, Foreground = PrimaryInkBrush(192) });
                Grid.SetColumn(info, 2);
                row.Children.Add(info);

                Button del = CreateMiniDeleteButton("Remove");
                del.Click += delegate { _data.Schedule.Remove(captured); DataStore.Save(_data); RenderSchedule(); UpdateStats(); };
                Grid.SetColumn(del, 3);
                row.Children.Add(del);

                ScheduleListPanel.Children.Add(row);
            }
        }

        // ==========================================
        // 5. UPCOMING TASKS
        // ==========================================

        private void NewTaskBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            NewTaskPlaceholder.Visibility = string.IsNullOrEmpty(NewTaskBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        }
        private void NewTaskBox_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { AddTaskFromInput(); e.Handled = true; } }
        private void AddTaskBtn_Click(object sender, RoutedEventArgs e) { AddTaskFromInput(); }

        private void AddTaskFromInput()
        {
            string title = (NewTaskBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(title)) return;
            _data.Tasks.Insert(0, new TaskItem { Id = Guid.NewGuid().ToString("N"), Title = title, IsCompleted = false, Priority = "Medium", DueLabel = "Today", CreatedAt = DateTime.Now.ToString("o") });
            NewTaskBox.Text = "";
            DataStore.Save(_data);
            RenderTasks();
            UpdateStats();
        }

        private void TaskFilterBtn_Click(object sender, RoutedEventArgs e)
        {
            Button b = sender as Button;
            if (b != null && b.Tag != null) { _taskFilter = b.Tag.ToString(); UpdateFilterButtons(); RenderTasks(); }
        }

        private void UpdateFilterButtons()
        {
            SetSegmentActive(FilterAllBtn, _taskFilter == "All");
            SetSegmentActive(FilterActiveBtn, _taskFilter == "Active");
            SetSegmentActive(FilterDoneBtn, _taskFilter == "Done");
        }

        private void RenderTasks()
        {
            TasksListPanel.Children.Clear();
            int total = _data.Tasks.Count;
            int done = _data.Tasks.Count(t => t.IsCompleted);
            TasksBigCountText.Text = string.Format("{0} / {1} done", done, total);

            IEnumerable<TaskItem> items = _data.Tasks;
            if (_taskFilter == "Active") items = items.Where(t => !t.IsCompleted);
            else if (_taskFilter == "Done") items = items.Where(t => t.IsCompleted);

            List<TaskItem> ordered = items.OrderBy(t => t.IsCompleted).ToList();
            if (ordered.Count == 0) TasksListPanel.Children.Add(CreateEmptyMessage("All caught up"));

            foreach (TaskItem task in ordered)
            {
                TaskItem captured = task;
                Grid row = new Grid { Margin = new Thickness(0, 0, 0, 8), Opacity = task.IsCompleted ? 0.55 : 1.0 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                Button checkBtn = new Button
                {
                    Width = 18,
                    Height = 18,
                    Margin = new Thickness(0, 0, 9, 0),
                    Cursor = Cursors.Hand,
                    Background = task.IsCompleted ? PrimaryInkBrush(IsPaperTheme() ? (byte)255 : (byte)220) : Brushes.Transparent,
                    BorderBrush = PrimaryInkBrush(task.IsCompleted ? (byte)255 : (byte)175),
                    BorderThickness = new Thickness(1.3)
                };
                ControlTemplate ct = new ControlTemplate(typeof(Button));
                FrameworkElementFactory bd = new FrameworkElementFactory(typeof(Border));
                bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
                bd.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
                bd.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
                bd.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
                FrameworkElementFactory cp = new FrameworkElementFactory(typeof(ContentPresenter));
                cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
                cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
                bd.AppendChild(cp);
                ct.VisualTree = bd;
                checkBtn.Template = ct;
                checkBtn.Content = task.IsCompleted ? new TextBlock { Text = "\uE73E", FontFamily = new System.Windows.Media.FontFamily("Segoe MDL2 Assets"), FontSize = 8.5, Foreground = Brushes.White } : null;
                checkBtn.Click += delegate { captured.IsCompleted = !captured.IsCompleted; DataStore.Save(_data); RenderTasks(); UpdateStats(); };
                Grid.SetColumn(checkBtn, 0);
                row.Children.Add(checkBtn);

                TextBlock titleTxt = new TextBlock { Text = task.Title, FontSize = 12, FontWeight = FontWeights.Medium, Foreground = PrimaryInkBrush(255), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Effect = IsPaperTheme() ? null : GlassCoralShadow };
                if (task.IsCompleted) titleTxt.TextDecorations = TextDecorations.Strikethrough;
                Grid.SetColumn(titleTxt, 1);
                row.Children.Add(titleTxt);

                Button del = CreateMiniDeleteButton("Delete");
                del.Click += delegate { _data.Tasks.Remove(captured); DataStore.Save(_data); RenderTasks(); UpdateStats(); };
                Grid.SetColumn(del, 2);
                row.Children.Add(del);

                TasksListPanel.Children.Add(row);
            }
        }

        // ==========================================
        // 6. IMPORTANT REMINDERS
        // ==========================================

        private void ToggleAddReminderBtn_Click(object sender, RoutedEventArgs e)
        {
            AddReminderPanel.Visibility = AddReminderPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            if (AddReminderPanel.Visibility == Visibility.Visible) ReminderTitleBox.Focus();
        }
        private void ReminderTitleBox_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { AddReminderAt(DateTime.Now.AddMinutes(30)); e.Handled = true; } }
        private void QuickAddReminder_Click(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            int mins = 30;
            if (btn != null && btn.Tag != null) int.TryParse(btn.Tag.ToString(), out mins);
            AddReminderAt(DateTime.Now.AddMinutes(mins));
        }
        private void CustomAddReminder_Click(object sender, RoutedEventArgs e)
        {
            TimeSpan parsed;
            DateTime target = DateTime.Now.AddMinutes(30);
            if (TimeSpan.TryParse((ReminderTimeBox.Text ?? "").Trim(), out parsed))
            {
                DateTime c = DateTime.Today.Add(parsed);
                target = c < DateTime.Now ? c.AddDays(1) : c;
            }
            AddReminderAt(target);
        }

        private void AddReminderAt(DateTime dueTime)
        {
            string title = (ReminderTitleBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(title)) return;
            _data.Reminders.Add(new ReminderItem
            {
                Id = Guid.NewGuid().ToString("N"),
                Title = title,
                DueTime = dueTime,
                IsDone = false,
                Notified = false,
                IsImportant = ReminderImportantChk.IsChecked == true
            });
            ReminderTitleBox.Text = "";
            ReminderImportantChk.IsChecked = false;
            AddReminderPanel.Visibility = Visibility.Collapsed;
            DataStore.Save(_data);
            RenderReminders();
        }

        private void CheckAndRenderReminders()
        {
            bool changed = false;
            DateTime now = DateTime.Now;
            foreach (ReminderItem r in _data.Reminders)
            {
                if (!r.IsDone && !r.Notified && r.DueTime <= now)
                {
                    r.Notified = true;
                    changed = true;
                    try
                    {
                        if (_data.Settings.PlaySound) SystemSounds.Asterisk.Play();
                        if (_trayIcon != null) _trayIcon.ShowBalloonTip(4500, r.IsImportant ? "★ Important Reminder" : "Lumora Reminder", r.Title, System.Windows.Forms.ToolTipIcon.Info);
                    }
                    catch { }
                }
            }
            if (changed) DataStore.Save(_data);
            RenderReminders();
        }

        private void RenderReminders()
        {
            RemindersListPanel.Children.Clear();
            List<ReminderItem> active = _data.Reminders
                .Where(r => !r.IsDone)
                .OrderByDescending(r => r.IsImportant)
                .ThenBy(r => r.DueTime)
                .ToList();
            DateTime now = DateTime.Now;

            ReminderCountText.Text = active.Count == 1 ? "• 1 active" : string.Format("• {0} active", active.Count);
            if (active.Count == 0) { NextReminderBigText.Text = "—"; RemindersListPanel.Children.Add(CreateEmptyMessage("No reminders")); return; }

            ReminderItem soonest = active.OrderBy(r => r.DueTime).First();
            TimeSpan nextDiff = soonest.DueTime - now;
            if (nextDiff.TotalSeconds <= 0) NextReminderBigText.Text = "Now";
            else if (nextDiff.TotalMinutes < 60) NextReminderBigText.Text = string.Format("{0}m", Math.Max(1, (int)Math.Ceiling(nextDiff.TotalMinutes)));
            else NextReminderBigText.Text = string.Format("{0}h", (int)Math.Ceiling(nextDiff.TotalHours));

            foreach (ReminderItem r in active)
            {
                ReminderItem captured = r;
                bool isDue = r.DueTime <= now;
                TimeSpan diff = r.DueTime - now;

                Grid row = new Grid { Margin = new Thickness(0, 0, 0, 10) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                Button starBtn = new Button
                {
                    Content = r.IsImportant ? "★" : "☆",
                    FontSize = 13,
                    Foreground = PrimaryInkBrush(r.IsImportant ? (byte)255 : (byte)170),
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand,
                    Margin = new Thickness(0, 0, 6, 0),
                    Padding = new Thickness(0),
                    ToolTip = "Toggle important reminder"
                };
                starBtn.Click += delegate { captured.IsImportant = !captured.IsImportant; DataStore.Save(_data); RenderReminders(); };
                Grid.SetColumn(starBtn, 0);
                row.Children.Add(starBtn);

                StackPanel info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                info.Children.Add(new TextBlock
                {
                    Text = r.Title,
                    FontSize = 12,
                    FontWeight = r.IsImportant ? FontWeights.SemiBold : FontWeights.Medium,
                    Foreground = PrimaryInkBrush(255),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Effect = IsPaperTheme() ? null : GlassCoralShadow
                });
                string meta = isDue
                    ? "Due now  •  " + r.DueTime.ToString("h:mm tt")
                    : (diff.TotalMinutes < 60
                        ? string.Format("In {0}m  •  {1}", Math.Max(1, (int)Math.Ceiling(diff.TotalMinutes)), r.DueTime.ToString("h:mm tt"))
                        : string.Format("In {0}h {1}m  •  {2}", (int)diff.TotalHours, diff.Minutes, r.DueTime.ToString("h:mm tt")));
                info.Children.Add(new TextBlock { Text = meta, FontSize = 9.8, Foreground = PrimaryInkBrush(195) });
                Grid.SetColumn(info, 1);
                row.Children.Add(info);

                StackPanel btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0) };
                Button snooze = new Button { Content = "+10m", Padding = new Thickness(6, 2, 6, 2), FontSize = 9.2, Margin = new Thickness(0, 0, 3, 0) };
                snooze.Style = (Style)Application.Current.Resources["GlassPillButton"];
                snooze.Click += delegate { captured.DueTime = DateTime.Now.AddMinutes(10); captured.Notified = false; DataStore.Save(_data); RenderReminders(); };
                Button done = new Button { Content = "Done", Padding = new Thickness(7, 2, 7, 2), FontSize = 9.2 };
                done.Style = (Style)Application.Current.Resources["GlassPillButton"];
                done.Click += delegate { captured.IsDone = true; DataStore.Save(_data); RenderReminders(); };
                btns.Children.Add(snooze);
                btns.Children.Add(done);
                Grid.SetColumn(btns, 2);
                row.Children.Add(btns);

                RemindersListPanel.Children.Add(row);
            }
        }

        // ==========================================
        // 7. RECENTLY OPENED APPS (Floating Dock!)
        // ==========================================

        private void RefreshRecentApps()
        {
            RecentAppsRow.Children.Clear();
            _iconBlurHosts.Clear();

            List<RecentAppEntry> apps = RecentAppsService.GetRecentApps(8);
            foreach (RecentAppEntry app in apps)
            {
                RecentAppEntry captured = app;

                StackPanel itemStack = new StackPanel
                {
                    Width = 84,
                    Margin = new Thickness(11, 0, 11, 0),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Cursor = Cursors.Hand
                };

                Border host = new Border
                {
                    Width = 66,
                    Height = 66,
                    CornerRadius = new CornerRadius(19),
                    Effect = (System.Windows.Media.Effects.Effect)Application.Current.Resources["IconLiftShadow"],
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = new ScaleTransform(1.0, 1.0),
                    Tag = "AppTile",
                    ToolTip = string.Format("Launch {0} ({1})", app.Name, app.Subtitle)
                };

                Grid layered = new Grid();
                Border blurLayer = new Border { CornerRadius = new CornerRadius(19) };
                Border sheenLayer = new Border { CornerRadius = new CornerRadius(19), Background = (Brush)Application.Current.Resources["IconGlassOverlayBrush"] };
                Border rimLayer = new Border { CornerRadius = new CornerRadius(19), BorderBrush = (Brush)Application.Current.Resources["IconRimBrush"], BorderThickness = new Thickness(1.25) };

                if (app.Icon != null)
                {
                    System.Windows.Controls.Image glyph = new System.Windows.Controls.Image
                    {
                        Source = app.Icon,
                        Width = 34,
                        Height = 34,
                        Stretch = Stretch.Uniform,
                        Opacity = 0.96,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        Effect = IsPaperTheme() ? null : (System.Windows.Media.Effects.Effect)Application.Current.Resources["GlassGlyphShadow"]
                    };
                    RenderOptions.SetBitmapScalingMode(glyph, BitmapScalingMode.HighQuality);
                    rimLayer.Child = glyph;
                }
                else
                {
                    rimLayer.Child = new TextBlock { Text = app.Monogram ?? "A", FontSize = 24, FontWeight = FontWeights.Light, Foreground = PrimaryInkBrush(255), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                }

                layered.Children.Add(blurLayer);
                layered.Children.Add(sheenLayer);
                layered.Children.Add(rimLayer);

                if (app.IsRunning)
                {
                    layered.Children.Add(new Ellipse { Width = 5, Height = 5, Fill = IsPaperTheme() ? PrimaryInkBrush(255) : MakeBrush(167, 243, 208, 255), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 8, 8, 0) });
                }

                host.Child = layered;
                _iconBlurHosts.Add(new KeyValuePair<Border, Border>(host, blurLayer));

                host.MouseEnter += delegate { ScaleTransform st = host.RenderTransform as ScaleTransform; if (st != null) { st.ScaleX = 1.07; st.ScaleY = 1.07; } };
                host.MouseLeave += delegate { ScaleTransform st = host.RenderTransform as ScaleTransform; if (st != null) { st.ScaleX = 1.0; st.ScaleY = 1.0; } };
                host.MouseLeftButtonUp += delegate { RecentAppsService.LaunchApp(captured.ExecutablePath); };

                TextBlock label = new TextBlock
                {
                    Text = Shorten(app.Name, 12),
                    FontSize = 11.2,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = PrimaryInkBrush(255),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextAlignment = TextAlignment.Center,
                    Margin = new Thickness(0, 7, 0, 0),
                    Effect = IsPaperTheme() ? (System.Windows.Media.Effects.Effect)PaperCaptionHalo : GlassCoralShadow
                };

                itemStack.Children.Add(host);
                itemStack.Children.Add(label);
                RecentAppsRow.Children.Add(itemStack);
            }

            if (!_isInitializing)
            {
                this.UpdateLayout();
                UpdateIconRefractions();
            }
        }

        // ==========================================
        // DUPLICATE / MULTIPLE COPIES OF ANY CARD
        // ==========================================

        private static readonly HashSet<string> PrimaryKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "TopBar", "Clock", "Stats", "Running", "Schedule", "Tasks", "Reminders", "RecentApps"
        };

        private void AttachContextMenusToPrimaryCards()
        {
            foreach (KeyValuePair<string, FrameworkElement> kv in _widgetHosts)
            {
                if (kv.Key == "TopBar") continue;
                kv.Value.ContextMenu = BuildCardContextMenu(kv.Key, kv.Key, false);
            }
        }

        private ContextMenu BuildCardContextMenu(string key, string type, bool isCopy)
        {
            ContextMenu menu = new ContextMenu();
            MenuItem dupItem = new MenuItem { Header = "Duplicate Card (Create Copy)" };
            dupItem.Click += delegate { DuplicateWidget(key); };
            menu.Items.Add(dupItem);

            MenuItem frontItem = new MenuItem { Header = "Bring Card to Front" };
            frontItem.Click += delegate
            {
                FrameworkElement h;
                if (_widgetHosts.TryGetValue(key, out h)) BringCardZIndexToFront(h);
            };
            menu.Items.Add(frontItem);

            menu.Items.Add(new Separator());

            if (isCopy)
            {
                MenuItem removeItem = new MenuItem { Header = "Remove This Copy" };
                removeItem.Click += delegate { RemoveDuplicateCard(key); };
                menu.Items.Add(removeItem);
            }
            else
            {
                MenuItem hideItem = new MenuItem { Header = "Hide Card" };
                hideItem.Click += delegate
                {
                    WidgetLayout l = GetOrCreateLayout(key);
                    l.IsVisible = false;
                    FrameworkElement h;
                    if (_widgetHosts.TryGetValue(key, out h)) h.Visibility = Visibility.Collapsed;
                    SyncPopupCheckboxes();
                    SaveSettingsDebounced();
                };
                menu.Items.Add(hideItem);
            }
            return menu;
        }

        private void BringCardZIndexToFront(FrameworkElement target)
        {
            int maxZ = 1;
            foreach (UIElement child in DesktopCanvas.Children)
            {
                int z = Panel.GetZIndex(child);
                if (z > maxZ) maxZ = z;
            }
            Panel.SetZIndex(target, maxZ + 1);
        }

        private void RestoreDuplicateCards()
        {
            if (_data.Settings.Layouts == null) return;
            List<WidgetLayout> extras = _data.Settings.Layouts
                .Where(l => !string.IsNullOrEmpty(l.Key) && !PrimaryKeys.Contains(l.Key))
                .ToList();

            foreach (WidgetLayout layout in extras)
            {
                if (string.IsNullOrEmpty(layout.Type))
                {
                    int idx = layout.Key.IndexOf("_copy_", StringComparison.OrdinalIgnoreCase);
                    layout.Type = idx > 0 ? layout.Key.Substring(0, idx) : "Clock";
                }
                if (PrimaryKeys.Contains(layout.Type) && layout.Type != "TopBar")
                {
                    SpawnDuplicateCard(layout);
                }
            }
        }

        private void DuplicateWidget(string sourceKey)
        {
            WidgetLayout src = GetOrCreateLayout(sourceKey);
            string type = !string.IsNullOrEmpty(src.Type) ? src.Type : sourceKey;
            if (!PrimaryKeys.Contains(type) || type == "TopBar") return;

            double sw = SystemParameters.PrimaryScreenWidth;
            double sh = SystemParameters.PrimaryScreenHeight;
            double newW = src.Width >= 190 ? src.Width : DefaultWidthFor(type);
            double newH = src.Height >= 130 ? src.Height : DefaultHeightFor(type);
            double nx = Math.Min(Math.Max(12, src.X + 34), Math.Max(12, sw - newW - 20));
            double ny = Math.Min(Math.Max(12, src.Y + 34), Math.Max(12, sh - newH - 20));

            WidgetLayout copy = new WidgetLayout
            {
                Key = type + "_copy_" + Guid.NewGuid().ToString("N").Substring(0, 6),
                Type = type,
                X = Math.Round(nx),
                Y = Math.Round(ny),
                Width = newW,
                Height = newH,
                IsVisible = true
            };

            _data.Settings.Layouts.Add(copy);
            SpawnDuplicateCard(copy);
            _selectedWidgetKey = copy.Key;
            UpdateSelectionVisuals();
            SaveSettingsDebounced();
        }

        private static double DefaultWidthFor(string type)
        {
            if (type == "Clock") return 280;
            if (type == "Stats" || type == "Running") return 356;
            if (type == "RecentApps") return 0;
            return 332;
        }

        private static double DefaultHeightFor(string type)
        {
            if (type == "Clock" || type == "Stats" || type == "Running") return 198;
            if (type == "RecentApps") return 0;
            return 296;
        }

        private static string CaptionFor(string type)
        {
            if (type == "Clock") return "Date & Time";
            if (type == "Stats") return "Productivity";
            if (type == "Running") return "Running Apps";
            if (type == "Schedule") return "Schedule";
            if (type == "Tasks") return "Tasks";
            if (type == "Reminders") return "Reminders";
            return "";
        }

        private void SpawnDuplicateCard(WidgetLayout layout)
        {
            DuplicateCardInstance inst = new DuplicateCardInstance
            {
                Key = layout.Key,
                Type = layout.Type,
                IconPairs = new List<KeyValuePair<Border, Border>>()
            };

            if (layout.Type == "RecentApps")
            {
                StackPanel row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                Border dockHost = new Border
                {
                    CornerRadius = new CornerRadius(22),
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(6, 4, 6, 4),
                    Tag = layout.Key,
                    Child = row
                };
                dockHost.MouseLeftButtonDown += WidgetHost_MouseLeftButtonDown;
                dockHost.ContextMenu = BuildCardContextMenu(layout.Key, layout.Type, true);

                inst.Host = dockHost;
                inst.RefreshAction = delegate { PopulateRecentIcons(row, inst.IconPairs); UpdateIconPairsRefraction(inst.IconPairs); };

                Canvas.SetLeft(dockHost, layout.X);
                Canvas.SetTop(dockHost, layout.Y);
                DesktopCanvas.Children.Add(dockHost);
                BringCardZIndexToFront(dockHost);
                _widgetHosts[layout.Key] = dockHost;
                _duplicateCards.Add(inst);
                inst.RefreshAction();
                return;
            }

            Grid root = new Grid
            {
                Width = layout.Width >= 190 ? layout.Width : DefaultWidthFor(layout.Type),
                Height = layout.Height >= 130 ? layout.Height : DefaultHeightFor(layout.Type),
                Tag = layout.Key
            };
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.MouseLeftButtonDown += WidgetHost_MouseLeftButtonDown;
            root.ContextMenu = BuildCardContextMenu(layout.Key, layout.Type, true);

            Border cardOuter = new Border
            {
                CornerRadius = new CornerRadius(30),
                Effect = (System.Windows.Media.Effects.Effect)Application.Current.Resources["GlassLiftShadow"]
            };
            Grid layers = new Grid();
            Border blurBg = new Border { CornerRadius = new CornerRadius(30) };
            Border sheen = new Border { CornerRadius = new CornerRadius(30), Background = (Brush)Application.Current.Resources["WidgetGlassOverlayBrush"] };
            Border innerLip = new Border { CornerRadius = new CornerRadius(28.5), Margin = new Thickness(1.5), IsHitTestVisible = false, BorderBrush = (Brush)Application.Current.Resources["WidgetInnerLipBrush"], BorderThickness = new Thickness(0.8) };
            Border rim = new Border { CornerRadius = new CornerRadius(30), BorderBrush = (Brush)Application.Current.Resources["WidgetRimBrush"], BorderThickness = new Thickness(1.35) };

            Grid contentGrid = new Grid { Margin = new Thickness(20, 16, 18, 14) };
            Grid bodyHost = new Grid();
            contentGrid.Children.Add(bodyHost);

            // Resize handle
            Border resizeHandle = new Border
            {
                Width = 18,
                Height = 18,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, -10, -8),
                Cursor = Cursors.SizeNWSE,
                Visibility = _arrangeMode && !_data.Settings.IsLocked ? Visibility.Visible : Visibility.Collapsed,
                Tag = layout.Key,
                Background = Brushes.Transparent
            };
            resizeHandle.Child = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 4,14 L 14,4 M 9,14 L 14,9"),
                Stroke = MakeBrush(255, 255, 255, 204),
                StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            };
            resizeHandle.MouseLeftButtonDown += ResizeHandle_MouseLeftButtonDown;
            contentGrid.Children.Add(resizeHandle);

            // Build live synced content for this card type
            inst.RefreshAction = BuildDuplicateContent(layout.Type, bodyHost);

            rim.Child = contentGrid;
            layers.Children.Add(blurBg);
            layers.Children.Add(sheen);
            layers.Children.Add(innerLip);
            layers.Children.Add(rim);
            cardOuter.Child = layers;
            Grid.SetRow(cardOuter, 0);
            root.Children.Add(cardOuter);

            TextBlock caption = new TextBlock { Text = CaptionFor(layout.Type) };
            caption.Style = (Style)Application.Current.Resources["WidgetCaptionStyle"];
            Grid.SetRow(caption, 1);
            root.Children.Add(caption);

            inst.Host = root;
            inst.BlurLayer = blurBg;
            inst.RimLayer = rim;
            inst.ResizeHandle = resizeHandle;

            Canvas.SetLeft(root, layout.X);
            Canvas.SetTop(root, layout.Y);
            DesktopCanvas.Children.Add(root);
            BringCardZIndexToFront(root);

            _widgetHosts[layout.Key] = root;
            _widgetBlurLayers[layout.Key] = blurBg;
            _widgetRimLayers[layout.Key] = rim;
            _widgetResizeHandles[layout.Key] = resizeHandle;
            _duplicateCards.Add(inst);

            if (inst.RefreshAction != null) inst.RefreshAction();
            DesktopCanvas.UpdateLayout();
            UpdateSingleRefraction(layout.Key);
        }

        private Action BuildDuplicateContent(string type, Grid host)
        {
            if (type == "Clock")
            {
                StackPanel sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                TextBlock greet = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.Medium, Foreground = MakeBrush(255, 255, 255, 232) };
                StackPanel row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
                TextBlock time = new TextBlock { FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Display, Segoe UI"), FontSize = 48, FontWeight = FontWeights.Light, Foreground = Brushes.White, Effect = (System.Windows.Media.Effects.Effect)Application.Current.Resources["GlassTextShadow"] };
                StackPanel meta = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(6, 0, 0, 9) };
                TextBlock sec = new TextBlock { FontSize = 12.5, Foreground = MakeBrush(255, 255, 255, 216) };
                TextBlock ampm = new TextBlock { FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = MakeBrush(255, 255, 255, 232) };
                meta.Children.Add(sec); meta.Children.Add(ampm);
                row.Children.Add(time); row.Children.Add(meta);
                TextBlock date = new TextBlock { FontSize = 12.2, FontWeight = FontWeights.Medium, Foreground = MakeBrush(255, 255, 255, 240) };
                sp.Children.Add(greet); sp.Children.Add(row); sp.Children.Add(date);
                host.Children.Add(sp);
                return delegate
                {
                    DateTime now = DateTime.Now;
                    greet.Text = now.Hour < 12 ? "Good morning" : (now.Hour < 17 ? "Good afternoon" : "Good evening");
                    time.Text = now.ToString("h:mm");
                    sec.Text = now.ToString("ss");
                    ampm.Text = now.ToString("tt").ToUpperInvariant();
                    date.Text = now.ToString("dddd, MMM d, yyyy");
                };
            }
            if (type == "Stats")
            {
                StackPanel sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                TextBlock score = new TextBlock { FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Display, Segoe UI"), FontSize = 40, FontWeight = FontWeights.Light, Foreground = Brushes.White, Effect = (System.Windows.Media.Effects.Effect)Application.Current.Resources["GlassTextShadow"] };
                TextBlock line1 = new TextBlock { FontSize = 11.5, Foreground = MakeBrush(255, 255, 255, 230), Margin = new Thickness(0, 6, 0, 2) };
                TextBlock line2 = new TextBlock { FontSize = 11.5, Foreground = MakeBrush(255, 255, 255, 230), Margin = new Thickness(0, 2, 0, 2) };
                TextBlock line3 = new TextBlock { FontSize = 11.5, Foreground = MakeBrush(255, 255, 255, 210), Margin = new Thickness(0, 2, 0, 0) };
                sp.Children.Add(new TextBlock { Text = "Productivity Score", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
                sp.Children.Add(score); sp.Children.Add(line1); sp.Children.Add(line2); sp.Children.Add(line3);
                host.Children.Add(sp);
                return delegate
                {
                    int totT = _data.Tasks.Count, doneT = _data.Tasks.Count(t => t.IsCompleted);
                    double tr = totT == 0 ? 1 : (double)doneT / totT;
                    int totE = _data.Schedule.Count, passE = _data.Schedule.Count(s => s.ParsedEnd <= DateTime.Now.TimeOfDay);
                    double sr = totE == 0 ? 0.5 : (double)passE / totE;
                    score.Text = string.Format("{0}%", (int)Math.Round((tr * 0.6 + sr * 0.4) * 100));
                    line1.Text = string.Format("Tasks: {0} / {1} completed", doneT, totT);
                    line2.Text = string.Format("Schedule: {0} / {1} done", passE, totE);
                    line3.Text = string.Format("Running apps: {0} active", _lastRunningCount);
                };
            }

            // List-based synced cards (Running / Schedule / Tasks / Reminders)
            DockPanel dp = new DockPanel();
            TextBlock hdr = new TextBlock { Text = CaptionFor(type), FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, Margin = new Thickness(0, 0, 0, 8), Effect = (System.Windows.Media.Effects.Effect)Application.Current.Resources["GlassTextShadow"] };
            DockPanel.SetDock(hdr, Dock.Top);
            dp.Children.Add(hdr);
            StackPanel list = new StackPanel();
            ScrollViewer sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list };
            dp.Children.Add(sv);
            host.Children.Add(dp);

            if (type == "Running")
            {
                return delegate
                {
                    list.Children.Clear();
                    List<RecentAppEntry> apps = RecentAppsService.GetCurrentlyRunningApps(8);
                    if (apps.Count == 0) { list.Children.Add(CreateEmptyMessage("No active windows")); return; }
                    foreach (RecentAppEntry a in apps)
                    {
                        RecentAppEntry cap = a;
                        TextBlock tb = new TextBlock { Text = "•  " + a.Name, FontSize = 12, Foreground = Brushes.White, Margin = new Thickness(0, 3, 0, 3), Cursor = Cursors.Hand, Tag = "AppTile" };
                        tb.MouseLeftButtonUp += delegate { WindowGlass.FocusAppWindow(cap.WindowHandle); };
                        list.Children.Add(tb);
                    }
                };
            }
            if (type == "Schedule")
            {
                return delegate
                {
                    list.Children.Clear();
                    foreach (ScheduleItem s in _data.Schedule.OrderBy(x => x.ParsedStart))
                    {
                        list.Children.Add(new TextBlock { Text = string.Format("{0}  •  {1}", s.StartTime, s.Title), FontSize = 11.8, Foreground = Brushes.White, Margin = new Thickness(0, 3, 0, 3), TextTrimming = TextTrimming.CharacterEllipsis });
                    }
                };
            }
            if (type == "Tasks")
            {
                return delegate
                {
                    list.Children.Clear();
                    foreach (TaskItem t in _data.Tasks.OrderBy(x => x.IsCompleted))
                    {
                        TaskItem cap = t;
                        TextBlock tb = new TextBlock { Text = (t.IsCompleted ? "✓  " : "○  ") + t.Title, FontSize = 11.8, Foreground = Brushes.White, Opacity = t.IsCompleted ? 0.55 : 1.0, Margin = new Thickness(0, 3, 0, 3), Cursor = Cursors.Hand, TextTrimming = TextTrimming.CharacterEllipsis };
                        tb.MouseLeftButtonUp += delegate { cap.IsCompleted = !cap.IsCompleted; DataStore.Save(_data); RenderTasks(); UpdateStats(); RefreshAllDuplicates(); };
                        list.Children.Add(tb);
                    }
                };
            }
            return delegate
            {
                list.Children.Clear();
                foreach (ReminderItem r in _data.Reminders.Where(x => !x.IsDone).OrderByDescending(x => x.IsImportant).ThenBy(x => x.DueTime))
                {
                    list.Children.Add(new TextBlock { Text = (r.IsImportant ? "★ " : "• ") + r.Title + " (" + r.DueTime.ToString("h:mm tt") + ")", FontSize = 11.5, Foreground = r.IsImportant ? MakeBrush(253, 230, 138, 255) : Brushes.White, Margin = new Thickness(0, 3, 0, 3), TextTrimming = TextTrimming.CharacterEllipsis });
                }
            };
        }

        private void PopulateRecentIcons(StackPanel targetRow, List<KeyValuePair<Border, Border>> iconList)
        {
            targetRow.Children.Clear();
            iconList.Clear();
            List<RecentAppEntry> apps = RecentAppsService.GetRecentApps(8);
            foreach (RecentAppEntry app in apps)
            {
                RecentAppEntry captured = app;
                StackPanel s = new StackPanel { Width = 84, Margin = new Thickness(11, 0, 11, 0), HorizontalAlignment = HorizontalAlignment.Center, Cursor = Cursors.Hand };
                Border h = new Border { Width = 66, Height = 66, CornerRadius = new CornerRadius(19), Effect = (System.Windows.Media.Effects.Effect)Application.Current.Resources["IconLiftShadow"], Tag = "AppTile" };
                Grid layered = new Grid();
                Border blur = new Border { CornerRadius = new CornerRadius(19) };
                Border sheen = new Border { CornerRadius = new CornerRadius(19), Background = (Brush)Application.Current.Resources["IconGlassOverlayBrush"] };
                Border rim = new Border { CornerRadius = new CornerRadius(19), BorderBrush = (Brush)Application.Current.Resources["IconRimBrush"], BorderThickness = new Thickness(1.25) };
                if (app.Icon != null)
                {
                    System.Windows.Controls.Image img = new System.Windows.Controls.Image { Source = app.Icon, Width = 34, Height = 34, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Effect = IsPaperTheme() ? null : (System.Windows.Media.Effects.Effect)Application.Current.Resources["GlassGlyphShadow"] };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    rim.Child = img;
                }
                layered.Children.Add(blur); layered.Children.Add(sheen); layered.Children.Add(rim);
                h.Child = layered;
                h.MouseLeftButtonUp += delegate { RecentAppsService.LaunchApp(captured.ExecutablePath); };
                iconList.Add(new KeyValuePair<Border, Border>(h, blur));
                s.Children.Add(h);
                s.Children.Add(new TextBlock { Text = Shorten(app.Name, 12), FontSize = 11.2, FontWeight = FontWeights.SemiBold, Foreground = PrimaryInkBrush(255), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 7, 0, 0), Effect = IsPaperTheme() ? (System.Windows.Media.Effects.Effect)PaperCaptionHalo : GlassCoralShadow });
                targetRow.Children.Add(s);
            }
        }

        private void UpdateIconPairsRefraction(List<KeyValuePair<Border, Border>> pairs)
        {
            foreach (KeyValuePair<Border, Border> p in pairs)
            {
                ApplyElementRefraction(p.Value, p.Key, MakeBrush(255, 255, 255, 22));
            }
        }

        private void RefreshAllDuplicates()
        {
            foreach (DuplicateCardInstance dup in _duplicateCards)
            {
                if (dup.RefreshAction != null) dup.RefreshAction();
            }
        }

        private void RemoveDuplicateCard(string key)
        {
            DuplicateCardInstance inst = _duplicateCards.FirstOrDefault(d => string.Equals(d.Key, key, StringComparison.OrdinalIgnoreCase));
            if (inst != null)
            {
                DesktopCanvas.Children.Remove(inst.Host);
                _duplicateCards.Remove(inst);
            }
            _widgetHosts.Remove(key);
            _widgetBlurLayers.Remove(key);
            _widgetRimLayers.Remove(key);
            _widgetResizeHandles.Remove(key);
            if (_data.Settings.Layouts != null)
            {
                _data.Settings.Layouts.RemoveAll(l => string.Equals(l.Key, key, StringComparison.OrdinalIgnoreCase));
            }
            DataStore.Save(_data);
        }

        private void ClearDuplicateCards(bool save)
        {
            foreach (DuplicateCardInstance inst in _duplicateCards.ToList())
            {
                DesktopCanvas.Children.Remove(inst.Host);
                _widgetHosts.Remove(inst.Key);
                _widgetBlurLayers.Remove(inst.Key);
                _widgetRimLayers.Remove(inst.Key);
                _widgetResizeHandles.Remove(inst.Key);
            }
            _duplicateCards.Clear();
            if (_data.Settings.Layouts != null)
            {
                _data.Settings.Layouts.RemoveAll(l => !PrimaryKeys.Contains(l.Key));
            }
            if (save) DataStore.Save(_data);
        }

        // ==========================================
        // HELPERS
        // ==========================================

        private Button CreateMiniDeleteButton(string tooltip)
        {
            Button btn = new Button
            {
                Width = 20,
                Height = 20,
                Content = "\uE711",
                FontFamily = new System.Windows.Media.FontFamily("Segoe MDL2 Assets"),
                FontSize = 8.5,
                Foreground = PrimaryInkBrush(255),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Opacity = 0.55,
                ToolTip = tooltip,
                Margin = new Thickness(4, 0, 0, 0)
            };
            ControlTemplate tpl = new ControlTemplate(typeof(Button));
            FrameworkElementFactory bd = new FrameworkElementFactory(typeof(Border), "DelBd");
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
            bd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            FrameworkElementFactory cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            tpl.VisualTree = bd;
            Trigger hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, MakeBrush(255, 255, 255, 48), "DelBd"));
            tpl.Triggers.Add(hover);
            btn.Template = tpl;
            btn.MouseEnter += delegate { btn.Opacity = 1.0; };
            btn.MouseLeave += delegate { btn.Opacity = 0.45; };
            return btn;
        }

        private TextBlock CreateEmptyMessage(string text)
        {
            return new TextBlock { Text = text, FontSize = 11.5, Foreground = PrimaryInkBrush(195), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 18, 0, 8) };
        }

        private static SolidColorBrush MakeBrush(byte r, byte g, byte b, byte a)
        {
            return new SolidColorBrush(Color.FromArgb(a, r, g, b));
        }

        private static string Shorten(string text, int maxLen)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= maxLen) return text;
            return text.Substring(0, maxLen - 1) + "…";
        }
    }
}
