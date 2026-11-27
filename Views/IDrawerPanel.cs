namespace DeskTodo.Views
{
    /// <summary>从主界面侧边滑出的面板。</summary>
    public interface IDrawerPanel
    {
        /// <summary>收起时滑入主界面后方所用的窗口位置。</summary>
        double HideLeft { get; set; }

        void SlideOpen(double fromLeft, double toLeft);

        void CloseWithAnimation();
    }
}