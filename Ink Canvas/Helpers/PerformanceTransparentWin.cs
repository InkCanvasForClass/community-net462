using Ink_Canvas.Windows.SettingsViews.Helpers;
using iNKORE.UI.WPF.Modern.Controls;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// Main-window base that can use WindowChrome for DWM-backed transparent rendering.
    /// </summary>
    public partial class PerformanceTransparentWin : Window
    {
        private readonly bool _useWindowChromeRendering;
        private readonly bool _dwmEnabled;
        private readonly bool _isWindows8OrGreater;
        private readonly bool _glassEnabled;
        private IntPtr _hwnd;
        private bool _transparentHitThrough;
        private bool _transparencyCleanedUp;

        // 光标位置感知的穿透：WS_EX_TRANSPARENT 是整窗生效的，需要保留可点 UI 时
        // 用低级鼠标钩子跟踪光标，在可交互区域内临时去掉它，移动出可交互区域后恢复。
        private IntPtr _mouseHook;
        private LowLevelMouseProc _mouseHookProc;
        private bool _cursorOverContent;
        private bool _mouseButtonDown;
        private readonly HashSet<int> _activeTouchIds = new HashSet<int>();
        private readonly HashSet<int> _activeStylusIds = new HashSet<int>();
        private DispatcherTimer _hitThroughTimer;
        private bool HasActiveContact => _mouseButtonDown || _activeTouchIds.Count > 0 || _activeStylusIds.Count > 0;

        protected virtual bool UseCursorAwareHitThrough => false;

        /// <summary>
        /// 有模态遮罩（ContentDialog / 内联确认框）时整窗必须保持可点击，不能被 WS_EX_TRANSPARENT 穿透。
        /// </summary>
        protected virtual bool HasBlockingOverlay() => ContentDialog.GetOpenDialog(this) != null;

        public bool IsUsingWindowChromeRendering => _useWindowChromeRendering && _dwmEnabled && _isWindows8OrGreater && _glassEnabled;

        public string TransparentHitTestState
            => $"chrome={IsUsingWindowChromeRendering} hwnd={_hwnd != IntPtr.Zero} passThrough={_transparentHitThrough}";

        public PerformanceTransparentWin() : this(preferChromeRendering: true)
        {
        }

        protected PerformanceTransparentWin(bool preferChromeRendering)
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;

            _dwmEnabled = DwmCompositionHelper.IsCompositionEnabled();
            // DWM/WindowChrome 局部渲染路径要求 Win8+ 且 DWM 开启（Win7 上保留软件透明回退）。
            _isWindows8OrGreater = Environment.OSVersion.Version >= new Version(6, 2);
            // GlassFrameThickness 需要 glass 启用，否则窗口还会渲染成不透明的白底。
            _glassEnabled = SystemParameters.IsGlassEnabled;
            _useWindowChromeRendering = preferChromeRendering
                && _dwmEnabled && _isWindows8OrGreater && _glassEnabled
                && SettingsManager.ReadEnableWindowChromeRendering();

            if (IsUsingWindowChromeRendering)
            {
                ConfigureWindowChromeRendering();
            }
            else
            {
                AllowsTransparency = true;
                Background = Brushes.Transparent;
            }

            SourceInitialized += PerformanceTransparentWin_SourceInitialized;

            // 触摸/笔在窗口可命中时同步穿透状态，并跟踪接触期间不恢复穿透，避免拖动中途被切走；
            // 窗口已处于穿透态时事件不会到达这里，由低级鼠标钩子与定时轮询兜底。
            PreviewStylusDown += (s, e) => BeginStylusContact(e);
            PreviewStylusMove += (s, e) => HandleStylusMove(e);
            PreviewStylusUp += (s, e) => EndStylusContact(e);
            LostStylusCapture += (s, e) => EndStylusContact(e);
            PreviewTouchDown += (s, e) => BeginTouchContact(e);
            PreviewTouchMove += (s, e) => HandleTouchMove(e);
            PreviewTouchUp += (s, e) => EndTouchContact(e);
            LostTouchCapture += (s, e) => EndTouchContact(e);

            LogHelper.WriteLogToFile(
                $"窗口渲染路径: {(IsUsingWindowChromeRendering ? "WindowChrome(DWM, GPU合成)" : "AllowsTransparency(软件合成回退)")}, " +
                $"设置启用={preferChromeRendering}, DWM启用={_dwmEnabled}, Win8+={_isWindows8OrGreater}, 玻璃启用={_glassEnabled}, " +
                $"RenderTier={RenderCapability.Tier >> 16}",
                LogHelper.LogType.Event);
        }

        private void ConfigureWindowChromeRendering()
        {
            WindowChrome.SetWindowChrome(this, new WindowChrome
            {
                GlassFrameThickness = WindowChrome.GlassFrameCompleteThickness,
                CaptionHeight = 0,
                CornerRadius = new CornerRadius(0),
                ResizeBorderThickness = new Thickness(0)
            });

            var root = new FrameworkElementFactory(typeof(Border));
            root.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));

            var decorator = new FrameworkElementFactory(typeof(AdornerDecorator));
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(UIElement.ClipToBoundsProperty, true);
            decorator.AppendChild(presenter);
            root.AppendChild(decorator);

            Template = new ControlTemplate
            {
                TargetType = typeof(Window),
                VisualTree = root
            };

            Background = Brushes.Transparent;
        }

        private void PerformanceTransparentWin_SourceInitialized(object sender, EventArgs e)
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            ApplyHitThroughExStyle();
            if (HwndSource.FromHwnd(_hwnd) is HwndSource source)
            {
                source.AddHook(WindowChromeStyleHook);
            }

            if (_transparentHitThrough)
            {
                EnsureMouseHook(true);
                EnsureHitThroughTimer(true);
                UpdateCursorAwareHitThrough(true);
            }
        }

        private IntPtr WindowChromeStyleHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmStyleChanging && (int)wParam == GwlExStyle)
            {
                // WPF 的 HwndTarget 会剥掉 WS_EX_LAYERED；WS_EX_TRANSPARENT 必须和 LAYERED
                // 同时存在才能真正跨进程穿透。
                var style = Marshal.PtrToStructure<StyleStruct>(lParam);
                style.StyleNew |= (int)WsExLayered;
                Marshal.StructureToPtr(style, lParam, false);
                handled = true;
                return IntPtr.Zero;
            }

            if (msg == (int)WindowMessage.NcHitTest && _transparentHitThrough
                && !HasBlockingOverlay())
            {
                var point = PointFromScreen(GetPointFromLParam(lParam));
                if (!ShouldHandleWindowChromeHitTest(point))
                {
                    handled = true;
                    return new IntPtr(HtTransparent);
                }
            }

            return IntPtr.Zero;
        }

        public void SetTransparentHitThrough()
        {
            if (_transparencyCleanedUp) return;
            _transparentHitThrough = true;
            if (UseCursorAwareHitThrough)
            {
                EnsureMouseHook(true);
                EnsureHitThroughTimer(true);
                UpdateCursorAwareHitThrough(true);
            }
            ApplyHitThroughExStyle();
        }

        public void SetTransparentNotHitThrough()
        {
            if (_transparencyCleanedUp) return;
            _transparentHitThrough = false;
            _cursorOverContent = false;
            _activeTouchIds.Clear();
            _activeStylusIds.Clear();
            EnsureMouseHook(false);
            EnsureHitThroughTimer(false);
            ApplyHitThroughExStyle();
        }

        internal void CleanupInputHooksForClose()
        {
            if (_transparencyCleanedUp) return;
            _transparencyCleanedUp = true;
            _transparentHitThrough = false;
            _cursorOverContent = false;
            _activeTouchIds.Clear();
            _activeStylusIds.Clear();
            _hwnd = IntPtr.Zero;
            ReleaseMouseHook();
            EnsureHitThroughTimer(false);
        }

        protected override void OnClosed(EventArgs e)
        {
            // Must run before heavy Closed handlers; a live WH_MOUSE_LL stalls system input if cleanup blocks.
            CleanupInputHooksForClose();
            base.OnClosed(e);
        }

        /// <summary>
        /// 给窗口加/去 WS_EX_TRANSPARENT，让点击/触摸穿透到其它进程的窗口。
        /// HTTRANSPARENT 只对同线程窗口有效，跨进程必须靠这个扩展样式。
        /// </summary>
        private void ApplyHitThroughExStyle()
        {
            if (_transparencyCleanedUp) return;
            if (_hwnd == IntPtr.Zero)
            {
                try { _hwnd = new WindowInteropHelper(this).Handle; }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            }
            if (_hwnd == IntPtr.Zero) return;

            try
            {
                long exStyle = GetWindowLongPtr(_hwnd, GwlExStyle).ToInt64();
                bool wantTransparent = _transparentHitThrough
                    && !HasBlockingOverlay()
                    && !(UseCursorAwareHitThrough && _cursorOverContent);
                long target = wantTransparent
                    ? exStyle | WsExTransparent
                    : exStyle & ~WsExTransparent;
                target |= WsExLayered;
                if (target == exStyle) return;

                SetWindowLongPtr(_hwnd, GwlExStyle, new IntPtr(target));
                // 改完扩展样式必须触发非客户区重算，系统才会刷新命中测试缓存。
                SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0,
                    SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        protected virtual bool ShouldHandleWindowChromeHitTest(Point windowPoint)
        {
            return InputHitTest(windowPoint) != null;
        }

        private void EnsureMouseHook(bool enable)
        {
            if (!UseCursorAwareHitThrough || _transparencyCleanedUp) return;

            try
            {
                if (enable)
                {
                    if (_mouseHook != IntPtr.Zero) return;
                    _mouseHookProc = MouseHookCallback;
                    _mouseHook = SetWindowsHookEx(WhMouseLl, _mouseHookProc, GetModuleHandle(null), 0);
                    if (_mouseHook == IntPtr.Zero)
                    {
                        LogHelper.WriteLogToFile(
                            $"[诊断] 光标命中钩子安装失败 err={Marshal.GetLastWin32Error()}",
                            LogHelper.LogType.Warning);
                    }
                }
                else
                {
                    ReleaseMouseHook();
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        private void ReleaseMouseHook()
        {
            var hook = _mouseHook;
            _mouseHook = IntPtr.Zero;
            _mouseHookProc = null;
            _mouseButtonDown = false;
            if (hook == IntPtr.Zero) return;

            try
            {
                if (!UnhookWindowsHookEx(hook))
                {
                    LogHelper.WriteLogToFile(
                        $"[Hook] Unhook mouse failed err={Marshal.GetLastWin32Error()}",
                        LogHelper.LogType.Warning);
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                try { HandleMouseHookMessage(wParam.ToInt32(), lParam); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            }

            return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        private void HandleMouseHookMessage(int msg, IntPtr lParam)
        {
            if (_transparencyCleanedUp || !_transparentHitThrough || !UseCursorAwareHitThrough || _hwnd == IntPtr.Zero)
            {
                return;
            }

            bool isDown = msg == WmLButtonDown || msg == WmRButtonDown || msg == WmMButtonDown;
            bool isUp = msg == WmLButtonUp || msg == WmRButtonUp || msg == WmMButtonUp;
            if (!isDown && !isUp && msg != WmMouseMove) return;

            var info = Marshal.PtrToStructure<MsllHookStruct>(lParam);
            var screenPoint = new Point(info.Pt.X, info.Pt.Y);

            if (isDown)
            {
                // 按下事件必须在返回前把样式切好，否则这次点击已经被判为穿透。
                UpdateCursorAwareHitThrough(true, screenPoint);
                _mouseButtonDown = true;
            }
            else if (isUp)
            {
                _mouseButtonDown = false;
            }
            else if (!_mouseButtonDown)
            {
                UpdateCursorAwareHitThrough(false, screenPoint);
            }
        }

        private void EnsureHitThroughTimer(bool enable)
        {
            if (!enable)
            {
                _hitThroughTimer?.Stop();
                _hitThroughTimer = null;
                return;
            }
            if (_transparencyCleanedUp || !UseCursorAwareHitThrough) return;
            if (_hitThroughTimer != null) return;

            _hitThroughTimer = new DispatcherTimer(DispatcherPriority.Input)
            {
                Interval = TimeSpan.FromMilliseconds(50)
            };
            _hitThroughTimer.Tick += (s, e) =>
            {
                if (!_transparentHitThrough || !IsVisible || HasActiveContact) return;
                UpdateCursorAwareHitThrough(false);
            };
            _hitThroughTimer.Start();
        }

        public void RefreshTransparentHitThroughState()
        {
            if (_transparencyCleanedUp || !_transparentHitThrough || !UseCursorAwareHitThrough) return;
            UpdateCursorAwareHitThrough(true);
        }

        private void BeginStylusContact(StylusEventArgs e)
        {
            if (_transparencyCleanedUp || !_transparentHitThrough) return;
            _activeStylusIds.Add(e.StylusDevice?.Id ?? 0);
            SetCursorOverContent(true, false);
        }

        private void EndStylusContact(StylusEventArgs e)
        {
            if (!_activeStylusIds.Remove(e.StylusDevice?.Id ?? 0)) return;
            if (!HasActiveContact) UpdateCursorAwareHitThrough(false);
        }

        private void HandleStylusMove(StylusEventArgs e)
        {
            UpdateHitThroughFromLocalPoint(e.GetPosition(this));
        }

        private void BeginTouchContact(TouchEventArgs e)
        {
            if (_transparencyCleanedUp || !_transparentHitThrough) return;
            _activeTouchIds.Add(e.TouchDevice.Id);
            SetCursorOverContent(true, false);
        }

        private void EndTouchContact(TouchEventArgs e)
        {
            if (!_activeTouchIds.Remove(e.TouchDevice.Id)) return;
            if (!HasActiveContact) UpdateCursorAwareHitThrough(false);
        }

        private void HandleTouchMove(TouchEventArgs e)
        {
            UpdateHitThroughFromLocalPoint(e.GetTouchPoint(this).Position);
        }

        private void UpdateHitThroughFromLocalPoint(Point windowPoint)
        {
            if (_transparencyCleanedUp || !_transparentHitThrough || !UseCursorAwareHitThrough || HasActiveContact) return;

            bool overContent = HasBlockingOverlay()
                || (windowPoint.X >= 0 && windowPoint.Y >= 0
                    && windowPoint.X <= ActualWidth && windowPoint.Y <= ActualHeight
                    && ShouldHandleWindowChromeHitTest(windowPoint));
            SetCursorOverContent(overContent, force: false);
        }

        private void UpdateCursorAwareHitThrough(bool force, Point? screenPoint = null)
        {
            if (_transparencyCleanedUp || !UseCursorAwareHitThrough || !IsLoaded || _hwnd == IntPtr.Zero) return;

            Point screen = screenPoint ?? GetCursorPosition();
            Point windowPoint;
            try { windowPoint = PointFromScreen(screen); }
            catch { return; }

            bool overContent = HasBlockingOverlay()
                || (windowPoint.X >= 0 && windowPoint.Y >= 0
                    && windowPoint.X <= ActualWidth && windowPoint.Y <= ActualHeight
                    && ShouldHandleWindowChromeHitTest(windowPoint));
            SetCursorOverContent(overContent, force);
        }

        private void SetCursorOverContent(bool overContent, bool force)
        {
            if (overContent != _cursorOverContent)
            {
                _cursorOverContent = overContent;
                ApplyHitThroughExStyle();
            }
            else if (force)
            {
                ApplyHitThroughExStyle();
            }
        }

        private static Point GetCursorPosition()
        {
            return GetCursorPos(out var pt) ? new Point(pt.X, pt.Y) : new Point(-1, -1);
        }

        private const int GwlExStyle = -20;
        private const long WsExLayered = 0x00080000L;
        private const long WsExTransparent = 0x00000020L;
        private const int HtTransparent = -1;
        private const int WmStyleChanging = 0x007C;
        private const int WhMouseLl = 14;
        private const int WmMouseMove = 0x0200;
        private const int WmLButtonDown = 0x0201;
        private const int WmLButtonUp = 0x0202;
        private const int WmRButtonDown = 0x0204;
        private const int WmRButtonUp = 0x0205;
        private const int WmMButtonDown = 0x0207;
        private const int WmMButtonUp = 0x0208;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpNoActivate = 0x0010;
        private const uint SwpFrameChanged = 0x0020;

        [StructLayout(LayoutKind.Sequential)]
        private struct StyleStruct
        {
            public int StyleOld;
            public int StyleNew;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MsllHookStruct
        {
            public NativePoint Pt;
            public int MouseData;
            public int Flags;
            public int Time;
            public IntPtr ExtraInfo;
        }

        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(
            int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetCursorPos(out NativePoint lpPoint);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(
            IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

        private enum WindowMessage
        {
            NcHitTest = 0x0084
        }

        private static Point GetPointFromLParam(IntPtr lParam)
        {
            var value = lParam.ToInt64();
            var x = unchecked((short)(value & 0xffff));
            var y = unchecked((short)((value >> 16) & 0xffff));
            return new Point(x, y);
        }

        private static IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex)
        {
            return IntPtr.Size == 8
                ? GetWindowLongPtr64(hWnd, nIndex)
                : new IntPtr(GetWindowLong32(hWnd, nIndex));
        }

        private static IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong)
        {
            return IntPtr.Size == 8
                ? SetWindowLongPtr64(hWnd, nIndex, dwNewLong)
                : new IntPtr(SetWindowLong32(hWnd, nIndex, dwNewLong.ToInt32()));
        }

        [DllImport("user32.dll", EntryPoint = "GetWindowLong", SetLastError = true)]
        private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr", SetLastError = true)]
        private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLong", SetLastError = true)]
        private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr", SetLastError = true)]
        private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
    }
}
