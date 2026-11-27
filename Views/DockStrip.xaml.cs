using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace DeskTodo.Views
{
    public enum DockEdge
    {
        None,
        Left,
        Right,
        Top,
        Bottom
    }

    /// <summary>贴边收起后停留在屏幕边缘的窄提示条，显示各优先级待办数量。</summary>
    public partial class DockStripWindow : Window
    {
        public event EventHandler? HoverEnter;
        public event EventHandler? HoverLeave;
        public event EventHandler? Clicked;

        public DockEdge Edge { get; private set; } = DockEdge.None;

        public DockStripWindow()
        {
            InitializeComponent();
        }

        public void Configure(DockEdge edge)
        {
            Edge = edge;

            var vertical = edge == DockEdge.Left || edge == DockEdge.Right;
            Blocks.Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal;
            Width = vertical ? 36 : 96;
            Height = vertical ? 96 : 36;

            StripShell.CornerRadius = edge switch
            {
                DockEdge.Left => new CornerRadius(0, 10, 10, 0),
                DockEdge.Right => new CornerRadius(10, 0, 0, 10),
                DockEdge.Top => new CornerRadius(0, 0, 10, 10),
                DockEdge.Bottom => new CornerRadius(10, 10, 0, 0),
                _ => new CornerRadius(10)
            };
        }

        public void SetCounts(int high, int medium, int low)
        {
            HighCount.Text = Compact(high);
            MidCount.Text = Compact(medium);
            LowCount.Text = Compact(low);

            HighBlock.Opacity = high > 0 ? 1 : 0.4;
            MidBlock.Opacity = medium > 0 ? 1 : 0.4;
            LowBlock.Opacity = low > 0 ? 1 : 0.4;

            StripShell.ToolTip = $"待办 高 {high} · 中 {medium} · 低 {low}（悬停展开）";
        }

        private static string Compact(int n) => n > 9 ? "9+" : Math.Max(0, n).ToString();

        private void Window_MouseEnter(object sender, MouseEventArgs e)
        {
            HoverEnter?.Invoke(this, EventArgs.Empty);
        }

        private void Window_MouseLeave(object sender, MouseEventArgs e)
        {
            HoverLeave?.Invoke(this, EventArgs.Empty);
        }

        private void Window_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            Clicked?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }
    }
}