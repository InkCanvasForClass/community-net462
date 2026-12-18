namespace Ink_Canvas.Windows
{
    /// <summary>
    /// 屏幕边缘 chrome 独立分层窗口（PPT 翻页、时间胶囊、快捷面板、通知、快抽按钮）。
    /// </summary>
    internal sealed class ScreenChromeWindow : ChromeWindowBase
    {
        internal ScreenChromeWindow(MainWindow owner) : base(owner)
        {
        }
    }
}
