using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using DeskTodo.Core;

namespace DeskTodo.Views
{
    /// <summary>版本信息侧边抽屉：按新到旧叠放历次版本的发布内容。</summary>
    public partial class VersionDialog : Window, IDrawerPanel
    {
        private bool _closing;

        /// <summary>收起时滑入主界面后方所用的窗口位置。</summary>
        public double HideLeft { get; set; } = double.NaN;

        public VersionDialog()
        {
            InitializeComponent();
            VersionList.ItemsSource = AppVersion.History;
            PreviewKeyDown += Window_PreviewKeyDown;
        }

        /// <summary>从主界面背后向侧面滑出。</summary>
        public void SlideOpen(double fromLeft, double toLeft)
        {
            Left = fromLeft;
            var anim = new DoubleAnimation(fromLeft, toLeft, TimeSpan.FromMilliseconds(220))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            anim.Completed += (_, _) =>
            {
                if (_closing) return;
                BeginAnimation(LeftProperty, null);
                Left = toLeft;
            };
            BeginAnimation(LeftProperty, anim);
        }

        /// <summary>收起时滑回主界面后方，再真正关闭。</summary>
        public void CloseWithAnimation()
        {
            if (_closing) return;
            _closing = true;

            var target = double.IsNaN(HideLeft) ? Left : HideLeft;
            var anim = new DoubleAnimation(Left, target, TimeSpan.FromMilliseconds(170))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };
            anim.Completed += (_, _) =>
            {
                if (IsLoaded) Close();
            };
            BeginAnimation(LeftProperty, anim);
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            CloseWithAnimation();
            e.Handled = true;
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            CloseWithAnimation();
        }
    }
}