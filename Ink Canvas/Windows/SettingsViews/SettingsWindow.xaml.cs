using Ink_Canvas.Helpers;
using Ink_Canvas.Properties;
using Ink_Canvas.Windows.SettingsViews.Pages;
using iNKORE.UI.WPF.Modern.Common.IconKeys;
using iNKORE.UI.WPF.Modern.Controls;
using iNKORE.UI.WPF.Modern.Media.Animation;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Navigation;
using MessageBox = iNKORE.UI.WPF.Modern.Controls.MessageBox;
using Screen = System.Windows.Forms.Screen;

namespace Ink_Canvas.Windows.SettingsViews
{
    public partial class SettingsWindow : Window
    {
        private Dictionary<string, Type> _pageTypes;
        private readonly Dictionary<string, object> _pages = new Dictionary<string, object>();
        private readonly Dictionary<string, RoutedEventHandler> _pageLoadedHandlers = new Dictionary<string, RoutedEventHandler>();
        private readonly HashSet<string> _injectedPages = new HashSet<string>();
        private readonly HashSet<string> _indexedPageTags = new HashSet<string>();
        private bool _preloadStarted;
        private readonly Dictionary<string, Ink_Canvas.Plugins.PluginInfo> _pluginPages = new Dictionary<string, Ink_Canvas.Plugins.PluginInfo>();

        /// <summary>搜索/收藏索引增量构建完成后触发，供页面刷新收藏列表。</summary>
        public event Action SearchIndexReady;

        // 保存窗口原始位置和大小
        private double _originalLeft;
        private double _originalTop;
        private double _originalWidth;
        private double _originalHeight;

        // 标记窗口是否曾经最大化过
        private bool _wasMaximized = false;

        private bool _isNavigating = false;
        private bool _updateBadgeDismissed = false;
        private bool _allowClose = false;
        private bool _loadedOnce = false;
        private bool _suppressAutoCenter = false;

        public SettingsWindow()
        {
            InitializeComponent();

            System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(controlsSearchBox, true);

            ApplyCurrentTheme();
            global::Ink_Canvas.Helpers.WindowBackdropHelper.Apply(this, Helpers.SettingsManager.Settings);

            // 初始化内置页面映射
            _pageTypes = new Dictionary<string, Type>
            {
                { "HomePage", typeof(HomePage) },
                { "HomeDashboardPage", typeof(HomeDashboardPage) },
                { "StartupPage", typeof(StartupPage) },
                { "UpdatePage", typeof(UpdatePage) },
                { "HotkeyPage", typeof(HotkeyPage) },
                { "DisplayPage", typeof(DisplayPage) },
                { "ScreenTouchPage", typeof(ScreenTouchPage) },
                { "PrivacyPage", typeof(PrivacyPage) },
                { "SecurityPage", typeof(SecurityPage) },
                { "LinkageControlsPage", typeof(LinkageControlsPage) },
                { "FloatingBarPage", typeof(FloatingBarPage) },
                { "MiniWhiteboardPage", typeof(MiniWhiteboardPage) },
                { "BoardPage", typeof(BoardPage) },
                { "BoardCanvasPage", typeof(BoardCanvasPage) },
                { "InkRecognitionPage", typeof(InkRecognitionPage) },
                { "BoothPage", typeof(BoothPage) },
                { "RollCallPage", typeof(RollCallPage) },
                { "TimerPage", typeof(TimerPage) },
                { "MagnifierPage", typeof(MagnifierPage) },
                { "NotificationCenterPage", typeof(NotificationCenterPage) },
                { "AutoFoldPage", typeof(AutoFoldPage) },
                { "AutomationWorkflowPage", typeof(AutomationWorkflowPage) },
                { "PPTSyncPage", typeof(PPTSyncPage) },
                { "LinkageSourcesPage", typeof(LinkageSourcesPage) },
                { "PerformancePage", typeof(PerformancePage) },
                { "ConfigPage", typeof(ConfigPage) },
                { "SyncPage", typeof(SyncPage) },
                { "StoragePage", typeof(StoragePage) },
                { "SavesManagerPage", typeof(SavesManagerPage) },
                { "DebugPage", typeof(DebugPage) },
                { "FriendlyLinksPage", typeof(FriendlyLinksPage) },
                { "AboutPage", typeof(AboutPage) },
                { "FavouritesPage", typeof(FavouritesPage) },
                { "Settings", typeof(SettingsPage) },
                { "PluginPage", typeof(PluginPage) },
                { "PluginSettingsPage", typeof(PluginSettingsPage) }
            };

            // 默认选中首页（页面在首次 Loaded 时导航，避免 Show 前重复解析页面）
            if (NavigationViewControl.MenuItems.Count > 0)
            {
                NavigationViewControl.SelectedItem = NavigationViewControl.MenuItems[0];
                NavigationViewControl.Header = NavStrings.Nav_Home;
            }

            UpdateAppTitleBarMargin();

            this.Loaded += (sender, e) =>
            {
                if (_loadedOnce) return;
                _loadedOnce = true;

                if (!_suppressAutoCenter) SetMaxSizeAndCenter();
                RegisterDpiChangedListener();

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    NavigateToPage("HomeDashboardPage");
                    NavigationViewControl.SelectedItem = NavigationViewControl.MenuItems[0];
                    NavigationViewControl.Header = NavStrings.Nav_Home;

                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        LoadPluginSettingsPages();
                        UpdateUpdateBadgeVisibility();
                        UpdateAnnouncementUnreadBadge();
                        // 绑定设置窗口中的 ToggleSwitch 本地化文本
                        Ink_Canvas.Helpers.LocalizationHelper.BindToggleSwitchesInWindow(this);
                    }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                }), System.Windows.Threading.DispatcherPriority.Normal);

                StartPreload();
            };

            // 关闭改为隐藏以复用窗口：解析/渲染/JIT 只付一次，消除"每次打开都卡"
            this.Closing += (sender, e) =>
            {
                if (_allowClose) return;
                e.Cancel = true;
                Hide();
            };

            AnnouncementService.UnreadCountChanged += UpdateAnnouncementUnreadBadge;

            this.Closed += (sender, e) =>
            {
                AnnouncementService.UnreadCountChanged -= UpdateAnnouncementUnreadBadge;
                UnregisterDpiChangedListener();
                _pages.Clear();
                _pageTypes.Clear();
            };

            this.TouchUp += (s, e) => ShowCursor(true);
            this.MouseEnter += (s, e) => ShowCursor(true);
            this.Activated += (s, e) => ShowCursor(true);

            this.StateChanged += (sender, e) =>
            {
                if (this.WindowState == WindowState.Maximized)
                {
                    _originalLeft = this.Left;
                    _originalTop = this.Top;
                    _originalWidth = this.Width;
                    _originalHeight = this.Height;
                    _wasMaximized = true;
                    this.MaxWidth = double.PositiveInfinity;
                    this.MaxHeight = double.PositiveInfinity;
                }
                else if (this.WindowState == WindowState.Normal && _wasMaximized)
                {
                    this.Left = _originalLeft;
                    this.Top = _originalTop;
                    this.Width = _originalWidth;
                    this.Height = _originalHeight;
                    _wasMaximized = false;
                    SetMaxSizeOnly();
                }
                else if (this.WindowState == WindowState.Normal)
                {
                    SetMaxSizeOnly();
                }
                UpdateAppTitleBarMargin();
            };

            this.SizeChanged += (sender, e) =>
            {
                if (NavigationViewControl.DisplayMode == NavigationViewDisplayMode.Minimal)
                {
                    UpdateAppTitleBarMargin();
                }
            };
        }

        public void RefreshTheme()
        {
            ApplyCurrentTheme();
            global::Ink_Canvas.Helpers.WindowBackdropHelper.Apply(this, Helpers.SettingsManager.Settings);
        }

        /// <summary>真正关闭窗口（应用退出/复用清理时调用），绕过"关闭改为隐藏"逻辑。</summary>
        public void CloseForReal()
        {
            _allowClose = true;
            Close();
        }

        /// <summary>预热模式：窗口移屏外、不自动居中、不激活，预热首渲染但不打扰用户。</summary>
        public void SetPrewarmMode(bool on)
        {
            _suppressAutoCenter = on;
        }

        /// <summary>复用已隐藏的窗口：刷新主题并复位到目标页面。</summary>
        public void PrepareForReuse(string pageTag = null)
        {
            _suppressAutoCenter = false;
            try { SetMaxSizeAndCenter(); } catch { }
            try { RefreshTheme(); } catch { }
            UpdateUpdateBadgeVisibility();
            UpdateAnnouncementUnreadBadge();

            string tag = string.IsNullOrEmpty(pageTag) ? "HomeDashboardPage" : pageTag;
            NavigateToPage(tag);
        }

        public void ApplyWindowBackdrop(string backdropName)
        {
            global::Ink_Canvas.Helpers.WindowBackdropHelper.Apply(this, backdropName);
        }

        private void ApplyCurrentTheme()
        {
            try
            {
                int themeIndex = Helpers.SettingsManager.Settings.Appearance.Theme;
                var elementTheme = themeIndex switch
                {
                    0 => iNKORE.UI.WPF.Modern.ElementTheme.Light,
                    1 => iNKORE.UI.WPF.Modern.ElementTheme.Dark,
                    _ => IsSystemThemeLight() ? iNKORE.UI.WPF.Modern.ElementTheme.Light : iNKORE.UI.WPF.Modern.ElementTheme.Dark,
                };
                iNKORE.UI.WPF.Modern.ThemeManager.SetRequestedTheme(this, elementTheme);
            }
            catch { }
        }

        private static bool IsSystemThemeLight()
        {
            try
            {
                using (var themeKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (themeKey?.GetValue("AppsUseLightTheme") is int v) return v == 1;
                }
            }
            catch { }
            return false;
        }

        #region 修复触摸屏鼠标指针消失问题

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern int ShowCursor(bool bShow);
        #endregion

        #region 高DPI/多屏自适应窗口控制

        /// <summary>
        /// 获取当前窗口所在屏幕的工作区尺寸（DIP单位）
        /// </summary>
        private void GetWorkAreaSize(out double workAreaWidthDip, out double workAreaHeightDip, out double screenLeftDip, out double screenTopDip)
        {
            // 1. 获取窗口当前所在屏幕
            var windowHandle = new WindowInteropHelper(this).Handle;
            var currentScreen = Screen.FromHandle(windowHandle);
            var workingArea = currentScreen.WorkingArea;
            var screenBounds = currentScreen.Bounds;

            // 2. 获取当前窗口的DPI缩放因子
            var source = PresentationSource.FromVisual(this);
            double dpiScaleX = 1.0;
            double dpiScaleY = 1.0;

            if (source?.CompositionTarget != null)
            {
                dpiScaleX = source.CompositionTarget.TransformToDevice.M11;
                dpiScaleY = source.CompositionTarget.TransformToDevice.M22;
            }

            // 3. 物理像素 → WPF设备无关像素(DIP)转换
            workAreaWidthDip = workingArea.Width / dpiScaleX;
            workAreaHeightDip = workingArea.Height / dpiScaleY;
            screenLeftDip = screenBounds.Left / dpiScaleX;
            screenTopDip = screenBounds.Top / dpiScaleY;
        }

        private void SetMaxSizeAndCenter()
        {
            if (!this.IsLoaded) return;

            GetWorkAreaSize(out double workAreaWidthDip, out double workAreaHeightDip, out double screenLeftDip, out double screenTopDip);

            // 设置窗口最大尺寸
            this.MaxWidth = workAreaWidthDip;
            this.MaxHeight = workAreaHeightDip;

            // 窗口在当前屏幕居中（解决副屏居中跑偏问题）
            this.Left = screenLeftDip + (workAreaWidthDip - this.ActualWidth) / 2;
            this.Top = screenTopDip + (workAreaHeightDip - this.ActualHeight) / 2;
        }

        private void SetMaxSizeOnly()
        {
            if (!this.IsLoaded) return;

            GetWorkAreaSize(out double workAreaWidthDip, out double workAreaHeightDip, out _, out _);

            // 只设置窗口最大尺寸，不改变窗口位置
            this.MaxWidth = workAreaWidthDip;
            this.MaxHeight = workAreaHeightDip;
        }

        #region DPI/系统缩放变化监听
        private HwndSource _hwndSource;
        private void RegisterDpiChangedListener()
        {
            _hwndSource = PresentationSource.FromVisual(this) as HwndSource;
            _hwndSource?.AddHook(DpiChangedWndProc);
        }

        private void UnregisterDpiChangedListener()
        {
            _hwndSource?.RemoveHook(DpiChangedWndProc);
            _hwndSource = null;
        }

        private IntPtr DpiChangedWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_DPICHANGED = 0x02E0;
            // 系统DPI/缩放变化时自动重新计算窗口参数
            if (msg == WM_DPICHANGED)
            {
                SetMaxSizeAndCenter();
                handled = true;
            }
            return IntPtr.Zero;
        }
        #endregion
        #endregion

        #region 导航逻辑优化（含页面缓存）
        private void OnNavigationViewSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
        {
            if (_isNavigating)
            {
                return;
            }

            if (args.IsSettingsSelected)
            {
                NavigateToPage("Settings");
                NavigationViewControl.Header = NavStrings.Settings_Title;
                return;
            }

            // 处理普通导航项
            if (args.SelectedItem is NavigationViewItem selectedItem)
            {
                string tag = selectedItem.Tag as string;
                if (!string.IsNullOrEmpty(tag) && _pageTypes.ContainsKey(tag))
                {
                    Ink_Canvas.Plugins.PluginInfo pluginInfo = null;
                    _pluginPages.TryGetValue(tag, out pluginInfo);

                    object cachedPage = null;
                    _pages.TryGetValue(tag, out cachedPage);

                    if (cachedPage == null || rootFrame.Content != cachedPage)
                    {
                        NavigateToPage(tag, pluginInfo);
                    }
                    else if (cachedPage is PluginSettingsPage pluginSettingsPage && pluginInfo != null)
                    {
                        pluginSettingsPage.CurrentPlugin = pluginInfo;
                    }
                    NavigationViewControl.Header = selectedItem.Content;
                }
            }
        }

        /// <summary>打开设置页；PageTag#ElementName 可定位到合并页面内的指定区域。</summary>
        public void NavigateToPage(string pageTag, Ink_Canvas.Plugins.PluginInfo pluginInfo = null)
        {
            if (string.IsNullOrEmpty(pageTag)) return;
            string targetName = null;
            int separator = pageTag.IndexOf('#');
            if (separator >= 0)
            {
                targetName = pageTag.Substring(separator + 1);
                pageTag = pageTag.Substring(0, separator);
            }

            if (!_pageTypes.TryGetValue(pageTag, out Type pageType))
            {
                LogHelper.WriteLogToFile($"SettingsWindow: NavigateToPage 找不到页面类型 [{pageTag}]，已注册: [{string.Join(", ", _pageTypes.Keys)}]", LogHelper.LogType.Warning);
                return;
            }

            try
            {
                _isNavigating = true;

                if (!_pages.TryGetValue(pageTag, out var cachedPage))
                {
                    cachedPage = Activator.CreateInstance(pageType);
                    _pages.Add(pageTag, cachedPage);
                }

                if (cachedPage is PluginSettingsPage pluginSettingsPage && pluginInfo != null)
                {
                    pluginSettingsPage.CurrentPlugin = pluginInfo;
                }

                HookFavouriteStarsInjection(cachedPage, pageTag);

                rootFrame.NavigationUIVisibility = NavigationUIVisibility.Hidden;
                rootFrame.RemoveBackEntry();
                rootFrame.Navigate(cachedPage, targetName,
                    Helpers.SettingsManager.Settings.Performance.IsSettingsNavigationAnimationEnabled
                        ? new EntranceNavigationTransitionInfo() : new SuppressNavigationTransitionInfo());
                rootFrame.RemoveBackEntry();
            }
            catch (Exception ex)
            {
                var detail = ex.ToString();
                if (ex.InnerException != null)
                {
                    detail += "\nInnerException:\n" + ex.InnerException;
                }

                Ink_Canvas.Helpers.LogHelper.WriteLogToFile($"SettingsWindow: 导航到 {pageTag} 异常: {detail}", Ink_Canvas.Helpers.LogHelper.LogType.Error);
                MessageBox.Show(string.Format(NavStrings.Nav_NavigateError, ex.InnerException?.Message ?? ex.Message), NavStrings.Nav_Error, MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _isNavigating = false;
            }
        }

        /// <summary>
        /// 页面成为当前内容且 Loaded 后，注入全量收藏星标（每页仅一次）。
        /// </summary>
        private void HookFavouriteStarsInjection(object cachedPage, string pageTag)
        {
            if (pageTag == "FavouritesPage") return;
            if (!(cachedPage is FrameworkElement pageFe)) return;

            if (_pageLoadedHandlers.TryGetValue(pageTag, out var oldHandler))
            {
                pageFe.Loaded -= oldHandler;
            }

            RoutedEventHandler handler = null;
            handler = (s, e) =>
            {
                ((FrameworkElement)s).Loaded -= handler;
                if (!_injectedPages.Add(pageTag)) return;
                Ink_Canvas.Windows.SettingsViews.Helpers.SettingsTags.InjectStarsIntoPage((FrameworkElement)s, pageTag);
            };
            _pageLoadedHandlers[pageTag] = handler;
            pageFe.Loaded += handler;
        }

        private void OnNavigationViewBackRequested(NavigationView sender, NavigationViewBackRequestedEventArgs args)
        {
            if (rootFrame.Content is SavesManagerPage savesManager) savesManager.NavigateBack();
            else if (rootFrame.CanGoBack)
                rootFrame.GoBack(Helpers.SettingsManager.Settings.Performance.IsSettingsNavigationAnimationEnabled
                    ? new EntranceNavigationTransitionInfo() : new SuppressNavigationTransitionInfo());
        }

        private void OnRootFrameNavigated(object sender, NavigationEventArgs e)
        {
            bool wasNavigating = _isNavigating;
            try
            {
                // 同步导航时只阻止 SelectionChanged 回跳，不跳过本次 Navigated。
                _isNavigating = true;
                string pageTag = _pages.FirstOrDefault(kvp => ReferenceEquals(kvp.Value, e.Content)).Key;
                if (e.Content is SettingsPage)
                {
                    NavigationViewControl.SelectedItem = NavigationViewControl.SettingsItem;
                    NavigationViewControl.Header = NavStrings.Settings_Title;
                }
                else if (pageTag != null)
                {
                    var targetItem = FindNavigationViewItemByTag(pageTag == "HomePage" ? "HomeDashboardPage" : pageTag);
                    if (e.Content is SavesManagerPage) targetItem = FindNavigationViewItemByTag("StoragePage");
                    if (targetItem != null)
                    {
                        NavigationViewControl.SelectedItem = targetItem;
                        NavigationViewControl.Header = targetItem.Content;
                    }
                    if (e.Content is SavesManagerPage savesManager)
                    {
                        NavigationViewControl.Header = savesManager.TakeNavigationHeader();
                    }
                    if (pageTag == "UpdatePage")
                    {
                        _updateBadgeDismissed = true;
                        UpdateUpdateBadgeVisibility();
                    }
                }
            }
            finally
            {
                _isNavigating = wasNavigating;
            }

            ApplySmoothScrollingToPage(e.Content as FrameworkElement);
            if (e.ExtraData is string targetName && e.Content is FrameworkElement page)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (rootFrame.Content == page && page.FindName(targetName) is FrameworkElement target)
                        target.BringIntoView();
                }), System.Windows.Threading.DispatcherPriority.Background);
            }
        }

        private void ApplySmoothScrollingToPage(FrameworkElement root)
        {
            if (root == null) return;

            var queue = new Queue<DependencyObject>();
            if (root is DependencyObject rootDep) queue.Enqueue(rootDep);

            while (queue.Count > 0)
            {
                var current = queue.Dequeue();

                if (current is ScrollViewer sv)
                {
                    sv.PanningMode = PanningMode.VerticalOnly;
                    sv.PanningDeceleration = 0.001;
                    sv.PanningRatio = 1;
                    sv.ManipulationBoundaryFeedback += (s, e) => e.Handled = true;
                }

                var children = LogicalTreeHelper.GetChildren(current);
                foreach (var child in children)
                {
                    if (child is DependencyObject childDep)
                        queue.Enqueue(childDep);
                }
            }
        }

        private void NavigationViewControl_DisplayModeChanged(NavigationView sender, NavigationViewDisplayModeChangedEventArgs args)
        {
            UpdateAppTitleBarMargin(sender);
        }

        private void UpdateAppTitleBarMargin()
        {
            UpdateAppTitleBarMargin(NavigationViewControl);
        }

        private void UpdateAppTitleBarMargin(NavigationView sender)
        {
            Thickness currMargin = AppTitleBar.Margin;
            if (sender.DisplayMode == NavigationViewDisplayMode.Minimal)
            {
                AppTitleBar.Margin = new Thickness((sender.CompactPaneLength * 2), currMargin.Top, currMargin.Right, currMargin.Bottom);

                // 当窗口宽度非常小时，隐藏图标和应用设置文字
                if (this.ActualWidth < 400)
                {
                    AppTitle.Visibility = Visibility.Collapsed;
                }
                else
                {
                    AppTitle.Visibility = Visibility.Visible;
                }
            }
            else
            {
                AppTitleBar.Margin = new Thickness(sender.CompactPaneLength, currMargin.Top, currMargin.Right, currMargin.Bottom);
                AppTitle.Visibility = Visibility.Visible;
            }
            AppTitleBar.Visibility = sender.PaneDisplayMode == NavigationViewPaneDisplayMode.Top ? Visibility.Collapsed : Visibility.Visible;
        }

        private NavigationViewItem FindNavigationViewItemByTag(string tag)
        {
            NavigationViewItem FindItem(System.Collections.IEnumerable items)
            {
                foreach (var item in items)
                {
                    if (!(item is NavigationViewItem navItem)) continue;
                    if (navItem.Tag as string == tag) return navItem;
                    var child = FindItem(navItem.MenuItems);
                    if (child != null)
                    {
                        navItem.IsExpanded = true;
                        return child;
                    }
                }
                return null;
            }
            return FindItem(NavigationViewControl.MenuItems) ?? FindItem(NavigationViewControl.FooterMenuItems);
        }
        #endregion

        #region 搜索框逻辑优化

        private sealed class SearchEntry
        {
            public string Text;
            public string PageTag;
            public string PropertyPath;
            public WeakReference<FrameworkElement> Target;
        }

        public sealed class FavouriteEntry
        {
            public string PropertyPath;
            public string Header;
            public string PageTag;
            public string PageTitle;
            public WeakReference<FrameworkElement> Target;
        }

        private List<SearchEntry> _searchIndex;
        private bool _indexBuilt;
        private bool _indexBuilding;
        private bool _navEntriesIndexed;

        /// <summary>
        /// 只在后台增量构建索引，绝不在 UI 线程同步实例化全部页面（那是打开设置卡顿的根因）。
        /// 静态项（导航项 + 插件项）即时可用；卡片项由 <see cref="PreloadAllPagesAsync"/> 逐页构建。
        /// </summary>
        private void EnsureSearchIndexBuilt()
        {
            EnsureStaticIndexEntries();
            if (_indexBuilt || _indexBuilding) return;
            StartPreload();
        }

        /// <summary>
        /// 索引入口：各触发点只需调用此方法，内部保证只启动一次。
        /// </summary>
        private void EnsureStaticIndexEntries()
        {
            if (_searchIndex == null) _searchIndex = new List<SearchEntry>(256);
            if (_navEntriesIndexed) return;
            _navEntriesIndexed = true;

            foreach (var item in GetAllNavigationItems())
            {
                var text = item.Content?.ToString();
                var tag = item.Tag as string;
                if (!string.IsNullOrWhiteSpace(text) && !string.IsNullOrEmpty(tag))
                {
                    _searchIndex.Add(new SearchEntry { Text = text.Trim(), PageTag = tag });
                }
            }

            // 插件项由 LoadPluginSettingsPages 在插件加载后单独补入（此时插件尚未加载）
        }

        private void CollectEntriesFromPage(DependencyObject root, string pageTag)
        {
            // 卡片身份与星标注入使用同一遍历，保证收藏匹配一致
            var entries = Ink_Canvas.Windows.SettingsViews.Helpers.SettingsTags.EnumerateCardIdentities(root, pageTag);
            var identities = new Dictionary<FrameworkElement, string>();
            foreach (var entry in entries)
            {
                identities[entry.Element] = entry.Identity;
            }

            var covered = new HashSet<FrameworkElement>();
            foreach (var node in EnumerateLogicalDescendants(root))
            {
                string header = null;
                FrameworkElement target = node as FrameworkElement;

                if (node is Ink_Canvas.Controls.LabeledSettingsCard lsc)
                {
                    header = lsc.Header;
                }
                else if (node is iNKORE.UI.WPF.Modern.Controls.SettingsCard sc)
                {
                    header = sc.Header?.ToString();
                }
                else if (node is iNKORE.UI.WPF.Modern.Controls.SettingsExpander se)
                {
                    header = se.Header?.ToString();
                }

                if (!string.IsNullOrWhiteSpace(header) && target != null)
                {
                    covered.Add(target);
                    string propertyPath = null;
                    identities.TryGetValue(target, out propertyPath);

                    _searchIndex.Add(new SearchEntry
                    {
                        Text = header.Trim(),
                        PageTag = pageTag,
                        PropertyPath = propertyPath,
                        Target = new WeakReference<FrameworkElement>(target)
                    });
                }
            }

            // 枚举中含、但不在逻辑树中的卡（组顶行模板卡、折叠组内子项）也要进索引，
            // 否则收藏/深链定位不到这些行。
            foreach (var entry in entries)
            {
                if (covered.Contains(entry.Element)) continue;
                string header = null;
                if (entry.Element is Ink_Canvas.Controls.LabeledSettingsCard lsc2)
                {
                    header = lsc2.Header;
                }
                else if (entry.Element is iNKORE.UI.WPF.Modern.Controls.SettingsCard sc2)
                {
                    header = sc2.Header?.ToString();
                }
                else if (entry.Element is iNKORE.UI.WPF.Modern.Controls.SettingsExpander se2)
                {
                    header = se2.Header?.ToString();
                }
                if (string.IsNullOrWhiteSpace(header)) continue;

                covered.Add(entry.Element);
                _searchIndex.Add(new SearchEntry
                {
                    Text = header.Trim(),
                    PageTag = pageTag,
                    PropertyPath = entry.Identity,
                    Target = new WeakReference<FrameworkElement>(entry.Element)
                });
            }
        }

        private static IEnumerable<DependencyObject> EnumerateLogicalDescendants(DependencyObject root)
        {
            if (root == null) yield break;
            var stack = new Stack<DependencyObject>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                var node = stack.Pop();
                yield return node;
                foreach (var child in LogicalTreeHelper.GetChildren(node))
                {
                    if (child is DependencyObject d) stack.Push(d);
                }
            }
        }

        private void NavigateToSearchEntry(SearchEntry entry)
        {
            if (entry == null) return;

            NavigateToPage(entry.PageTag);

            if (entry.Target != null && entry.Target.TryGetTarget(out var fe))
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try { fe.BringIntoView(); } catch { }
                }), System.Windows.Threading.DispatcherPriority.Background);
            }
        }

        private void OnControlsSearchBoxQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
        {
            EnsureSearchIndexBuilt();

            string raw = (args.ChosenSuggestion as string) ?? args.QueryText;
            if (string.IsNullOrWhiteSpace(raw)) return;

            string query = raw.Trim();

            var entry = _searchIndex.FirstOrDefault(e => e.Text.Equals(query, StringComparison.OrdinalIgnoreCase))
                        ?? _searchIndex.FirstOrDefault(e => e.Text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);

            NavigateToSearchEntry(entry);
        }

        /// <summary>
        /// 获取用户收藏的设置项（供收藏夹页展示）。
        /// </summary>
        public List<FavouriteEntry> GetFavouriteEntries()
        {
            EnsureSearchIndexBuilt();
            var result = new List<FavouriteEntry>();
            var stale = new System.Collections.Generic.List<string>();
            foreach (var path in global::Ink_Canvas.Helpers.SettingsTagResolver.GetFavouritePaths())
            {
                var entry = _searchIndex.FirstOrDefault(e =>
                    !string.IsNullOrEmpty(e.PropertyPath) &&
                    string.Equals(e.PropertyPath, path, StringComparison.OrdinalIgnoreCase));
                if (entry == null)
                {
                    // 身份规则演进后旧收藏可能已失配，静默清理，避免永久残留脏数据。
                    // 索引未构建完成时不下此结论，否则会把尚未入索引的收藏清空。
                    if (_indexBuilt) stale.Add(path);
                    continue;
                }

                string pageTitle = FindNavigationViewItemByTag(entry.PageTag)?.Content?.ToString() ?? entry.PageTag;
                result.Add(new FavouriteEntry
                {
                    PropertyPath = path,
                    Header = entry.Text,
                    PageTag = entry.PageTag,
                    PageTitle = pageTitle,
                    Target = entry.Target,
                });
            }

            if (stale.Count > 0)
            {
                var favs = Helpers.SettingsManager.Settings?.FavouriteSettings;
                if (favs != null)
                {
                    foreach (var p in stale) favs.RemoveAll(x => string.Equals(x, p, StringComparison.OrdinalIgnoreCase));
                    Helpers.SettingsManager.SaveSettingsToFile();
                }
            }
            return result;
        }

        /// <summary>
        /// 跳转到收藏夹中的某个设置项所在页面并滚动到该卡片。
        /// </summary>
        public void NavigateToFavourite(string propertyPath)
        {
            if (string.IsNullOrEmpty(propertyPath)) return;
            EnsureSearchIndexBuilt();
            var entry = _searchIndex.FirstOrDefault(e =>
                !string.IsNullOrEmpty(e.PropertyPath) &&
                string.Equals(e.PropertyPath, propertyPath, StringComparison.OrdinalIgnoreCase));
            NavigateToSearchEntry(entry);
        }

        /// <summary>
        /// 深链跳转：定位到指定页面内某个设置项（PropertyPath 身份）并滚动到该卡片。
        /// </summary>
        public void NavigateToEntry(string pageTag, string propertyPath)
        {
            if (string.IsNullOrEmpty(propertyPath)) return;
            EnsureSearchIndexBuilt();
            var entry = _searchIndex.FirstOrDefault(e =>
                !string.IsNullOrEmpty(e.PageTag) &&
                !string.IsNullOrEmpty(e.PropertyPath) &&
                string.Equals(e.PageTag, pageTag, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(e.PropertyPath, propertyPath, StringComparison.OrdinalIgnoreCase));
            if (entry == null)
            {
                entry = _searchIndex.FirstOrDefault(e =>
                    !string.IsNullOrEmpty(e.PropertyPath) &&
                    string.Equals(e.PropertyPath, propertyPath, StringComparison.OrdinalIgnoreCase));
            }

            if (entry != null)
            {
                NavigateToSearchEntry(entry);
                return;
            }

            // 索引未命中时兜底：至少打开目标页面
            if (!string.IsNullOrEmpty(pageTag) && _pageTypes.ContainsKey(pageTag))
            {
                NavigateToPage(pageTag);
            }
        }

        private void OnControlsSearchBoxTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;

            EnsureSearchIndexBuilt();

            string query = sender.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(query))
            {
                sender.ItemsSource = null;
                return;
            }

            var suggestions = _searchIndex
                .Where(e => e.Text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                .Select(e => e.Text)
                .Distinct()
                .Take(50)
                .ToList();

            sender.ItemsSource = suggestions;
        }

        // 统一获取所有导航项（主菜单+子菜单+底部菜单）
        private List<NavigationViewItem> GetAllNavigationItems()
        {
            var items = new List<NavigationViewItem>();
            void AddItems(System.Collections.IEnumerable source)
            {
                foreach (var item in source)
                {
                    if (!(item is NavigationViewItem navItem)) continue;
                    items.Add(navItem);
                    AddItems(navItem.MenuItems);
                }
            }
            AddItems(NavigationViewControl.MenuItems);
            AddItems(NavigationViewControl.FooterMenuItems);
            return items;
        }

        private void LoadPluginSettingsPages()
        {
            try
            {
                var pluginManager = Ink_Canvas.Plugins.PluginManager.Instance;
                var plugins = pluginManager.Plugins;

                foreach (var plugin in plugins)
                {
                    var settingsView = plugin.Instance.GetSettingsView();
                    if (settingsView != null)
                    {
                        var pageTag = string.Format("PluginSettings_{0}", plugin.Id);

                        _pageTypes[pageTag] = typeof(PluginSettingsPage);
                        _pluginPages[pageTag] = plugin;

                        var navItem = new NavigationViewItem
                        {
                            Content = string.Format(NavStrings.Nav_PluginSettingsFormat, plugin.Name),
                            Tag = pageTag
                        };

                        navItem.Icon = new FontIcon
                        {
                            Icon = FluentSystemIcons.Settings_20_Regular,
                            FontSize = 16,
                            RenderTransformOrigin = new Point(0.5, 0.5),
                            RenderTransform = new System.Windows.Media.ScaleTransform(1.25, 1.25)
                        };

                        NavigationViewControl.MenuItems.Add(navItem);

                        // 插件项补入搜索索引（静态索引入口可能早于插件加载执行）
                        _searchIndex?.Add(new SearchEntry
                        {
                            Text = string.Format(NavStrings.Nav_PluginSettingsFormat, plugin.Name),
                            PageTag = pageTag
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(string.Format(NavStrings.Nav_LoadPluginSettingsFailed, ex.Message));
            }
        }
        #endregion

        public NavigationView GetNavigationView()
        {
            return NavigationViewControl;
        }

        /// <summary>只启动一次后台预加载/索引构建。</summary>
        private void StartPreload()
        {
            if (_preloadStarted) return;
            _preloadStarted = true;
            _indexBuilding = true;
            _ = PreloadAllPagesAsync();
        }

        private async System.Threading.Tasks.Task PreloadAllPagesAsync()
        {
            await System.Threading.Tasks.Task.Delay(1000);

            EnsureStaticIndexEntries();

            try
            {
                var tags = _pageTypes.Keys.ToList();
                int count = 0;
                foreach (var tag in tags)
                {
                    if (!_pageTypes.TryGetValue(tag, out var type))
                        continue;
                    if (type == typeof(PluginSettingsPage))
                        continue;

                    try
                    {
                        if (!_pages.TryGetValue(tag, out var page))
                        {
                            page = Activator.CreateInstance(type);
                            _pages[tag] = page;
                        }

                        // 顺手构建卡片索引（绝不在打开窗口的那一帧同步做完）
                        if (_indexedPageTags.Add(tag) && tag != "Settings" && tag != "FavouritesPage"
                            && page is FrameworkElement feRoot)
                        {
                            if (!feRoot.IsLoaded)
                            {
                                try { feRoot.ApplyTemplate(); } catch { }
                            }
                            CollectEntriesFromPage(feRoot, tag);
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine(string.Format(NavStrings.Nav_PreloadPageFailed, tag, ex.Message));
                    }

                    // 每加载一页后让出 UI 线程，防止阻塞心跳定时器
                    if (++count % 3 == 0)
                    {
                        await System.Threading.Tasks.Task.Delay(50);
                    }
                    else
                    {
                        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(string.Format(NavStrings.Nav_PreloadPagesFailed, ex.Message));
            }

            _indexBuilt = true;
            _indexBuilding = false;
            SearchIndexReady?.Invoke();
        }

        public void UpdateUpdateBadgeVisibility()
        {
            try
            {
                var mainWindow = Application.Current.Windows.OfType<MainWindow>().FirstOrDefault();
                bool hasUpdate = mainWindow != null && !string.IsNullOrEmpty(mainWindow.AvailableLatestVersion);
                var item = FindNavigationViewItemByTag("UpdatePage");
                var badge = item?.InfoBadge;
                if (badge != null)
                {
                    badge.Visibility = (hasUpdate && !_updateBadgeDismissed) ? Visibility.Visible : Visibility.Collapsed;
                }
            }
            catch { }
        }

        public void UpdateAnnouncementUnreadBadge()
        {
            Dispatcher.InvokeAsync(() =>
            {
                try
                {
                    var count = AnnouncementService.GetUnreadCount(Helpers.SettingsManager.Settings);
                    if (AnnouncementUnreadInfoBadge != null)
                    {
                        AnnouncementUnreadInfoBadge.Value = count;
                        AnnouncementUnreadInfoBadge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
                    }
                }
                catch { }
            });
        }
    }
}
