using System;
using System.Windows;
using System.Windows.Media;

namespace Ink_Canvas.Windows
{
    /// <summary>
    /// 左右侧栏专用窄条分层窗口，减少展开/收起动画时的全屏合成开销。
    /// </summary>
    internal sealed class SidePanelChromeWindow : ChromeWindowBase
    {
        private const double BandWidthDip = 120;

        private readonly bool _isRightSide;

        internal SidePanelChromeWindow(MainWindow owner, bool isRightSide) : base(owner)
        {
            _isRightSide = isRightSide;
        }

        protected override void GetBounds(
            int clientLeft, int clientTop, int clientWidth, int clientHeight,
            out int x, out int y, out int width, out int height)
        {
            double scale = 1;
            try
            {
                var dpi = VisualTreeHelper.GetDpi(OwnerWindow);
                if (dpi.DpiScaleX > 0) scale = dpi.DpiScaleX;
            }
            catch (Exception)
            {
            }

            int bandWidth = Math.Max(1, (int)Math.Ceiling(BandWidthDip * scale));
            x = _isRightSide ? clientLeft + clientWidth - bandWidth : clientLeft;
            y = clientTop;
            width = bandWidth;
            height = Math.Max(1, clientHeight);
        }
    }
}
