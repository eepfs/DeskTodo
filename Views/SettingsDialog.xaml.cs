using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using DeskTodo.Services;
using Microsoft.Win32;
using Path = System.IO.Path;

namespace DeskTodo.Views
{
    /// <summary>设置侧边抽屉：管理多个应用数据目录并切换活动目录。</summary>
    public partial class SettingsDialog : Window, IDrawerPanel
    {
        private bool _closing;
        private bool _busy;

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
            DirList.Children.Clear();
            foreach (var dir in Store.KnownDataDirs)
            {
                DirList.Children.Add(CreateDirRow(
                    dir,
                    Store.IsActiveDataDir(dir),
                    Store.IsDefaultDataDir(dir),
                    Directory.Exists(dir)));
            }
        }

        private Border CreateDirRow(string dir, bool active, bool isDefault, bool exists)
        {
            var row = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 9, 10, 9),
                Margin = new Thickness(0, 0, 0, 6),
                BorderThickness = new Thickness(1),
                Background = (Brush)FindResource(active ? "B_AccentSoft" : "B_SubtleFill"),
                BorderBrush = (Brush)FindResource(active ? "B_Accent" : "B_Line"),
                Cursor = Cursors.Hand
            };
            AutomationProperties.SetName(row, (active ? "当前数据目录：" : "切换到数据目录：") + dir);
            row.MouseLeftButtonUp += async (_, e) =>
            {
                e.Handled = true;
                await SwitchActiveAsync(dir);
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var indicator = new Ellipse
            {
                Width = 16,
                Height = 16,
                StrokeThickness = 1.5,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 2, 0, 0),
                Stroke = (Brush)FindResource(active ? "B_Accent" : "B_CheckRing"),
                Fill = active ? (Brush)FindResource("B_Accent") : System.Windows.Media.Brushes.Transparent
            };
            grid.Children.Add(indicator);

            var info = new StackPanel { Margin = new Thickness(10, 0, 8, 0) };

            var titleRow = new Grid();
            titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            titleRow.Children.Add(new TextBlock
            {
                Text = DisplayName(dir),
                FontSize = 12.5,
                FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = (Brush)FindResource(active ? "B_AccentSoftText" : "B_Text"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });

            if (isDefault)
            {
                var defaultChip = new Border
                {
                    CornerRadius = new CornerRadius(4),
                    Background = (Brush)FindResource("B_ChipBg"),
                    Padding = new Thickness(5, 1, 5, 1),
                    Margin = new Thickness(6, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = "默认",
                        FontSize = 9,
                        Foreground = (Brush)FindResource("B_Text3")
                    }
                };
                Grid.SetColumn(defaultChip, 1);
                titleRow.Children.Add(defaultChip);
            }

            info.Children.Add(titleRow);
            info.Children.Add(new TextBlock
            {
                Text = dir,
                FontSize = 10,
                Foreground = (Brush)FindResource(active ? "B_AccentSoftText" : "B_Text3"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0)
            });

            if (!exists)
            {
                info.Children.Add(new TextBlock
                {
                    Text = "目录不存在或无法访问",
                    FontSize = 10,
                    Foreground = (Brush)FindResource("B_Danger"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 0)
                });
            }

            Grid.SetColumn(info, 1);
            grid.Children.Add(info);

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            if (active)
            {
                actions.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(5),
                    Background = (Brush)FindResource("B_Accent"),
                    Padding = new Thickness(7, 2, 7, 2),
                    Child = new TextBlock
                    {
                        Text = "使用中",
                        FontSize = 9.5,
                        Foreground = System.Windows.Media.Brushes.White
                    }
                });
            }
            else
            {
                var switchButton = new Button
                {
                    Content = "切换",
                    Style = (Style)FindResource("ChipButton"),
                    FontSize = 10.5,
                    Padding = new Thickness(5, 2, 5, 2),
                    Foreground = (Brush)FindResource("B_Text2"),
                    ToolTip = "设为当前活动数据目录"
                };
                AutomationProperties.SetName(switchButton, "切换到该数据目录");
                switchButton.Click += async (_, _) => await SwitchActiveAsync(dir);
                actions.Children.Add(switchButton);

                if (!isDefault)
                {
                    var remove = new Button
                    {
                        Content = "移除",
                        Style = (Style)FindResource("ChipButton"),
                        FontSize = 10.5,
                        Padding = new Thickness(5, 2, 5, 2),
                        Margin = new Thickness(4, 0, 0, 0),
                        Foreground = (Brush)FindResource("B_Text3"),
                        ToolTip = "从列表移除，不会删除目录中的文件"
                    };
                    AutomationProperties.SetName(remove, "从列表移除目录");
                    remove.Click += (_, _) => RemoveDir(dir);
                    actions.Children.Add(remove);
                }
            }

            Grid.SetColumn(actions, 2);
            grid.Children.Add(actions);

            row.Child = grid;
            return row;
        }

        private static string DisplayName(string dir)
        {
            var trimmed = dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var name = Path.GetFileName(trimmed);
            return string.IsNullOrWhiteSpace(name) ? dir : name;
        }

        private async void Add_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;

            var dialog = new OpenFolderDialog
            {
                Title = "选择应用数据目录",
                InitialDirectory = Directory.Exists(Store.DataDir) ? Store.DataDir : "",
                Multiselect = false
            };

            if (dialog.ShowDialog(this) != true) return;
            var target = dialog.FolderName;
            if (string.IsNullOrWhiteSpace(target)) return;

            if (Store.IsKnownDataDir(target))
            {
                await SwitchActiveAsync(target);
                return;
            }

            bool copy;

            if (Store.ContainsData(target))
            {
                var choice = MessageBox.Show(this,
                    "该目录已经包含 DeskTodo 数据。\n\n是否直接切换到该目录？原有文件不会被修改。",
                    "选择数据目录", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (choice != MessageBoxResult.Yes) return;
                copy = false;
            }
            else
            {
                var choice = MessageBox.Show(this,
                    "是否将当前数据目录中的文件复制到新目录？\n\n" +
                    "是：复制待办、分组、设置和附件，然后切换到新目录。\n" +
                    "否：不复制，直接切换到新目录（从空数据开始）。",
                    "选择数据目录", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (choice == MessageBoxResult.Cancel) return;
                copy = choice == MessageBoxResult.Yes;
            }

            await ApplyNewDirectoryAsync(target, copy);
        }

        private async Task ApplyNewDirectoryAsync(string target, bool copy)
        {
            SetBusy(true);
            ShowStatus(copy ? "正在复制数据并切换…" : "正在切换数据目录…", false);
            try
            {
                await Task.Run(() => Store.ChangeDataDir(target, copy));
                if (!IsLoaded) return;
                RefreshUi();
                ShowStatus(copy
                    ? "已复制当前数据并切换到新目录"
                    : "已切换到新目录，原有数据保留在原目录", false);
            }
            catch (Exception ex)
            {
                if (IsLoaded) ShowStatus("切换失败：" + ex.Message, true);
            }
            finally
            {
                SetBusy(false);
            }
        }

        private async Task SwitchActiveAsync(string dir)
        {
            if (_busy || Store.IsActiveDataDir(dir)) return;

            if (!Directory.Exists(dir))
            {
                ShowStatus("目录不存在或无法访问：" + dir, true);
                return;
            }

            SetBusy(true);
            ShowStatus("正在切换数据目录…", false);
            try
            {
                await Task.Run(() => Store.SetActiveDataDir(dir));
                if (!IsLoaded) return;
                RefreshUi();
                ShowStatus("已切换到：" + dir, false);
            }
            catch (Exception ex)
            {
                if (IsLoaded) ShowStatus("切换失败：" + ex.Message, true);
            }
            finally
            {
                SetBusy(false);
            }
        }

        private void RemoveDir(string dir)
        {
            if (_busy) return;

            var choice = MessageBox.Show(this,
                "从列表移除该目录？\n\n不会删除目录中的任何文件，之后仍可通过「添加目录」重新加入。",
                "移除数据目录", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (choice != MessageBoxResult.Yes) return;

            try
            {
                if (Store.ForgetDataDir(dir))
                {
                    RefreshUi();
                    ShowStatus("已从列表移除：" + dir, false);
                }
            }
            catch (Exception ex)
            {
                ShowStatus("移除失败：" + ex.Message, true);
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
            _busy = busy;
            AddBtn.IsEnabled = !busy;
            OpenBtn.IsEnabled = !busy;
            DirList.IsEnabled = !busy;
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