namespace Ink_Canvas.Windows
{
    /// <summary>
    /// 浮动工具栏独立分层窗口，客户区与主窗口客户区完全重合。
    /// </summary>
    internal sealed class FloatingToolbarWindow : ChromeWindowBase
    {
        internal FloatingToolbarWindow(MainWindow owner) : base(owner)
        {
        }
    }
}
