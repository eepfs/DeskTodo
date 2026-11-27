using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using DeskTodo.Services;
using Microsoft.Win32;

namespace DeskTodo.Views
{
    /// <summary>设置侧边抽屉：查看和迁移应用数据目录。</summary>
    public partial class SettingsDialog : Window, IDrawerPanel
    {
        private bool _closing;

        /// <summary>收起时滑入主界面后方所用的窗口位置。</summary>
        public double HideLeft { get; set; } = double.NaN;

        public SettingsDialog()
        {
            InitializeComponent();
            PreviewKeyDown += Window_PreviewKeyDown;
            RefreshUi();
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

        private void RefreshUi()
        {
            DataDirBox.Text = Store.DataDir;
            DefaultHint.Text = "默认目录：" + Store.DefaultDataDir;
            ResetBtn.Visibility = Store.UsesDefaultDir ? Visibility.Collapsed : Visibility.Visible;
        }

        private async void Change_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog
            {
                Title = "选择应用数据目录",
                InitialDirectory = Directory.Exists(Store.DataDir) ? Store.DataDir : "",
                Multiselect = false
            };

            if (dialog.ShowDialog(this) != true) return;
            await ApplyDirectoryAsync(dialog.FolderName, false);
        }

        private async void Reset_Click(object sender, RoutedEventArgs e)
        {
            await ApplyDirectoryAsync(Store.DefaultDataDir, true);
        }

        private async Task ApplyDirectoryAsync(string target, bool overwrite)
        {
            SetBusy(true);
            ShowStatus("正在复制数据…", false);
            try
            {
                var changed = await Task.Run(() => Store.ChangeDataDir(target, overwrite));
                if (!IsLoaded) return;
                RefreshUi();
                ShowStatus(changed ? "已切换数据目录，现有数据已复制到新目录" : "已经是当前数据目录", false);
            }
            catch (Exception ex)
            {
                if (IsLoaded) ShowStatus("切换失败：" + ex.Message, true);
            }
            finally
            {
                if (IsLoaded) SetBusy(false);
            }
        }

        private void Open_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Directory.CreateDirectory(Store.DataDir);
                Process.Start(new ProcessStartInfo
                {
                    FileName = Store.DataDir,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                ShowStatus("无法打开目录：" + ex.Message, true);
            }
        }

        private void SetBusy(bool busy)
        {
            ChangeBtn.IsEnabled = !busy;
            OpenBtn.IsEnabled = !busy;
            ResetBtn.IsEnabled = !busy;
            Mouse.OverrideCursor = busy ? Cursors.Wait : null;
        }

        private void ShowStatus(string text, bool error)
        {
            StatusText.Text = text;
            StatusText.Foreground = (Brush)FindResource(error ? "B_Danger" : "B_Text2");
            StatusText.Visibility = Visibility.Visible;
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            CloseWithAnimation();
            e.Handled = true;
        }

        private void Done_Click(object sender, RoutedEventArgs e)
        {
            CloseWithAnimation();
        }
    }
}