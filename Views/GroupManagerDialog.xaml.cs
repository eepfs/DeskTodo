using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using DeskTodo.Models;
using DeskTodo.Services;

namespace DeskTodo.Views
{
    public enum GroupDeleteMode
    {
        DeleteTasks,
        MoveToDefault
    }

    /// <summary>分组管理：新增、重命名、删除分组；作为侧边抽屉由主窗口定位。</summary>
    public partial class GroupManagerDialog : Window, IDrawerPanel
    {
        public List<TaskGroup> Groups { get; }

        public List<(string GroupId, GroupDeleteMode Mode)> Deletions { get; } = new();

        /// <summary>点“完成”后为 true，主窗口据此应用分组变更。</summary>
        public bool Confirmed { get; private set; }

        public double HideLeft { get; set; } = double.NaN;

        private readonly IList<AppTask> _tasks;
        private TaskGroup? _renaming;
        private TaskGroup? _pendingDelete;
        private bool _closing;

        public GroupManagerDialog(IList<TaskGroup> groups, IList<AppTask> tasks)
        {
            _tasks = tasks;
            Groups = Store.NormalizeGroups(groups.ToList());

            InitializeComponent();
            PreviewKeyDown += Window_PreviewKeyDown;
            RebuildList();
            UpdateNamePlaceholder();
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

        private void RebuildList()
        {
            GroupList.Children.Clear();
            foreach (var group in Groups)
            {
                GroupList.Children.Add(BuildRow(group));
            }
        }

        private Border BuildRow(TaskGroup group)
        {
            var isDefault = group.Id == TaskGroups.DefaultId;
            var count = _tasks.Count(t => t.GroupId == group.Id);

            var namePanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            namePanel.Children.Add(new TextBlock
            {
                Text = group.Name,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = group.Name
            });

            if (isDefault)
            {
                var badge = new Border
                {
                    Background = (Brush)FindResource("B_AccentSoft"),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(5, 1, 5, 1),
                    Margin = new Thickness(6, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                badge.Child = new TextBlock
                {
                    Text = "默认",
                    FontSize = 9,
                    Foreground = (Brush)FindResource("B_AccentSoftText")
                };
                namePanel.Children.Add(badge);
            }

            var countText = new TextBlock
            {
                Text = count + " 项",
                FontSize = 10,
                Foreground = (Brush)FindResource("B_Text3"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 4, 0)
            };

            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (!isDefault)
            {
                actions.Children.Add(CreateActionButton(
                    "M3,17.25V21h3.75L17.81,9.94l-3.75,-3.75L3,17.25z M20.71,7.04c0.39,-0.39 0.39,-1.02 0,-1.41l-2.34,-2.34c-0.39,-0.39 -1.02,-0.39 -1.41,0l-1.83,1.83 3.75,3.75 1.83,-1.83z",
                    "重命名", group, RenameGroup_Click));

                var deleteBtn = CreateActionButton(
                    "M6,19c0,1.1 0.9,2 2,2h8c1.1,0 2,-0.9 2,-2V7H6v12zM19,4h-3.5l-1,-1h-5l-1,1H5v2h14V4z",
                    "删除分组", group, DeleteGroup_Click);
                deleteBtn.Margin = new Thickness(2, 0, 0, 0);
                actions.Children.Add(deleteBtn);
            }

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(namePanel);
            Grid.SetColumn(countText, 1);
            grid.Children.Add(countText);
            Grid.SetColumn(actions, 2);
            grid.Children.Add(actions);

            var row = new Border { Style = (Style)FindResource("GroupRow") };
            row.Child = grid;
            row.ToolTip = isDefault ? "默认分组不可重命名或删除" : group.Name;
            return row;
        }

        private Button CreateActionButton(string pathData, string tooltip, TaskGroup group, RoutedEventHandler handler)
        {
            var icon = new Viewbox { Width = 11, Height = 11 };
            icon.Child = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(pathData),
                Fill = (Brush)FindResource("B_Text3")
            };

            var button = new Button
            {
                Style = (Style)FindResource("TinyIcon"),
                Content = icon,
                Tag = group,
                ToolTip = tooltip
            };
            System.Windows.Automation.AutomationProperties.SetName(button, tooltip);
            button.Click += handler;
            return button;
        }

        private void RenameGroup_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not TaskGroup group) return;

            _renaming = group;
            NameBox.Text = group.Name;
            PrimaryBtn.Content = "保存名称";
            CancelRenameBtn.Visibility = Visibility.Visible;
            ErrorText.Visibility = Visibility.Collapsed;
            NameBox.Focus();
            NameBox.SelectAll();
        }

        private void DeleteGroup_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not TaskGroup group) return;

            var count = _tasks.Count(t => t.GroupId == group.Id);
            _pendingDelete = group;

            DeleteText.Text = $"「{group.Name}」下有 {count} 项事项。\n删除分组后，这些事项可以一并删除，或移动到默认分组。";
            DeleteWithTasksBtn.Content = count == 0 ? "删除分组" : $"删除分组和其中的 {count} 项事项";
            MoveTasksBtn.Content = "把这些事项移到默认分组";
            MoveTasksBtn.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
            DeleteOverlay.Visibility = Visibility.Visible;
        }

        private void DeleteWithTasks_Click(object sender, RoutedEventArgs e)
        {
            ConfirmDelete(GroupDeleteMode.DeleteTasks);
        }

        private void MoveTasks_Click(object sender, RoutedEventArgs e)
        {
            ConfirmDelete(GroupDeleteMode.MoveToDefault);
        }

        private void ConfirmDelete(GroupDeleteMode mode)
        {
            var group = _pendingDelete;
            if (group == null) return;

            Deletions.Add((group.Id, mode));
            Groups.Remove(group);

            if (ReferenceEquals(_renaming, group))
            {
                ResetEditor();
            }

            _pendingDelete = null;
            DeleteOverlay.Visibility = Visibility.Collapsed;
            RebuildList();
        }

        private void CancelDelete_Click(object sender, RoutedEventArgs e)
        {
            _pendingDelete = null;
            DeleteOverlay.Visibility = Visibility.Collapsed;
        }

        private void Primary_Click(object sender, RoutedEventArgs e)
        {
            var name = NameBox.Text.Trim();
            if (name.Length == 0)
            {
                ShowError("请输入分组名称");
                NameBox.Focus();
                return;
            }

            if (name.Length > 12)
            {
                ShowError("分组名称最多 12 个字符");
                return;
            }

            if (string.Equals(name, TaskGroups.DefaultName, StringComparison.OrdinalIgnoreCase))
            {
                ShowError("“默认分组”是保留名称");
                return;
            }

            if (Groups.Any(g => !ReferenceEquals(g, _renaming) &&
                                string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                ShowError("已存在同名分组");
                return;
            }

            if (_renaming != null)
            {
                _renaming.Name = name;
            }
            else
            {
                Groups.Add(new TaskGroup { Name = name });
            }

            ErrorText.Visibility = Visibility.Collapsed;
            ResetEditor();
            RebuildList();
        }

        private void ResetEditor()
        {
            _renaming = null;
            NameBox.Text = "";
            PrimaryBtn.Content = "添加";
            CancelRenameBtn.Visibility = Visibility.Collapsed;
            ErrorText.Visibility = Visibility.Collapsed;
        }

        private void ShowError(string message)
        {
            ErrorText.Text = message;
            ErrorText.Visibility = Visibility.Visible;
        }

        private void CancelRename_Click(object sender, RoutedEventArgs e)
        {
            ResetEditor();
        }

        private void NameBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            ErrorText.Visibility = Visibility.Collapsed;
            UpdateNamePlaceholder();
        }

        private void NameBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                Primary_Click(sender, new RoutedEventArgs());
            }
        }

        private void UpdateNamePlaceholder()
        {
            NamePlaceholder.Visibility = NameBox.Text.Length == 0
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;

            if (DeleteOverlay.Visibility == Visibility.Visible)
            {
                CancelDelete_Click(sender, new RoutedEventArgs());
            }
            else if (_renaming != null)
            {
                ResetEditor();
            }
            else
            {
                CloseWithAnimation();
            }

            e.Handled = true;
        }

        private void Done_Click(object sender, RoutedEventArgs e)
        {
            Confirmed = true;
            CloseWithAnimation();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            CloseWithAnimation();
        }
    }
}