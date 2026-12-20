using Ink_Canvas.Helpers;
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;

namespace Ink_Canvas.Windows
{
    /// <summary>
    /// 独立的透明 chrome 窗口：与主窗口客户区对齐，靠分层窗口 alpha=0 实现空白区域穿透。
    /// </summary>
    internal abstract class ChromeWindowBase : PerformanceTransparentWin
    {
        internal readonly MainWindow OwnerWindow;
        internal Grid RootGrid { get; }

        private IntPtr _hwnd;
        private HwndSource _hwndSource;

        protected ChromeWindowBase(MainWindow owner) : base(preferChromeRendering: false)
        {
            OwnerWindow = owner;
            WindowStartupLocation = WindowStartupLocation.Manual;
            ShowActivated = false;
            ShowInTaskbar = false;
            Left = -10000;
            Top = -10000;
            Width = 1;
            Height = 1;

            SetBinding(ForegroundProperty, new Binding(nameof(Foreground)) { Source = owner });
            SetBinding(FontFamilyProperty, new Binding(nameof(FontFamily)) { Source = owner });

            // 与主窗口 XAML 一致：关闭触摸/笔的按压菜单与手势反馈，避免抢走第一次点击。
            SetValue(Stylus.IsPressAndHoldEnabledProperty, false);
            SetValue(Stylus.IsFlicksEnabledProperty, false);
            SetValue(Stylus.IsTapFeedbackEnabledProperty, false);
            SetValue(Stylus.IsTouchFeedbackEnabledProperty, false);

            RootGrid = new Grid { Background = null };
            Content = RootGrid;

            RootGrid.PreviewMouseDown += (s, e) =>
            {
                OwnerWindow.HandleAutoCollapseOnMouseDown(e);
                OwnerWindow.HandleChromeOutsideClick(e.OriginalSource as DependencyObject);
            };
            RootGrid.MouseWheel += (s, e) => OwnerWindow.HandleChromeMouseWheel(e);

            SourceInitialized += OnChromeSourceInitialized;
            DpiChanged += (s, e) => SyncToOwnerBounds();
        }

        private void OnChromeSourceInitialized(object sender, EventArgs e)
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            if (_hwnd == IntPtr.Zero) return;

            const int WsExToolWindow = 0x00000080;
            int exStyle = NativeWindowHelper.GetWindowLong(_hwnd, NativeWindowHelper.GWL_EXSTYLE);
            NativeWindowHelper.SetWindowLong(
                _hwnd,
                NativeWindowHelper.GWL_EXSTYLE,
                exStyle | WsExToolWindow);
            SyncNoActivateFromOwner();

            _hwndSource = HwndSource.FromHwnd(_hwnd);
            _hwndSource?.AddHook(ChromeWindowHook);
        }

        /// <summary>
        /// 跟随主窗口的无焦点模式：主窗口可激活时 chrome 窗口也可激活，移入的控件才能拿到键盘焦点；
        /// 主窗口无焦点时 chrome 同样不抢焦点。
        /// </summary>
        internal void SyncNoActivateFromOwner()
        {
            if (_hwnd == IntPtr.Zero) return;

            var ownerHwnd = new WindowInteropHelper(OwnerWindow).Handle;
            if (ownerHwnd == IntPtr.Zero) return;

            bool noActivate = SettingsViews.Helpers.WindowSettingsHelper.IsTemporarilyDisablingNoFocusMode
                || (NativeWindowHelper.GetWindowLong(ownerHwnd, NativeWindowHelper.GWL_EXSTYLE)
                    & NativeWindowHelper.WS_EX_NOACTIVATE) != 0;
            int exStyle = NativeWindowHelper.GetWindowLong(_hwnd, NativeWindowHelper.GWL_EXSTYLE);
            int target = noActivate
                ? exStyle | NativeWindowHelper.WS_EX_NOACTIVATE
                : exStyle & ~NativeWindowHelper.WS_EX_NOACTIVATE;
            if (target != exStyle)
            {
                NativeWindowHelper.SetWindowLong(_hwnd, NativeWindowHelper.GWL_EXSTYLE, target);
            }
        }

        private IntPtr ChromeWindowHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WmGetMinMaxInfo = 0x0024;
            if (msg == WmGetMinMaxInfo)
            {
                var info = Marshal.PtrToStructure<MinMaxInfo>(lParam);
                info.MaxSize.X = 30000;
                info.MaxSize.Y = 30000;
                info.MaxTrackSize.X = 30000;
                info.MaxTrackSize.Y = 30000;
                Marshal.StructureToPtr(info, lParam, false);
                handled = true;
                return IntPtr.Zero;
            }
            return IntPtr.Zero;
        }

        internal void ShowOwned()
        {
            if (Owner != OwnerWindow) Owner = OwnerWindow;
            if (Topmost != OwnerWindow.Topmost) Topmost = OwnerWindow.Topmost;
            if (Visibility != Visibility.Visible) Show();
            SyncNoActivateFromOwner();
            SyncToOwnerBounds();
            EnsureAboveOwner();
        }

        internal void HideOwned()
        {
            if (Visibility == Visibility.Visible) Hide();
        }

        internal void SyncToOwnerBounds()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            var ownerHwnd = new WindowInteropHelper(OwnerWindow).Handle;
            if (hwnd == IntPtr.Zero || ownerHwnd == IntPtr.Zero) return;
            if (!GetClientRect(ownerHwnd, out var client)) return;

            var origin = new NativePoint();
            if (!ClientToScreen(ownerHwnd, ref origin)) return;

            int clientWidth = Math.Max(1, client.Right - client.Left);
            int clientHeight = Math.Max(1, client.Bottom - client.Top);
            GetBounds(origin.X, origin.Y, clientWidth, clientHeight, out int x, out int y, out int width, out int height);

            const uint SwpNoZOrder = 0x0004;
            NativeWindowHelper.SetWindowPos(
                hwnd, IntPtr.Zero, x, y, width, height,
                SwpNoZOrder | NativeWindowHelper.SWP_NOACTIVATE | NativeWindowHelper.SWP_NOOWNERZORDER);
        }

        protected virtual void GetBounds(
            int clientLeft, int clientTop, int clientWidth, int clientHeight,
            out int x, out int y, out int width, out int height)
        {
            x = clientLeft;
            y = clientTop;
            width = clientWidth;
            height = clientHeight;
        }

        internal void EnsureAboveOwner()
        {
            if (!IsVisible) return;

            var hwnd = new WindowInteropHelper(this).Handle;
            var ownerHwnd = new WindowInteropHelper(OwnerWindow).Handle;
            if (hwnd == IntPtr.Zero || ownerHwnd == IntPtr.Zero) return;

            if (Topmost != OwnerWindow.Topmost) Topmost = OwnerWindow.Topmost;

            var settingsHwnd = OwnerWindow.GetSettingsWindowZOrderAnchor();
            IntPtr hwndInsertAfter;
            if (settingsHwnd != IntPtr.Zero)
            {
                hwndInsertAfter = settingsHwnd;
            }
            else
            {
                // 统一插到主窗口紧邻上方窗口的下面（紧贴主窗口上方）。
                // 置顶模式下这样也会自然落在已打开弹层（PopupManager 将其置于主窗口上方）的下面，
                // 不会用 HWND_TOPMOST 盖住弹层。
                bool ownerTopmost = OwnerWindow.Topmost;
                var above = GetWindow(ownerHwnd, GwHwndPrev);
                bool aboveMatchesBand = above != IntPtr.Zero
                    && ((NativeWindowHelper.GetWindowLong(above, NativeWindowHelper.GWL_EXSTYLE)
                        & NativeWindowHelper.WS_EX_TOPMOST) != 0) == ownerTopmost;
                hwndInsertAfter = aboveMatchesBand
                    ? above
                    : ownerTopmost
                        ? NativeWindowHelper.HWND_TOPMOST
                        : IntPtr.Zero;
            }

            NativeWindowHelper.SetWindowPos(
                hwnd,
                hwndInsertAfter,
                0, 0, 0, 0,
                NativeWindowHelper.SWP_NOSIZE | NativeWindowHelper.SWP_NOMOVE
                | NativeWindowHelper.SWP_NOACTIVATE | NativeWindowHelper.SWP_NOOWNERZORDER);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WinPoint
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MinMaxInfo
        {
            public WinPoint Reserved;
            public WinPoint MaxSize;
            public WinPoint MaxPosition;
            public WinPoint MinTrackSize;
            public WinPoint MaxTrackSize;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetClientRect(IntPtr hWnd, out NativeRect lpRect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ClientToScreen(IntPtr hWnd, ref NativePoint lpPoint);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        private const uint GwHwndPrev = 3;
    }
}
