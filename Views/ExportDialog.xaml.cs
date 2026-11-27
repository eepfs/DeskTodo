using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using DeskTodo.Models;
using DeskTodo.Services;
using Microsoft.Win32;

namespace DeskTodo.Views
{
    /// <summary>导出设置：格式、是否包含已完成、要导出的分组。作为侧边抽屉由主窗口定位。</summary>
    public partial class ExportDialog : Window, IDrawerPanel
    {
        private readonly IReadOnlyList<AppTask> _tasks;
        private readonly IReadOnlyList<TaskGroup> _groups;
        private bool _closing;

        public int ExportedCount { get; private set; }
        public string? ExportedPath { get; private set; }
        public string ExportedFileName { get; private set; } = "";

        public bool Exported => ExportedPath != null;

        public double HideLeft { get; set; } = double.NaN;

        public ExportDialog(IReadOnlyList<AppTask> tasks, IReadOnlyList<TaskGroup> groups)
        {
            _tasks = tasks;
            _groups = groups;
            InitializeComponent();
            BuildGroupChecks();
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    CloseWithAnimation();
                    e.Handled = true;
                }
            };
        }

        private void BuildGroupChecks()
        {
            foreach (var group in _groups)
            {
                var count = _tasks.Count(t => t.GroupId == group.Id);
                var check = new CheckBox
                {
                    Style = (Style)FindResource("CheckItem"),
                    Content = $"{group.Name}（{count}）",
                    Tag = group.Id,
                    IsChecked = true,
                    Margin = new Thickness(0, 2, 0, 2)
                };
                GroupChecks.Children.Add(check);
            }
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

        private void SelectAll_Click(object sender, RoutedEventArgs e)
        {
            foreach (var check in GroupChecks.Children.OfType<CheckBox>())
            {
                check.IsChecked = true;
            }
            ErrorText.Visibility = Visibility.Collapsed;
        }

        private void SelectNone_Click(object sender, RoutedEventArgs e)
        {
            foreach (var check in GroupChecks.Children.OfType<CheckBox>())
            {
                check.IsChecked = false;
            }
        }

        private void Export_Click(object sender, RoutedEventArgs e)
        {
            var selected = GroupChecks.Children.OfType<CheckBox>()
                .Where(c => c.IsChecked == true)
                .Select(c => (string)c.Tag!)
                .ToHashSet();

            if (selected.Count == 0)
            {
                ShowError("请至少选择一个分组");
                return;
            }

            var includeDone = IncludeDone.IsChecked == true;
            var slice = _tasks
                .Where(t => selected.Contains(t.GroupId))
                .Where(t => includeDone || !t.IsDone)
                .ToList();

            if (slice.Count == 0)
            {
                ShowError(includeDone
                    ? "所选分组里没有事项"
                    : "所选分组里没有未完成事项，可勾选“包含已完成事项”");
                return;
            }

            var markdown = FormatMarkdown.IsChecked == true;
            var chosenGroups = _groups.Where(g => selected.Contains(g.Id)).ToList();
            var content = markdown
                ? Exporter.BuildMarkdown(slice, chosenGroups)
                : Exporter.BuildCsv(slice, chosenGroups);

            var dialog = new SaveFileDialog
            {
                Title = "导出事项",
                FileName = "DeskTodo_事项导出_" + DateTime.Now.ToString("yyyyMMdd_HHmm"),
                DefaultExt = markdown ? ".md" : ".csv",
                Filter = markdown
                    ? "Markdown 文件 (*.md)|*.md|所有文件 (*.*)|*.*"
                    : "CSV 文件 (*.csv)|*.csv|所有文件 (*.*)|*.*",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                AddExtension = true,
                OverwritePrompt = true
            };

            if (dialog.ShowDialog(this) != true) return;

            try
            {
                File.WriteAllText(dialog.FileName, content, new UTF8Encoding(!markdown));
            }
            catch (Exception ex)
            {
                ShowError("写入文件失败：" + ex.Message);
                return;
            }

            ExportedCount = slice.Count;
            ExportedPath = dialog.FileName;
            ExportedFileName = Path.GetFileName(dialog.FileName);
            CloseWithAnimation();
        }

        private void ShowError(string message)
        {
            ErrorText.Text = message;
            ErrorText.Visibility = Visibility.Visible;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            CloseWithAnimation();
        }
    }
}