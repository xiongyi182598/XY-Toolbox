using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Autodesk.AutoCAD.ApplicationServices;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadDynamicIsland
{
    public partial class DynamicIslandWindow : Window
    {
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WM_MOUSEACTIVATE = 0x0021;
        private const int MA_NOACTIVATE = 3;
        private const int WM_IME_CONTROL = 0x0283;
        private const int IMC_SETCONVERSIONMODE = 0x0002;
        private const int IMC_SETOPENSTATUS = 0x0006;
        private const int IME_CMODE_NATIVE = 0x0001;
        private const int IME_CMODE_SYMBOL = 0x0400;

        private const double CollapsedWidth = 180.0;
        private const double CollapsedHeight = 32.0;
        private const double ExpandedHeight = 386.0;
        private const double EmptyExpandedHeight = 136.0;
        private double _currentExpandedWidth = 680.0;
        private double _currentExpandedHeight = ExpandedHeight;

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("imm32.dll")]
        private static extern IntPtr ImmGetContext(IntPtr hWnd);

        [DllImport("imm32.dll")]
        private static extern bool ImmReleaseContext(IntPtr hWnd, IntPtr hIMC);

        [DllImport("imm32.dll")]
        private static extern bool ImmSetOpenStatus(IntPtr hIMC, bool fOpen);

        [DllImport("imm32.dll")]
        private static extern bool ImmSetConversionStatus(IntPtr hIMC, int fdwConversion, int fdwSentence);

        [DllImport("imm32.dll")]
        private static extern IntPtr ImmGetDefaultIMEWnd(IntPtr hWnd);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        private readonly CommandIndexer _indexer;
        private readonly DispatcherTimer _anchorTimer;
        private IntPtr _hwnd = IntPtr.Zero;
        private IntPtr _acadHwnd = IntPtr.Zero;
        private bool _isExpanded;
        private bool _isClosingCleanly;
        private bool _isDragging;
        private bool _dragMoved;
        private Point _dragStartScreen;
        private double _dragStartLeft;
        private double _dragStartTop;
        private bool _hasCustomOffset;
        private double _customOffsetX;
        private double _customOffsetY = 42.0;
        private int _activeColumnIndex = 0;
        private readonly List<ListBox> _dynamicColumnLists = new List<ListBox>();
        private readonly List<TextBlock> _dynamicColumnHeaders = new List<TextBlock>();

        private static string PositionConfigPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CadDynamicIsland",
            "position.txt");

        public DynamicIslandWindow(CommandIndexer indexer)
        {
            _indexer = indexer ?? throw new ArgumentNullException(nameof(indexer));
            InitializeComponent();

            SourceInitialized += OnSourceInitialized;
            Deactivated += OnWindowDeactivated;

            _anchorTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(120)
            };
            _anchorTimer.Tick += (s, e) => SyncPositionToAcad();
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            var helper = new WindowInteropHelper(this);
            _hwnd = helper.Handle;

            try
            {
                _acadHwnd = AcadApp.MainWindow.Handle;
                if (_acadHwnd != IntPtr.Zero)
                {
                    helper.Owner = _acadHwnd;
                }
            }
            catch
            {
            }

            if (_hwnd != IntPtr.Zero)
            {
                HwndSource source = HwndSource.FromHwnd(_hwnd);
                source?.AddHook(WndProc);
                ApplyNoActivateStyle(true);
            }

            LoadSavedOffset();
            SyncPositionToAcad();
            _anchorTimer.Start();
            RefreshIndexCountLabel();
        }

        private void LoadSavedOffset()
        {
            try
            {
                if (!File.Exists(PositionConfigPath)) return;
                string[] parts = File.ReadAllText(PositionConfigPath).Trim().Split(',');
                if (parts.Length == 2
                    && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double ox)
                    && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double oy))
                {
                    _hasCustomOffset = true;
                    _customOffsetX = ox;
                    _customOffsetY = oy;
                }
            }
            catch
            {
            }
        }

        private void SaveCurrentOffset()
        {
            try
            {
                if (_acadHwnd == IntPtr.Zero || !GetWindowRect(_acadHwnd, out RECT rect)) return;
                GetDpiScales(out double scaleX, out double scaleY);

                double acadLeft = rect.Left * scaleX;
                double acadTop = rect.Top * scaleY;
                _customOffsetX = Left - acadLeft;
                _customOffsetY = Top - acadTop;
                _hasCustomOffset = true;

                string dir = Path.GetDirectoryName(PositionConfigPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(
                    PositionConfigPath,
                    string.Format(CultureInfo.InvariantCulture, "{0:F1},{1:F1}", _customOffsetX, _customOffsetY));
            }
            catch
            {
            }
        }

        private void GetDpiScales(out double scaleX, out double scaleY)
        {
            scaleX = 1.0;
            scaleY = 1.0;
            PresentationSource ps = PresentationSource.FromVisual(this);
            if (ps?.CompositionTarget != null)
            {
                scaleX = ps.CompositionTarget.TransformFromDevice.M11;
                scaleY = ps.CompositionTarget.TransformFromDevice.M22;
            }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // 收起态拦截鼠标激活消息，彻底防止点击或悬停时抢占 CAD 命令行输入焦点
            if (msg == WM_MOUSEACTIVATE && !_isExpanded)
            {
                handled = true;
                return new IntPtr(MA_NOACTIVATE);
            }
            return IntPtr.Zero;
        }

        private void ApplyNoActivateStyle(bool noActivate)
        {
            if (_hwnd == IntPtr.Zero) return;
            int exStyle = GetWindowLong(_hwnd, GWL_EXSTYLE);
            if (noActivate)
            {
                SetWindowLong(_hwnd, GWL_EXSTYLE, exStyle | WS_EX_NOACTIVATE);
            }
            else
            {
                SetWindowLong(_hwnd, GWL_EXSTYLE, exStyle & ~WS_EX_NOACTIVATE);
            }
        }

        public void RefreshIndexCountLabel()
        {
            int total = _indexer.TotalCount;
            CountFooter.Text = $"已索引 {total} 个命令";
        }

        /// <summary>
        /// 将胶囊锚定在 AutoCAD 主窗口绘图区顶部中央，并在 CAD 最小化或退居后台时自动隐藏
        /// </summary>
        public void SyncPositionToAcad()
        {
            if (_isClosingCleanly) return;

            try
            {
                if (_acadHwnd == IntPtr.Zero)
                {
                    _acadHwnd = AcadApp.MainWindow.Handle;
                }
            }
            catch
            {
            }

            if (_acadHwnd == IntPtr.Zero || !IsWindowVisible(_acadHwnd) || IsIconic(_acadHwnd))
            {
                if (Visibility == Visibility.Visible) Visibility = Visibility.Hidden;
                return;
            }

            IntPtr fg = GetForegroundWindow();
            bool acadOrSelfActive = (fg == _acadHwnd || fg == _hwnd);
            if (!acadOrSelfActive && !_isExpanded)
            {
                if (Visibility == Visibility.Visible) Visibility = Visibility.Hidden;
                return;
            }

            if (Visibility != Visibility.Visible)
            {
                Visibility = Visibility.Visible;
            }

            if (_isDragging || !GetWindowRect(_acadHwnd, out RECT rect)) return;

            GetDpiScales(out double scaleX, out double scaleY);

            double acadLeft = rect.Left * scaleX;
            double acadTop = rect.Top * scaleY;
            double acadWidth = (rect.Right - rect.Left) * scaleX;

            double curWidth = Width > 0 ? Width : CollapsedWidth;
            double targetLeft;
            double targetTop;

            if (_hasCustomOffset)
            {
                if (_isExpanded)
                {
                    // 展开时尽量保持当前中心对齐，同时防止右侧超出屏幕
                    double curCenter = acadLeft + _customOffsetX + CollapsedWidth * 0.5;
                    targetLeft = curCenter - curWidth * 0.5;
                }
                else
                {
                    targetLeft = acadLeft + _customOffsetX;
                }
                targetTop = acadTop + _customOffsetY;
            }
            else
            {
                targetLeft = acadLeft + (acadWidth - curWidth) * 0.5;
                targetTop = acadTop + 42.0;
            }

            if (Math.Abs(Left - targetLeft) > 0.5) Left = targetLeft;
            if (Math.Abs(Top - targetTop) > 0.5) Top = targetTop;
        }

        public void Expand()
        {
            if (_isExpanded)
            {
                ActivateSearchInput();
                return;
            }

            _isExpanded = true;
            ApplyNoActivateStyle(false);

            CollapsedView.Visibility = Visibility.Collapsed;
            ExpandedView.Visibility = Visibility.Visible;
            RootBorder.CornerRadius = new CornerRadius(18);

            UpdateSearchResults(SearchBox.Text);
            AnimateSize(_currentExpandedWidth, _currentExpandedHeight);
            RefreshIndexCountLabel();
            ActivateSearchInput();
        }

        public void Collapse(bool returnFocusToCad)
        {
            if (!_isExpanded)
            {
                if (returnFocusToCad) ReturnFocusToAcad();
                return;
            }

            _isExpanded = false;
            SearchBox.Text = string.Empty;
            ExpandedView.Visibility = Visibility.Collapsed;
            CollapsedView.Visibility = Visibility.Visible;
            RootBorder.CornerRadius = new CornerRadius(16);

            ApplyNoActivateStyle(true);
            AnimateSize(CollapsedWidth, CollapsedHeight);

            if (returnFocusToCad)
            {
                ReturnFocusToAcad();
            }
        }

        private void AnimateSize(double targetWidth, double targetHeight)
        {
            double startWidth = Width;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(160);

            var animW = new DoubleAnimation(startWidth, targetWidth, dur) { EasingFunction = ease };
            var animH = new DoubleAnimation(Height, targetHeight, dur) { EasingFunction = ease };

            // 动画期间同步调整 Left，使胶囊始终以当前中心线为中心对称展开/收起
            if (_acadHwnd != IntPtr.Zero && GetWindowRect(_acadHwnd, out RECT rect))
            {
                GetDpiScales(out double scaleX, out _);
                double anchorCenter;
                if (_hasCustomOffset)
                {
                    anchorCenter = rect.Left * scaleX + _customOffsetX + CollapsedWidth * 0.5;
                }
                else
                {
                    anchorCenter = (rect.Left + rect.Right) * 0.5 * scaleX;
                }
                double targetLeft = anchorCenter - targetWidth * 0.5;
                var animL = new DoubleAnimation(Left, targetLeft, dur) { EasingFunction = ease };
                animL.Completed += (s, e) =>
                {
                    BeginAnimation(LeftProperty, null);
                    Left = targetLeft;
                };
                BeginAnimation(LeftProperty, animL);
            }

            animW.Completed += (s, e) =>
            {
                BeginAnimation(WidthProperty, null);
                Width = targetWidth;
            };
            animH.Completed += (s, e) =>
            {
                BeginAnimation(HeightProperty, null);
                Height = targetHeight;
            };

            BeginAnimation(WidthProperty, animW);
            BeginAnimation(HeightProperty, animH);
        }

        private void ActivateSearchInput()
        {
            if (Visibility != Visibility.Visible) Visibility = Visibility.Visible;
            Activate();
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                SearchBox.Focus();
                Keyboard.Focus(SearchBox);
                SwitchToChineseIme();
            }));
        }

        private void SwitchToChineseIme()
        {
            try
            {
                InputMethod.Current.ImeState = InputMethodState.On;
                InputMethod.Current.ImeConversionMode = ImeConversionModeValues.Native;
            }
            catch
            {
            }

            if (_hwnd == IntPtr.Zero) return;
            try
            {
                IntPtr hIMC = ImmGetContext(_hwnd);
                if (hIMC != IntPtr.Zero)
                {
                    ImmSetOpenStatus(hIMC, true);
                    ImmSetConversionStatus(hIMC, IME_CMODE_NATIVE | IME_CMODE_SYMBOL, 0);
                    ImmReleaseContext(_hwnd, hIMC);
                }

                IntPtr imeWnd = ImmGetDefaultIMEWnd(_hwnd);
                if (imeWnd != IntPtr.Zero)
                {
                    SendMessage(imeWnd, WM_IME_CONTROL, new IntPtr(IMC_SETOPENSTATUS), new IntPtr(1));
                    SendMessage(imeWnd, WM_IME_CONTROL, new IntPtr(IMC_SETCONVERSIONMODE), new IntPtr(IME_CMODE_NATIVE | IME_CMODE_SYMBOL));
                }
            }
            catch
            {
            }
        }

        private void ReturnFocusToAcad()
        {
            try
            {
                if (_acadHwnd != IntPtr.Zero)
                {
                    SetForegroundWindow(_acadHwnd);
                }
                else if (AcadApp.MainWindow != null)
                {
                    SetForegroundWindow(AcadApp.MainWindow.Handle);
                }
            }
            catch
            {
            }
        }

        private void CollapsedView_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            BeginAnimation(LeftProperty, null);
            BeginAnimation(TopProperty, null);
            _isDragging = true;
            _dragMoved = false;
            _dragStartScreen = PointToScreen(e.GetPosition(this));
            _dragStartLeft = Left;
            _dragStartTop = Top;
            CollapsedView.CaptureMouse();
        }

        private void CollapsedView_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_isDragging || e.LeftButton != MouseButtonState.Pressed) return;

            Point curScreen = PointToScreen(e.GetPosition(this));
            GetDpiScales(out double scaleX, out double scaleY);
            double dx = (curScreen.X - _dragStartScreen.X) * scaleX;
            double dy = (curScreen.Y - _dragStartScreen.Y) * scaleY;

            if (!_dragMoved && (Math.Abs(dx) > 4.0 || Math.Abs(dy) > 4.0))
            {
                _dragMoved = true;
            }

            if (_dragMoved)
            {
                Left = _dragStartLeft + dx;
                Top = _dragStartTop + dy;
            }
        }

        private void CollapsedView_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            bool wasMoved = _dragMoved;
            _isDragging = false;
            _dragMoved = false;
            if (CollapsedView.IsMouseCaptured) CollapsedView.ReleaseMouseCapture();

            if (wasMoved)
            {
                SaveCurrentOffset();
            }
            else
            {
                Expand();
            }
        }

        private void MenuResetPosition_Click(object sender, RoutedEventArgs e)
        {
            _hasCustomOffset = false;
            try { if (File.Exists(PositionConfigPath)) File.Delete(PositionConfigPath); } catch { }
            SyncPositionToAcad();
        }

        private void MenuRefreshIndex_Click(object sender, RoutedEventArgs e)
        {
            _indexer.RebuildIndex();
            RefreshIndexCountLabel();
        }

        private void MenuHideIsland_Click(object sender, RoutedEventArgs e)
        {
            Visibility = Visibility.Hidden;
        }

        private void OnWindowDeactivated(object sender, EventArgs e)
        {
            if (_isExpanded && !_isClosingCleanly)
            {
                Collapse(false);
            }
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            string q = SearchBox.Text;
            PlaceholderText.Visibility = string.IsNullOrEmpty(q) ? Visibility.Visible : Visibility.Collapsed;
            UpdateSearchResults(q);
        }

        private static double GetWidthForColumnCount(int colCount)
        {
            return colCount switch
            {
                <= 1 => 360.0,
                2 => 520.0,
                3 => 680.0,
                _ => 840.0
            };
        }

        private void SetActiveColumn(int colIndex)
        {
            if (_dynamicColumnLists.Count == 0)
            {
                _activeColumnIndex = 0;
                return;
            }

            if (colIndex < 0 || colIndex >= _dynamicColumnLists.Count) colIndex = 0;
            _activeColumnIndex = colIndex;

            var mutedBrush = new SolidColorBrush(Color.FromRgb(119, 119, 119));
            for (int i = 0; i < _dynamicColumnLists.Count; i++)
            {
                bool active = (i == colIndex);
                _dynamicColumnHeaders[i].Foreground = active ? Brushes.White : mutedBrush;
                if (!active)
                {
                    _dynamicColumnLists[i].SelectedIndex = -1;
                }
                else if (_dynamicColumnLists[i].Items.Count > 0 && _dynamicColumnLists[i].SelectedIndex < 0)
                {
                    _dynamicColumnLists[i].SelectedIndex = 0;
                }
            }
        }

        private void UpdateSearchResults(string query)
        {
            List<PluginColumnResult> columns = _indexer.SearchDynamicColumns(query, 8, 4);

            ColumnsHost.Children.Clear();
            ColumnsHost.ColumnDefinitions.Clear();
            _dynamicColumnLists.Clear();
            _dynamicColumnHeaders.Clear();

            if (columns.Count == 0)
            {
                bool isEmptySearch = string.IsNullOrWhiteSpace(query);
                EmptyHintText.Text = isEmptySearch
                    ? "暂无常用命令 · 输入中文或拼音首字母搜索使用后将自动常驻于此"
                    : "未找到匹配的插件功能或命令";
                EmptyHintText.Visibility = Visibility.Visible;
                _currentExpandedWidth = 460.0;
                _currentExpandedHeight = EmptyExpandedHeight;
                if (_isExpanded && (Math.Abs(Width - _currentExpandedWidth) > 2.0 || Math.Abs(Height - _currentExpandedHeight) > 2.0))
                {
                    AnimateSize(_currentExpandedWidth, _currentExpandedHeight);
                }
                return;
            }

            EmptyHintText.Visibility = Visibility.Collapsed;
            _currentExpandedWidth = GetWidthForColumnCount(columns.Count);
            _currentExpandedHeight = ExpandedHeight;
            if (_isExpanded && (Math.Abs(Width - _currentExpandedWidth) > 2.0 || Math.Abs(Height - _currentExpandedHeight) > 2.0))
            {
                AnimateSize(_currentExpandedWidth, _currentExpandedHeight);
            }

            Style listStyle = (Style)FindResource("IslandListStyle");
            var headerLineBrush = new SolidColorBrush(Color.FromRgb(38, 38, 38));
            var yahei = new FontFamily("Microsoft YaHei UI");

            for (int i = 0; i < columns.Count; i++)
            {
                if (i > 0)
                {
                    ColumnsHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
                }

                int gridCol = ColumnsHost.ColumnDefinitions.Count;
                ColumnsHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var colGrid = new Grid();
                colGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(24) });
                colGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(4) });
                colGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

                var headerBorder = new Border
                {
                    BorderBrush = headerLineBrush,
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Padding = new Thickness(6, 0, 6, 0)
                };
                var headerText = new TextBlock
                {
                    Text = $"{columns[i].CategoryName} ({columns[i].Items.Count})",
                    FontFamily = yahei,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                };
                headerBorder.Child = headerText;
                Grid.SetRow(headerBorder, 0);
                colGrid.Children.Add(headerBorder);

                int capturedIndex = i;
                var lb = new ListBox
                {
                    Style = listStyle,
                    ItemsSource = columns[i].Items
                };
                lb.GotFocus += (s, e) => SetActiveColumn(capturedIndex);
                lb.MouseLeftButtonUp += (s, e) =>
                {
                    if (lb.SelectedItem is PluginCommandItem item)
                    {
                        ExecuteSelectedCommand(item);
                    }
                };
                Grid.SetRow(lb, 2);
                colGrid.Children.Add(lb);

                Grid.SetColumn(colGrid, gridCol);
                ColumnsHost.Children.Add(colGrid);

                _dynamicColumnHeaders.Add(headerText);
                _dynamicColumnLists.Add(lb);
            }

            SetActiveColumn(_activeColumnIndex < _dynamicColumnLists.Count ? _activeColumnIndex : 0);
        }

        private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Collapse(true);
                return;
            }

            if (e.Key == Key.Tab && _dynamicColumnLists.Count > 1)
            {
                e.Handled = true;
                SetActiveColumn((_activeColumnIndex + 1) % _dynamicColumnLists.Count);
                return;
            }

            if (_dynamicColumnLists.Count == 0 || _activeColumnIndex >= _dynamicColumnLists.Count) return;

            ListBox activeList = _dynamicColumnLists[_activeColumnIndex];
            int count = activeList.Items.Count;

            if (e.Key == Key.Down)
            {
                e.Handled = true;
                if (count > 0)
                {
                    activeList.SelectedIndex = (activeList.SelectedIndex + 1) % count;
                    activeList.ScrollIntoView(activeList.SelectedItem);
                }
                return;
            }

            if (e.Key == Key.Up)
            {
                e.Handled = true;
                if (count > 0)
                {
                    int next = activeList.SelectedIndex - 1;
                    activeList.SelectedIndex = next < 0 ? count - 1 : next;
                    activeList.ScrollIntoView(activeList.SelectedItem);
                }
                return;
            }

            if (e.Key == Key.Delete && string.IsNullOrEmpty(SearchBox.Text))
            {
                e.Handled = true;
                if (activeList.SelectedItem is PluginCommandItem item && _indexer.RemoveUsage(item))
                {
                    UpdateSearchResults(SearchBox.Text);
                }
                return;
            }

            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                ExecuteSelectedCommand(activeList.SelectedItem as PluginCommandItem);
            }
        }

        private void BtnRemovePinned_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (sender is Button btn && btn.DataContext is PluginCommandItem item)
            {
                if (_indexer.RemoveUsage(item))
                {
                    UpdateSearchResults(SearchBox.Text);
                }
            }
        }

        private void ExecuteSelectedCommand(PluginCommandItem item)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.Macro))
            {
                Collapse(true);
                return;
            }

            _indexer.RecordUsage(item);
            string macroToRun = item.Macro;

            Collapse(true);

            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc != null)
                {
                    doc.SendStringToExecute(macroToRun + " ", true, false, false);
                }
            }
            catch
            {
            }
        }

        public void Shutdown()
        {
            _isClosingCleanly = true;
            _anchorTimer.Stop();
            Close();
        }
    }
}
