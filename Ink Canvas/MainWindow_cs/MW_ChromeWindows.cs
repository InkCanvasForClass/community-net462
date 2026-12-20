using Ink_Canvas.Helpers;
using Ink_Canvas.Windows;
using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Ink_Canvas
{
    /// <summary>
    /// 浮动栏、侧边栏与屏幕边缘 chrome 的独立分层窗口桥接。
    /// 只搬视树，坐标仍相对主窗口客户区。
    /// </summary>
    public partial class MainWindow
    {
        private FloatingToolbarWindow _floatingToolbarWindow;
        private ScreenChromeWindow _screenChromeWindow;
        private SidePanelChromeWindow _leftSidePanelChromeWindow;
        private SidePanelChromeWindow _rightSidePanelChromeWindow;

        private DependencyPropertyDescriptor _chromeTopmostDescriptor;
        private EventHandler _chromeTopmostChangedHandler;
        private DependencyPropertyDescriptor _leftSideVisibilityDescriptor;
        private EventHandler _leftSideVisibilityChangedHandler;
        private HwndSource _chromeOwnerHwndSource;
        private Window _observedSettingsWindow;
        private bool _chromeZOrderAssertPending;
        private bool _chromeWindowsInitialized;
        private bool _chromeWindowsDisposed;

        internal void InitializeChromeWindows()
        {
            if (_chromeWindowsInitialized || _chromeWindowsDisposed) return;

            _floatingToolbarWindow = new FloatingToolbarWindow(this);
            _screenChromeWindow = new ScreenChromeWindow(this);
            _leftSidePanelChromeWindow = new SidePanelChromeWindow(this, isRightSide: false);
            _rightSidePanelChromeWindow = new SidePanelChromeWindow(this, isRightSide: true);

            WindowTopmostManager.ExcludeWindow(_floatingToolbarWindow);
            WindowTopmostManager.ExcludeWindow(_screenChromeWindow);
            WindowTopmostManager.ExcludeWindow(_leftSidePanelChromeWindow);
            WindowTopmostManager.ExcludeWindow(_rightSidePanelChromeWindow);

            _floatingToolbarWindow.ShowOwned();
            _screenChromeWindow.ShowOwned();
            _leftSidePanelChromeWindow.ShowOwned();
            _rightSidePanelChromeWindow.ShowOwned();

            AdoptChromeElements();
            AttachChromeWindowHooks();
            _chromeWindowsInitialized = true;
        }

        private void AdoptChromeElements()
        {
            AdoptChromeElement(FloatingbarUIForInkReplay, _floatingToolbarWindow.RootGrid);
            AdoptChromeElement(GridForFloatingBarDraging, _floatingToolbarWindow.RootGrid);

            AdoptChromeElement(LeftBottomPanelForPPTNavigation, _screenChromeWindow.RootGrid);
            AdoptChromeElement(RightBottomPanelForPPTNavigation, _screenChromeWindow.RootGrid);
            AdoptChromeElement(LeftSidePanelForPPTNavigation, _screenChromeWindow.RootGrid);
            AdoptChromeElement(RightSidePanelForPPTNavigation, _screenChromeWindow.RootGrid);
            AdoptChromeElement(PPTTimeCapsuleContainer, _screenChromeWindow.RootGrid);
            AdoptChromeElement(PPTQuickPanelContainer, _screenChromeWindow.RootGrid);
            AdoptChromeElement(DynamicNotification, _screenChromeWindow.RootGrid);
            AdoptChromeElement(QuickDrawFloatingButton, _screenChromeWindow.RootGrid);

            AdoptChromeElement(LeftSidePanel, _leftSidePanelChromeWindow.RootGrid);
            AdoptChromeElement(LeftUnFoldButtonQuickPanel, _leftSidePanelChromeWindow.RootGrid);
            AdoptChromeElement(RightSidePanel, _rightSidePanelChromeWindow.RootGrid);
            AdoptChromeElement(RightUnFoldButtonQuickPanel, _rightSidePanelChromeWindow.RootGrid);

            // RightSidePanel 原来通过 ElementName 绑定 LeftSidePanel.Visibility，跨窗口后改为代码同步。
            if (RightSidePanel != null)
            {
                BindingOperations.ClearBinding(RightSidePanel, UIElement.VisibilityProperty);
                if (LeftSidePanel != null)
                {
                    RightSidePanel.Visibility = LeftSidePanel.Visibility;
                    _leftSideVisibilityDescriptor = DependencyPropertyDescriptor.FromProperty(
                        UIElement.VisibilityProperty, typeof(UIElement));
                    _leftSideVisibilityChangedHandler = (s, e) => SyncRightSidePanelVisibility();
                    _leftSideVisibilityDescriptor?.AddValueChanged(LeftSidePanel, _leftSideVisibilityChangedHandler);
                }
            }
        }

        private void AdoptChromeElement(UIElement element, Panel targetRoot)
        {
            if (element == null || targetRoot == null) return;

            try
            {
                var parent = (element as FrameworkElement)?.Parent as Panel
                             ?? VisualTreeHelper.GetParent(element) as Panel;
                if (parent == null)
                {
                    LogHelper.WriteLogToFile(
                        $"[Chrome] 找不到 {element.GetType().Name} 的原父容器，跳过迁移",
                        LogHelper.LogType.Warning);
                    return;
                }

                if (ReferenceEquals(parent, targetRoot)) return;

                parent.Children.Remove(element);
                targetRoot.Children.Add(element);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"[Chrome] 迁移控件 {element.GetType().Name} 失败: {ex.Message}",
                    LogHelper.LogType.Warning);
            }
        }

        private void SyncRightSidePanelVisibility()
        {
            if (LeftSidePanel != null && RightSidePanel != null)
            {
                RightSidePanel.Visibility = LeftSidePanel.Visibility;
            }
        }

        private void AttachChromeWindowHooks()
        {
            LocationChanged += (s, e) => SyncAllChromeWindowBounds();
            SizeChanged += (s, e) => SyncAllChromeWindowBounds();
            DpiChanged += (s, e) => SyncAllChromeWindowBounds();
            StateChanged += (s, e) => SyncChromeWindowsVisibility();
            IsVisibleChanged += (s, e) => SyncChromeWindowsVisibility();
            PreviewMouseDown += (s, e) => HandleChromeOutsideClick(e.OriginalSource as DependencyObject);

            _chromeTopmostDescriptor = DependencyPropertyDescriptor.FromProperty(
                Window.TopmostProperty, typeof(Window));
            _chromeTopmostChangedHandler = (s, e) => SyncChromeWindowsTopmost();
            _chromeTopmostDescriptor?.AddValueChanged(this, _chromeTopmostChangedHandler);

            InstallChromeOwnerZOrderGuard();
        }

        internal void ObserveSettingsWindow(Window settingsWindow)
        {
            if (settingsWindow == null || ReferenceEquals(_observedSettingsWindow, settingsWindow)) return;

            DetachObservedSettingsWindow();
            _observedSettingsWindow = settingsWindow;
            settingsWindow.IsVisibleChanged += SettingsWindow_IsVisibleChanged;
            settingsWindow.StateChanged += SettingsWindow_StateChanged;
            settingsWindow.Closed += SettingsWindow_Closed;
            SyncAllChromeWindowBounds();
        }

        private void DetachObservedSettingsWindow()
        {
            if (_observedSettingsWindow == null) return;
            _observedSettingsWindow.IsVisibleChanged -= SettingsWindow_IsVisibleChanged;
            _observedSettingsWindow.StateChanged -= SettingsWindow_StateChanged;
            _observedSettingsWindow.Closed -= SettingsWindow_Closed;
            _observedSettingsWindow = null;
        }

        private void SettingsWindow_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            SyncAllChromeWindowBounds();
        }

        private void SettingsWindow_StateChanged(object sender, EventArgs e)
        {
            SyncAllChromeWindowBounds();
        }

        private void SettingsWindow_Closed(object sender, EventArgs e)
        {
            if (ReferenceEquals(_observedSettingsWindow, sender))
                DetachObservedSettingsWindow();
            SyncAllChromeWindowBounds();
        }

        internal IntPtr GetSettingsWindowZOrderAnchor()
        {
            if (_settingsWindow == null || !_settingsWindow.IsVisible
                || _settingsWindow.WindowState == WindowState.Minimized
                || _settingsWindow.Topmost != Topmost)
            {
                return IntPtr.Zero;
            }

            try { return new WindowInteropHelper(_settingsWindow).Handle; }
            catch { return IntPtr.Zero; }
        }

        private void SyncChromeWindowsVisibility()
        {
            if (!_chromeWindowsInitialized || _chromeWindowsDisposed) return;

            bool show = IsVisible && WindowState != WindowState.Minimized;
            foreach (var window in GetChromeWindows())
            {
                if (window == null) continue;
                if (show) window.ShowOwned();
                else window.HideOwned();
            }

            if (show) SyncAllChromeWindowBounds();
        }

        private void SyncAllChromeWindowBounds()
        {
            if (!_chromeWindowsInitialized || _chromeWindowsDisposed) return;

            foreach (var window in GetChromeWindows())
            {
                if (window == null || window.Visibility != Visibility.Visible) continue;
                window.SyncToOwnerBounds();
                window.EnsureAboveOwner();
            }
        }

        private void SyncChromeWindowsTopmost()
        {
            if (!_chromeWindowsInitialized || _chromeWindowsDisposed) return;

            foreach (var window in GetChromeWindows())
            {
                if (window == null) continue;
                if (window.Topmost != Topmost) window.Topmost = Topmost;
                window.EnsureAboveOwner();
            }
        }

        internal void SyncChromeWindowsNoActivate()
        {
            if (!_chromeWindowsInitialized || _chromeWindowsDisposed) return;

            foreach (var window in GetChromeWindows())
            {
                window?.SyncNoActivateFromOwner();
            }
        }

        private ChromeWindowBase[] GetChromeWindows()
        {
            return new ChromeWindowBase[]
            {
                _floatingToolbarWindow,
                _screenChromeWindow,
                _leftSidePanelChromeWindow,
                _rightSidePanelChromeWindow
            };
        }

        private void InstallChromeOwnerZOrderGuard()
        {
            if (_chromeOwnerHwndSource != null) return;

            if (PresentationSource.FromVisual(this) is HwndSource source)
            {
                _chromeOwnerHwndSource = source;
                _chromeOwnerHwndSource.AddHook(ChromeOwnerZOrderHook);
            }
            else
            {
                SourceInitialized += (s, e) => InstallChromeOwnerZOrderGuard();
            }
        }

        private IntPtr ChromeOwnerZOrderHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WmActivate = 0x0006;
            const int WmWindowPosChanged = 0x0047;

            if (_chromeWindowsDisposed) return IntPtr.Zero;

            if (msg == WmActivate || msg == WmWindowPosChanged)
            {
                QueueChromeZOrderAssert();
            }

            return IntPtr.Zero;
        }

        private void QueueChromeZOrderAssert()
        {
            if (_chromeZOrderAssertPending || _chromeWindowsDisposed) return;
            _chromeZOrderAssertPending = true;

            Dispatcher.BeginInvoke(new Action(() =>
            {
                _chromeZOrderAssertPending = false;
                if (_chromeWindowsDisposed) return;
                foreach (var window in GetChromeWindows())
                {
                    if (window != null && window.Visibility == Visibility.Visible)
                        window.EnsureAboveOwner();
                }
            }), DispatcherPriority.Input);
        }

        /// <summary>
        /// 点击其他 chrome 区域时收起已展开的 PPT 预览；跨窗口后 Window.GetWindow 已不再指向主窗口。
        /// </summary>
        internal void HandleChromeOutsideClick(DependencyObject source)
        {
            if (PresentationLink?.ExpandedPreviewPosition == null) return;

            if (source != null)
            {
                var bars = new[]
                {
                    LeftBottomPanelForPPTNavigation,
                    RightBottomPanelForPPTNavigation,
                    LeftSidePanelForPPTNavigation,
                    RightSidePanelForPPTNavigation
                };
                foreach (var bar in bars)
                {
                    if (bar != null && IsDescendantOf(source, bar)) return;
                }
            }

            CollapseAllPPTNavBarPreviews();
        }

        internal void HandleChromeMouseWheel(MouseWheelEventArgs e)
        {
            Window_MouseWheel(this, e);
        }

        private void DisposeChromeWindows()
        {
            if (_chromeWindowsDisposed) return;
            _chromeWindowsDisposed = true;

            if (_chromeTopmostDescriptor != null && _chromeTopmostChangedHandler != null)
            {
                _chromeTopmostDescriptor.RemoveValueChanged(this, _chromeTopmostChangedHandler);
            }
            _chromeTopmostDescriptor = null;
            _chromeTopmostChangedHandler = null;

            if (_leftSideVisibilityDescriptor != null && _leftSideVisibilityChangedHandler != null && LeftSidePanel != null)
            {
                _leftSideVisibilityDescriptor.RemoveValueChanged(LeftSidePanel, _leftSideVisibilityChangedHandler);
            }
            _leftSideVisibilityDescriptor = null;
            _leftSideVisibilityChangedHandler = null;

            if (_chromeOwnerHwndSource != null)
            {
                _chromeOwnerHwndSource.RemoveHook(ChromeOwnerZOrderHook);
                _chromeOwnerHwndSource = null;
            }

            DetachObservedSettingsWindow();

            CloseChromeWindow(_floatingToolbarWindow);
            CloseChromeWindow(_screenChromeWindow);
            CloseChromeWindow(_leftSidePanelChromeWindow);
            CloseChromeWindow(_rightSidePanelChromeWindow);
            _floatingToolbarWindow = null;
            _screenChromeWindow = null;
            _leftSidePanelChromeWindow = null;
            _rightSidePanelChromeWindow = null;
        }

        private static void CloseChromeWindow(Window window)
        {
            if (window == null) return;
            try { window.Close(); }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Chrome] Close chrome window failed: {ex.Message}", LogHelper.LogType.Warning);
            }
        }
    }
}
