using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DeskTodo.Core;
using DeskTodo.Models;
using DeskTodo.Services;
using WF = System.Windows.Forms;

namespace DeskTodo.Views
{
    public partial class MainWindow : Window
    {
        private enum TaskFilter
        {
            All,
            Todo,
            Done
        }

        private const int HotkeyId = 0x4A01;
        private const int WmHotkey = 0x0312;
        private const uint ModAlt = 0x0001;
        private const uint ModControl = 0x0002;
        private const uint VkT = 0x54;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoActivate = 0x0010;

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int x, int y, int cx, int cy, uint flags);

        private readonly ObservableCollection<AppTask> _tasks;
        private readonly ObservableCollection<TaskGroup> _groups;
        private readonly ListCollectionView _view;
        private readonly TaskComparer _comparer;
        private AppSettings _settings;
        private readonly DispatcherTimer _clockTimer;
        private readonly DispatcherTimer _saveTimer;
        private readonly DispatcherTimer _savePosTimer;
        private readonly DispatcherTimer _snackTimer;
        private readonly DispatcherTimer _startupTimer;
        private readonly DispatcherTimer _collapseTimer;
        private readonly HashSet<string> _notified = new();

        private WF.NotifyIcon? _tray;
        private WF.ToolStripMenuItem? _trayPin;
        private WF.ToolStripMenuItem? _trayAuto;
        private WF.ToolStripMenuItem? _trayTheme;
        private WF.ToolStripMenuItem? _trayCollapse;
        private System.Drawing.Icon? _trayIcon;
        private HwndSource? _source;
        private IntPtr _hwnd;
        private TaskFilter _filter;
        private TaskSortMode _sortMode;
        private string _groupFilterId = TaskGroups.AllId;
        private ExportDialog? _exportDialog;
        private GroupManagerDialog? _groupDialog;
        private VersionDialog? _versionDialog;
        private SettingsDialog? _settingsDialog;
        private AppTask? _undoTask;
        private int _undoIndex = -1;
        private int _quickPriority;
        private bool _ready;
        private bool _exiting;
        private bool _loadedOnce;
        private bool _hiddenHintShown;

        private TaskDialog? _editor;
        private AppTask? _editorTask;
        private const double DrawerGap = 8;
        private const double MainPad = 20;

        private bool _dragging;
        private bool _dragMoved;
        private System.Drawing.Point _dragStartCursor;
        private double _dragStartLeft;
        private double _dragStartTop;

        private DockStripWindow? _strip;
        private DockEdge _dockEdge = DockEdge.None;
        private bool _collapsed;
        private bool _suppressStripExpand;
        private bool _suppressCollapseEvent;

        private bool _reorderArmed;
        private bool _reordering;
        private AppTask? _reorderTask;
        private Point _reorderStart;
        private FrameworkElement? _dragCard;
        private FrameworkElement? _dragGhost;
        private double _ghostGrab;
        private readonly Dictionary<AppTask, double> _flipFrom = new();

        public MainWindow()
        {
            InitializeComponent();
            VersionHint.Text = AppVersion.Display;

            _settings = Store.LoadSettings();
            _groups = new ObservableCollection<TaskGroup>(Store.LoadGroups());
            _tasks = new ObservableCollection<AppTask>(Store.LoadTasks());

            var migrated = false;
            foreach (var task in _tasks)
            {
                if (!_groups.Any(g => g.Id == task.GroupId))
                {
                    task.GroupId = TaskGroups.DefaultId;
                    migrated = true;
                }
                task.PropertyChanged += Task_PropertyChanged;
            }
            if (migrated) Store.SaveTasks(_tasks);

            _quickPriority = Math.Clamp(_settings.QuickPriority, 0, 2);
            _filter = ParseFilter(_settings.Filter);
            _sortMode = ParseSort(_settings.Sort);
            _groupFilterId = _groups.Any(g => g.Id == _settings.Group) ? _settings.Group : TaskGroups.AllId;
            if (_groupFilterId != _settings.Group)
            {
                _settings.Group = _groupFilterId;
                Store.SaveSettings(_settings);
            }

            _comparer = new TaskComparer
            {
                Mode = _sortMode,
                OrderOf = task => _tasks.IndexOf(task)
            };
            _view = new ListCollectionView(_tasks)
            {
                Filter = FilterPredicate
            };
            _view.CustomSort = _sortMode == TaskSortMode.Custom ? null : _comparer;
            TaskList.ItemsSource = _view;

            _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
            _clockTimer.Tick += (_, _) => OnClockTick();

            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            _saveTimer.Tick += (_, _) =>
            {
                _saveTimer.Stop();
                SaveTasksNow();
            };

            _savePosTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            _savePosTimer.Tick += (_, _) =>
            {
                _savePosTimer.Stop();
                SaveWindowPosition();
            };

            _snackTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            _snackTimer.Tick += (_, _) => HideSnack();

            _startupTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.4) };
            _startupTimer.Tick += (_, _) =>
            {
                _startupTimer.Stop();
                ShowStartupOverdueSummary();
            };

            _collapseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(420) };
            _collapseTimer.Tick += (_, _) => AutoCollapseTick();

            CreateTray();
            ApplyWindowSettings();
            UpdateQuickPriorityUi();
            UpdateDateLabel();
            UpdatePinVisual();
            UpdateAutoStartUi();
            UpdateThemeUi();
            UpdateCollapseUi();
            UpdateGroupUi();

            QuickBox.TextChanged += (_, _) => UpdateQuickPlaceholder();
            QuickBox.LostKeyboardFocus += (_, _) => ScheduleCollapseCheck();
            UpdateQuickPlaceholder();

            Store.DataDirChanging += Store_DataDirChanging;
            Store.DataDirChanged += Store_DataDirChanged;

            SourceInitialized += MainWindow_SourceInitialized;
            Loaded += MainWindow_Loaded;

            _ready = true;
            InitFilterUi();
            InitSortUi();
            RefreshView();
            _clockTimer.Start();

            _settings.AutoStart = AutoStart.IsEnabled();
        }

        // ================== 窗口与初始化 ==================

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            if (_loadedOnce) return;
            _loadedOnce = true;

            Opacity = 0;
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            BeginAnimation(OpacityProperty, fade);

            EnsureVisibleOnScreen();
            _dockEdge = DetectDockEdge();
            _startupTimer.Start();
        }

        private void ApplyWindowSettings()
        {
            Topmost = _settings.Topmost;

            var left = _settings.Left;
            var top = _settings.Top;
            var placed = false;

            if (left.HasValue && top.HasValue)
            {
                var vl = SystemParameters.VirtualScreenLeft;
                var vt = SystemParameters.VirtualScreenTop;
                var vw = SystemParameters.VirtualScreenWidth;
                var vh = SystemParameters.VirtualScreenHeight;
                var l = left.Value;
                var t = top.Value;
                if (l + 90 > vl && l < vl + vw - 90 && t + 70 > vt - 20 && t < vt + vh - 90)
                {
                    Left = l;
                    Top = t;
                    placed = true;
                }
            }

            if (!placed)
            {
                var wa = SystemParameters.WorkArea;
                Left = wa.Right - Width - 22;
                Top = wa.Top + Math.Max(20, (wa.Height - Height) / 2);
            }
        }

        private void InitFilterUi()
        {
            switch (_filter)
            {
                case TaskFilter.Todo:
                    FilterTodo.IsChecked = true;
                    break;
                case TaskFilter.Done:
                    FilterDone.IsChecked = true;
                    break;
                default:
                    FilterAll.IsChecked = true;
                    break;
            }
        }

        private static TaskFilter ParseFilter(string value)
        {
            return Enum.TryParse<TaskFilter>(value, out var f) ? f : TaskFilter.All;
        }

        private static TaskSortMode ParseSort(string value)
        {
            return Enum.TryParse<TaskSortMode>(value, out var mode) ? mode : TaskSortMode.Due;
        }

        private void InitSortUi()
        {
            switch (_sortMode)
            {
                case TaskSortMode.Created:
                    SortCreated.IsChecked = true;
                    break;
                case TaskSortMode.Priority:
                    SortPriority.IsChecked = true;
                    break;
                case TaskSortMode.Custom:
                    SortCustom.IsChecked = true;
                    break;
                default:
                    SortDue.IsChecked = true;
                    break;
            }
        }

        private void UpdateDateLabel()
        {
            string[] week = { "周日", "周一", "周二", "周三", "周四", "周五", "周六" };
            var now = DateTime.Now;
            SubtitleDate.Text = now.ToString("M月d日") + " " + week[(int)now.DayOfWeek];
        }

        // ================== 列表与统计 ==================

        private bool FilterPredicate(object obj)
        {
            if (obj is not AppTask task) return false;
            if (_groupFilterId != TaskGroups.AllId && task.GroupId != _groupFilterId) return false;

            return _filter switch
            {
                TaskFilter.Todo => !task.IsDone,
                TaskFilter.Done => task.IsDone,
                _ => true
            };
        }

        private IEnumerable<AppTask> ScopedTasks =>
            _groupFilterId == TaskGroups.AllId
                ? _tasks
                : _tasks.Where(t => t.GroupId == _groupFilterId);

        private void RefreshView()
        {
            _view.Refresh();
            UpdateStats();
        }

        private void UpdateStats()
        {
            var scoped = ScopedTasks.ToList();
            var total = scoped.Count;
            var done = scoped.Count(t => t.IsDone);
            var todo = total - done;
            var now = DateTime.Now;
            var overdue = scoped.Count(t => !t.IsDone && t.Due.HasValue && t.Due.Value < now);

            FilterAll.Content = "全部 " + total;
            FilterTodo.Content = "待办 " + todo;
            FilterDone.Content = "已完成 " + done;

            SubtitleTodo.Text = todo + " 项待办";
            SubtitleOverdue.Text = overdue > 0 ? " · " + overdue + " 项逾期" : "";
            SubtitleOverdue.Visibility = overdue > 0 ? Visibility.Visible : Visibility.Collapsed;

            Progress.Value = total == 0 ? 0 : (double)done / total;
            ProgressLabel.Text = "已完成 " + done + "/" + total;

            var empty = _view.IsEmpty;
            EmptyPanel.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            if (total == 0)
            {
                var specific = _groupFilterId != TaskGroups.AllId;
                EmptyTitle.Text = specific ? "该分组还没有事项" : "暂无待办";
                EmptyHint.Text = specific ? "在下方输入内容，即可添加到当前分组" : "输入内容，按 Enter 添加第一件事";
            }
            else
            {
                EmptyTitle.Text = "没有符合条件的待办";
                EmptyHint.Text = "试试切换上方的筛选条件";
            }

            var allTodo = _tasks.Count(t => !t.IsDone);
            if (_tray != null)
            {
                _tray.Text = allTodo > 0 ? $"DeskTodo · {allTodo} 项待办" : "DeskTodo 桌面待办";
            }

            UpdateGroupUi();
            UpdateStripCounts();
        }

        private void UpdateGroupUi()
        {
            if (GroupTitle == null) return;

            var specific = _groupFilterId != TaskGroups.AllId;
            var fullName = specific ? TaskGroups.NameOf(_groups, _groupFilterId) : TaskGroups.AllName;
            GroupTitle.Text = fullName;
            GroupTitleBtn.ToolTip = $"当前分组：{fullName}（点击切换或管理）";
            System.Windows.Automation.AutomationProperties.SetName(
                GroupTitleBtn, $"分组：{fullName}，点击切换或管理");
            try
            {
                GroupTitleBtn.Foreground = specific
                    ? (Brush)FindResource("B_Accent")
                    : (Brush)FindResource("B_Text");
            }
            catch
            {
                // 主题资源尚未加载时忽略。
            }
        }

        private void Task_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!_ready) return;

            var name = e.PropertyName;
            var affectsList = name == nameof(AppTask.IsDone) || name == nameof(AppTask.Due) ||
                              name == nameof(AppTask.Priority) || name == nameof(AppTask.Title) ||
                              name == nameof(AppTask.GroupId) || name == nameof(AppTask.Attachments);

            if (name == nameof(AppTask.Title) || name == nameof(AppTask.Note) ||
                name == nameof(AppTask.Due) || name == nameof(AppTask.Priority) ||
                name == nameof(AppTask.IsDone) || name == nameof(AppTask.GroupId) ||
                name == nameof(AppTask.Attachments) || name == nameof(AppTask.Progress))
            {
                ScheduleSave();
            }

            if (affectsList)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!_ready) return;
                    _view.Refresh();
                    UpdateStats();
                }), DispatcherPriority.Background);
            }
        }

        private void OnClockTick()
        {
            foreach (var task in _tasks)
            {
                task.RefreshTime();
            }

            UpdateDateLabel();
            UpdateStats();
            CheckDueReminders();
        }

        private void CheckDueReminders()
        {
            if (_tray == null) return;

            var now = DateTime.Now;
            foreach (var task in _tasks)
            {
                if (task.IsDone || !task.Due.HasValue || task.Due.Value > now) continue;
                var key = task.Id + "@" + task.Due.Value.Ticks;
                if (!_notified.Add(key)) continue;

                _tray.ShowBalloonTip(5000, "待办到期提醒", $"「{task.Title}」已到期", WF.ToolTipIcon.Info);
            }
        }

        private void ShowStartupOverdueSummary()
        {
            if (_exiting) return;

            var overdue = _tasks
                .Where(t => !t.IsDone && t.Due.HasValue && t.Due.Value < DateTime.Now)
                .ToList();

            if (overdue.Count == 0) return;

            foreach (var task in overdue)
            {
                _notified.Add(task.Id + "@" + task.Due!.Value.Ticks);
            }

            _tray?.ShowBalloonTip(6000, "待办提醒",
                $"有 {overdue.Count} 项待办已逾期，记得处理。", WF.ToolTipIcon.Info);
        }

        // ================== 快速添加 ==================

        private void UpdateQuickPlaceholder()
        {
            var evening = DateTime.Now.Hour < 20 ? "今晚" : "明晚";
            if (_groupFilterId == TaskGroups.AllId)
            {
                QuickPlaceholder.Text = $"添加待办，回车创建（默认{evening}截止）";
            }
            else
            {
                QuickPlaceholder.Text = $"添加到「{TaskGroups.NameOf(_groups, _groupFilterId)}」，回车创建（默认{evening}截止）";
            }
            QuickPlaceholder.Visibility = QuickBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateQuickPriorityUi()
        {
            var text = _quickPriority == 2 ? "高" : _quickPriority == 1 ? "中" : "低";
            var brush = _quickPriority == 2 ? Palette.High : _quickPriority == 1 ? Palette.Medium : Palette.Low;
            QuickPrioText.Text = text;
            QuickPrioText.Foreground = brush;
            QuickPrioDot.Fill = brush;
        }

        private void QuickPrio_Click(object sender, RoutedEventArgs e)
        {
            _quickPriority = (_quickPriority + 1) % 3;
            _settings.QuickPriority = _quickPriority;
            Store.SaveSettings(_settings);
            UpdateQuickPriorityUi();
        }

        private void QuickBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                AddQuickTask();
            }
        }

        private void QuickAdd_Click(object sender, RoutedEventArgs e)
        {
            AddQuickTask();
        }

        private void AddQuickTask()
        {
            var title = QuickBox.Text.Trim();
            if (title.Length == 0)
            {
                QuickBox.Focus();
                return;
            }

            var due = DateTime.Today.AddHours(20);
            if (due <= DateTime.Now)
            {
                due = due.AddDays(1);
            }

            var task = new AppTask
            {
                Title = title,
                Priority = _quickPriority,
                Due = due,
                GroupId = _groupFilterId == TaskGroups.AllId ? TaskGroups.DefaultId : _groupFilterId
            };

            AddTask(task);
            QuickBox.Clear();
            QuickBox.Focus();
        }

        private void AddTask(AppTask task)
        {
            if (!_groups.Any(g => g.Id == task.GroupId))
            {
                task.GroupId = TaskGroups.DefaultId;
            }

            task.PropertyChanged += Task_PropertyChanged;
            _tasks.Add(task);
            ScheduleSave();

            if (_filter == TaskFilter.Done)
            {
                FilterTodo.IsChecked = true; // 触发筛选切换
            }
            else
            {
                RefreshView();
            }

            ListScroll.ScrollToTop();
        }

        // ================== 新建 / 编辑 / 删除 ==================

        private void Add_Click(object sender, RoutedEventArgs e)
        {
            OpenEditor(null);
        }

        private void EditTask_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is AppTask task)
            {
                OpenEditor(task);
            }
        }

        private void Card_Click(object sender, MouseButtonEventArgs e)
        {
            if (FindAncestor<ButtonBase>(e.OriginalSource as DependencyObject) != null) return;
            if ((sender as FrameworkElement)?.DataContext is AppTask task)
            {
                OpenEditor(task);
            }
        }

        private void DeleteTask_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is AppTask task)
            {
                DeleteTask(task, true);
            }
        }

        private void OpenEditor(AppTask? task)
        {
            CloseVersionDrawer();
            CloseSettingsDrawer();
            if (_editor != null)
            {
                if (ReferenceEquals(_editorTask, task))
                {
                    _editor.Activate();
                    _editor.FocusTitle();
                    return;
                }

                _editorTask = task;
                _editor.LoadTask(task);
                FollowDrawer(_editor);
                _editor.Activate();
                return;
            }

            var dialog = new TaskDialog(task, _groups.ToList(), PreferredGroupForNew())
            {
                Topmost = Topmost,
                ShowInTaskbar = false
            };

            _editor = dialog;
            _editorTask = task;

            dialog.Closed += (_, _) => OnEditorClosed(dialog);
            dialog.Activated += (_, _) => KeepDrawerBehind(dialog);

            // 编辑面板在图层上位于主界面下方，展开时从主界面背后滑出。
            ShowDrawer(dialog);
        }

        private string PreferredGroupForNew() =>
            _groupFilterId == TaskGroups.AllId ? TaskGroups.DefaultId : _groupFilterId;

        /// <summary>
        /// 计算侧边抽屉的位置：默认贴在主界面左侧，左侧空间不足时改到右侧。
        /// 返回最终位置与“藏在主界面后面”的起始位置。
        /// </summary>
        private (double FinalLeft, double HiddenLeft) ComputeDrawerPosition()
        {
            var (waLeft, _, waRight, _) = WorkAreaDip(ScreenForWindow());
            var width = Width;
            var card = Math.Max(240, width - MainPad * 2); // 可见卡片宽度
            var cardLeftOnLeft = Left + MainPad - DrawerGap - card;
            var cardLeftOnRight = Left + width - MainPad + DrawerGap;

            const double margin = 4;
            var fitsLeft = cardLeftOnLeft >= waLeft + margin;
            var fitsRight = cardLeftOnRight + card <= waRight - margin;

            bool onLeft;
            if (fitsLeft) onLeft = true;
            else if (fitsRight) onLeft = false;
            else onLeft = Left - waLeft >= waRight - (Left + width);

            var finalLeft = (onLeft ? cardLeftOnLeft : cardLeftOnRight) - MainPad;

            // 两侧都放不下时，也保证卡片完整落在工作区内。
            var minWindowLeft = waLeft + margin - MainPad;
            var maxWindowLeft = Math.Max(minWindowLeft, waRight - margin - MainPad - card);
            finalLeft = Math.Clamp(finalLeft, minWindowLeft, maxWindowLeft);

            return (Math.Round(finalLeft), Math.Round(Left));
        }

        /// <summary>让侧边抽屉从主界面背后按计算出的方向滑出。</summary>
        private void ShowDrawer(Window drawer)
        {
            var (finalLeft, hiddenLeft) = ComputeDrawerPosition();

            drawer.Top = Math.Round(Top);
            drawer.Height = Height;
            drawer.Width = Width;
            drawer.Left = hiddenLeft;
            if (drawer is IDrawerPanel panel) panel.HideLeft = Left;

            drawer.Show();
            KeepDrawerBehind(drawer);

            if (drawer is IDrawerPanel p) p.SlideOpen(hiddenLeft, finalLeft);
        }

        /// <summary>主窗口移动时，抽屉实时跟随并重新判断左右侧。</summary>
        private void FollowDrawer(Window drawer)
        {
            if (double.IsNaN(Left) || double.IsNaN(Top)) return;
            var (finalLeft, _) = ComputeDrawerPosition();
            drawer.Top = Math.Round(Top);
            drawer.Height = Height;
            drawer.Width = Width;
            drawer.Left = finalLeft;
            if (drawer is IDrawerPanel panel) panel.HideLeft = Left;
        }

        /// <summary>把抽屉压到主界面下方（两者同属置顶层）。</summary>
        private void KeepDrawerBehind(Window drawer)
        {
            var mainHwnd = new WindowInteropHelper(this).Handle;
            var drawerHwnd = new WindowInteropHelper(drawer).Handle;
            if (mainHwnd == IntPtr.Zero || drawerHwnd == IntPtr.Zero) return;

            SetWindowPos(drawerHwnd, mainHwnd, 0, 0, 0, 0,
                SwpNoSize | SwpNoMove | SwpNoActivate);
        }

        /// <summary>关闭所有侧边抽屉（不播放入场动画）。</summary>
        private void CloseDrawers()
        {
            CloseEditor(false);
            _exportDialog?.Close();
            _groupDialog?.Close();
            _versionDialog?.Close();
            _settingsDialog?.Close();
        }

        /// <summary>收起版本信息抽屉，其他抽屉打开前调用。</summary>
        private void CloseVersionDrawer()
        {
            var dialog = _versionDialog;
            if (dialog == null) return;
            dialog.HideLeft = Left;
            dialog.CloseWithAnimation();
        }

        /// <summary>收起设置抽屉，其他抽屉打开前调用。</summary>
        private void CloseSettingsDrawer()
        {
            var dialog = _settingsDialog;
            if (dialog == null) return;
            dialog.HideLeft = Left;
            dialog.CloseWithAnimation();
        }

        private void OnEditorClosed(TaskDialog dialog)
        {
            if (_editor != dialog) return;
            _editor = null;
            var task = _editorTask;
            _editorTask = null;
            ScheduleCollapseCheck();

            if (dialog.Deleted)
            {
                if (task != null) DeleteTask(task, true);
                return;
            }

            if (!dialog.Accepted || dialog.Result == null) return;
            var result = dialog.Result;

            if (task == null)
            {
                AddTask(result);
                return;
            }

            task.Title = result.Title;
            task.Note = result.Note;
            task.Due = result.Due;
            task.Priority = result.Priority;
            task.Attachments = result.Attachments;
            task.Progress = result.Progress;
            task.GroupId = _groups.Any(g => g.Id == result.GroupId) ? result.GroupId : TaskGroups.DefaultId;
            ScheduleSave();
            RefreshView();
        }

        /// <summary>收起编辑面板且丢弃未保存的修改。</summary>
        private void CloseEditor(bool animate = true)
        {
            var dialog = _editor;
            if (dialog == null) return;

            if (animate)
            {
                dialog.HideLeft = Left;
                dialog.CloseWithAnimation();
            }
            else
            {
                dialog.Close();
            }
        }

        private void DeleteTask(AppTask task, bool undoable)
        {
            var index = _tasks.IndexOf(task);
            if (index < 0) return;

            _tasks.Remove(task);
            task.PropertyChanged -= Task_PropertyChanged;
            ScheduleSave();
            RefreshView();

            if (undoable)
            {
                _undoTask = task;
                _undoIndex = index;
                ShowSnack("已删除「" + Shorten(task.Title, 16) + "」", true);
            }
        }

        // ================== 筛选 ==================

        private void Filter_Checked(object sender, RoutedEventArgs e)
        {
            if (!_ready || _view == null) return;

            _filter = sender == FilterTodo ? TaskFilter.Todo
                : sender == FilterDone ? TaskFilter.Done
                : TaskFilter.All;

            _settings.Filter = _filter.ToString();
            Store.SaveSettings(_settings);

            _view.Filter = FilterPredicate;
            _view.Refresh();
            UpdateStats();
            ListScroll.ScrollToTop();
        }

        private void Sort_Checked(object sender, RoutedEventArgs e)
        {
            if (!_ready || _view == null) return;

            _sortMode = sender == SortCreated ? TaskSortMode.Created
                : sender == SortPriority ? TaskSortMode.Priority
                : sender == SortCustom ? TaskSortMode.Custom
                : TaskSortMode.Due;

            EndTaskReorder();
            _comparer.Mode = _sortMode;
            _view.CustomSort = _sortMode == TaskSortMode.Custom ? null : _comparer;
            _settings.Sort = _sortMode.ToString();
            Store.SaveSettings(_settings);

            _view.Refresh();
            UpdateStats();
            ListScroll.ScrollToTop();
        }

        // ================== 分组 ==================

        private void Group_Click(object sender, RoutedEventArgs e)
        {
            if (_editor != null)
            {
                _editor.Activate();
                return;
            }

            if (GroupPopup.IsOpen)
            {
                GroupPopup.IsOpen = false;
                return;
            }

            BuildGroupMenu();
            GroupPopup.IsOpen = true;
        }

        private void BuildGroupMenu()
        {
            GroupMenu.Children.Clear();
            AddGroupMenuItem(TaskGroups.AllId, TaskGroups.AllName, _tasks.Count);
            GroupMenu.Children.Add(CreateMenuSeparator());

            foreach (var group in _groups)
            {
                AddGroupMenuItem(group.Id, group.Name, _tasks.Count(t => t.GroupId == group.Id));
            }

            GroupMenu.Children.Add(CreateMenuSeparator());

            var manage = new Button
            {
                Style = (Style)FindResource("MenuButton"),
                Height = 30,
                Content = new TextBlock
                {
                    Text = "管理分组…",
                    FontSize = 12,
                    Foreground = (Brush)FindResource("B_Text2")
                }
            };
            System.Windows.Automation.AutomationProperties.SetName(manage, "管理分组");
            manage.Click += (_, _) =>
            {
                GroupPopup.IsOpen = false;
                OpenGroupManager();
            };
            GroupMenu.Children.Add(manage);
        }

        private void AddGroupMenuItem(string id, string name, int count)
        {
            var selected = _groupFilterId == id;
            var text = new TextBlock
            {
                Text = name,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = name
            };
            var badge = new TextBlock
            {
                Text = count.ToString(),
                FontSize = 10,
                Foreground = (Brush)FindResource("B_Text3"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 2, 0)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(text);
            Grid.SetColumn(badge, 1);
            grid.Children.Add(badge);

            var button = new Button
            {
                Style = (Style)FindResource("MenuButton"),
                Height = 30,
                Content = grid,
                ToolTip = name
            };

            if (selected)
            {
                button.Background = (Brush)FindResource("B_AccentSoft");
                button.Foreground = (Brush)FindResource("B_AccentSoftText");
            }

            System.Windows.Automation.AutomationProperties.SetName(button, name);

            button.Click += (_, _) => SelectGroup(id);
            GroupMenu.Children.Add(button);
        }

        private Border CreateMenuSeparator() => new()
        {
            Height = 1,
            Background = (Brush)FindResource("B_Line"),
            Margin = new Thickness(6, 4, 6, 4)
        };

        private void SelectGroup(string id)
        {
            GroupPopup.IsOpen = false;
            if (_groupFilterId == id) return;

            _groupFilterId = id;
            _settings.Group = id;
            Store.SaveSettings(_settings);

            UpdateQuickPlaceholder();
            RefreshView();
            ListScroll.ScrollToTop();
        }

        private void GroupPopup_Closed(object? sender, EventArgs e)
        {
            ScheduleCollapseCheck();
        }

        private void OpenGroupManager()
        {
            if (_editor != null)
            {
                _editor.Activate();
                return;
            }
            if (_exportDialog != null)
            {
                _exportDialog.Activate();
                return;
            }
            if (_groupDialog != null)
            {
                _groupDialog.Activate();
                return;
            }

            CloseVersionDrawer();
            CloseSettingsDrawer();
            var dialog = new GroupManagerDialog(_groups.ToList(), _tasks)
            {
                Topmost = Topmost
            };
            _groupDialog = dialog;
            dialog.Closed += (_, _) =>
            {
                _groupDialog = null;
                ScheduleCollapseCheck();
                if (dialog.Confirmed)
                {
                    ApplyGroupManagerResult(dialog);
                }
            };
            dialog.Activated += (_, _) => KeepDrawerBehind(dialog);
            ShowDrawer(dialog);
        }

        private void ApplyGroupManagerResult(GroupManagerDialog dialog)
        {
            foreach (var (groupId, mode) in dialog.Deletions)
            {
                var affected = _tasks.Where(t => t.GroupId == groupId).ToList();
                if (mode == GroupDeleteMode.DeleteTasks)
                {
                    foreach (var task in affected)
                    {
                        task.PropertyChanged -= Task_PropertyChanged;
                        _tasks.Remove(task);
                    }
                }
                else
                {
                    foreach (var task in affected)
                    {
                        task.GroupId = TaskGroups.DefaultId;
                    }
                }
            }

            _groups.Clear();
            foreach (var group in dialog.Groups)
            {
                _groups.Add(group);
            }
            Store.SaveGroups(_groups);

            if (_groupFilterId != TaskGroups.AllId && !_groups.Any(g => g.Id == _groupFilterId))
            {
                _groupFilterId = TaskGroups.AllId;
            }

            _settings.Group = _groupFilterId;
            Store.SaveSettings(_settings);

            ScheduleSave();
            RefreshView();
            UpdateQuickPlaceholder();
            ShowSnack("分组已更新", false);
        }

        // ================== 导出 ==================

        private void MenuExport_Click(object sender, RoutedEventArgs e)
        {
            MenuPopup.IsOpen = false;
            if (_editor != null)
            {
                _editor.Activate();
                return;
            }
            if (_groupDialog != null)
            {
                _groupDialog.Activate();
                return;
            }
            if (_exportDialog != null)
            {
                _exportDialog.Activate();
                return;
            }

            CloseVersionDrawer();
            CloseSettingsDrawer();
            var dialog = new ExportDialog(_tasks.ToList(), _groups.ToList())
            {
                Topmost = Topmost
            };
            _exportDialog = dialog;
            dialog.Closed += (_, _) =>
            {
                _exportDialog = null;
                ScheduleCollapseCheck();
                if (dialog.Exported)
                {
                    ShowSnack($"已导出 {dialog.ExportedCount} 项事项到 {dialog.ExportedFileName}", false);
                }
            };
            dialog.Activated += (_, _) => KeepDrawerBehind(dialog);
            ShowDrawer(dialog);
        }

        // ================== 自定义拖动排序 ==================

        private void TaskList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_sortMode != TaskSortMode.Custom) return;
            if (FindAncestor<ButtonBase>(e.OriginalSource as DependencyObject) != null) return;

            var task = FindTaskFromSource(e.OriginalSource as DependencyObject);
            if (task == null) return;

            _reorderTask = task;
            _reorderStart = e.GetPosition(TaskList);
            _reorderArmed = true;
            _reordering = false;
        }

        private void TaskList_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (!_reorderArmed || _reorderTask == null) return;

            if (e.LeftButton != MouseButtonState.Pressed)
            {
                var p = e.GetPosition(TaskList);
                // 捕获同步可能产生一个与起点相同的伪移动事件，忽略它
                if (Math.Abs(p.X - _reorderStart.X) < 2 && Math.Abs(p.Y - _reorderStart.Y) < 2) return;

                EndTaskReorder();
                return;
            }

            var pos = e.GetPosition(TaskList);
            if (!_reordering)
            {
                if (Math.Abs(pos.Y - _reorderStart.Y) < 5 &&
                    Math.Abs(pos.X - _reorderStart.X) < 5) return;

                BeginTaskDrag();
            }

            AutoScrollWhileReordering(e.GetPosition(ListScroll));
            MoveTaskToPointer(pos);
            FollowDrag(pos);
        }

        private void TaskList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_reordering)
            {
                e.Handled = true;
            }

            EndTaskReorder();
        }

        private void TaskList_LostMouseCapture(object sender, MouseEventArgs e)
        {
            if (_reordering)
            {
                EndTaskReorder();
            }
            else
            {
                _reorderArmed = false;
                _reorderTask = null;
            }
        }

        private void BeginTaskDrag()
        {
            var task = _reorderTask;
            var card = task == null ? null : ContainerOf(task);
            if (card == null)
            {
                EndTaskReorder();
                return;
            }

            _reordering = true;
            _dragCard = card;

            var width = card.ActualWidth;
            var height = card.ActualHeight;
            if (width <= 0 || height <= 0) return;

            // 拍下卡片快照，作跟随鼠标的浮层（不会被列表裁剪）。
            var dpi = VisualTreeHelper.GetDpi(this);
            var bitmap = new RenderTargetBitmap(
                Math.Max(1, (int)Math.Ceiling(width * dpi.DpiScaleX)),
                Math.Max(1, (int)Math.Ceiling(height * dpi.DpiScaleY)),
                96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
            bitmap.Render(card);

            var ghost = new Border
            {
                Width = width,
                Height = height,
                Child = new Image { Source = bitmap, Stretch = Stretch.Fill },
                Effect = new DropShadowEffect
                {
                    BlurRadius = 18,
                    ShadowDepth = 5,
                    Direction = 270,
                    Opacity = 0.32,
                    Color = Colors.Black
                },
                IsHitTestVisible = false,
                Opacity = 0.98
            };

            var slot = card.TransformToAncestor(this).Transform(new Point(0, 0));
            var start = TaskList.TransformToAncestor(this).Transform(_reorderStart);
            _ghostGrab = Math.Clamp(start.Y - slot.Y, 0, height);

            Canvas.SetLeft(ghost, slot.X);
            Canvas.SetTop(ghost, slot.Y);
            DragLayer.Children.Add(ghost);
            _dragGhost = ghost;
            card.Opacity = 0.3;

            TaskList.CaptureMouse();
            Mouse.OverrideCursor = Cursors.SizeNS;
        }

        /// <summary>让浮层卡片始终贴着鼠标指针。</summary>
        private void FollowDrag(Point pos)
        {
            if (_dragGhost == null) return;
            var p = TaskList.TransformToAncestor(this).Transform(pos);
            Canvas.SetTop(_dragGhost, p.Y - _ghostGrab);
        }

        private void MoveTaskToPointer(Point pos)
        {
            var dragged = _reorderTask;
            if (dragged == null) return;

            var visible = new List<AppTask>();
            var mids = new List<(AppTask Task, double Mid)>();

            for (var i = 0; i < _view.Count; i++)
            {
                if (_view.GetItemAt(i) is not AppTask task || ReferenceEquals(task, dragged)) continue;
                if (TaskList.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement container) continue;

                var origin = container.TransformToAncestor(TaskList).Transform(new Point(0, 0));
                visible.Add(task);
                mids.Add((task, origin.Y + container.ActualHeight / 2));
            }

            if (visible.Count == 0) return;

            var insertBefore = visible.Count;
            for (var i = 0; i < mids.Count; i++)
            {
                if (pos.Y < mids[i].Mid)
                {
                    insertBefore = i;
                    break;
                }
            }

            var from = _tasks.IndexOf(dragged);
            if (from < 0) return;

            var remaining = _tasks.Where(t => !ReferenceEquals(t, dragged)).ToList();
            int to;
            if (insertBefore >= visible.Count)
            {
                to = remaining.IndexOf(visible[^1]) + 1;
            }
            else
            {
                to = remaining.IndexOf(visible[insertBefore]);
            }

            if (to < 0 || to > remaining.Count) return;
            if (to == from) return;

            SnapshotCardPositions(dragged);
            _tasks.Move(from, to);
            ScheduleSave();
            TaskList.UpdateLayout();
            AnimateCardShuffle(dragged);
        }

        /// <summary>记录换位前除被拖动卡片外所有卡片的视觉位置，用于补间动画。</summary>
        private void SnapshotCardPositions(AppTask dragged)
        {
            _flipFrom.Clear();
            for (var i = 0; i < _view.Count; i++)
            {
                if (_view.GetItemAt(i) is not AppTask task || ReferenceEquals(task, dragged)) continue;
                if (TaskList.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement container) continue;

                var y = container.TransformToAncestor(TaskList).Transform(new Point(0, 0)).Y;
                _flipFrom[task] = y;
            }
        }

        /// <summary>其余卡片从旧位置滑动到新位置，让出插入空间。</summary>
        private void AnimateCardShuffle(AppTask dragged)
        {
            foreach (var pair in _flipFrom)
            {
                var container = ContainerOf(pair.Key);
                if (container == null || ReferenceEquals(container, _dragCard)) continue;

                var visual = container.TransformToAncestor(TaskList).Transform(new Point(0, 0)).Y;
                var current = (container.RenderTransform as TranslateTransform)?.Y ?? 0;
                var delta = pair.Value - (visual - current);
                if (Math.Abs(delta) < 0.5) continue;

                var shift = EnsureShift(container);
                shift.BeginAnimation(TranslateTransform.YProperty, null);
                shift.Y = delta;
                shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(160))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
            }

            _flipFrom.Clear();
        }

        private void AutoScrollWhileReordering(Point pos)
        {
            const double zone = 24;
            if (pos.Y < zone)
            {
                ListScroll.ScrollToVerticalOffset(Math.Max(0, ListScroll.VerticalOffset - 12));
            }
            else if (pos.Y > ListScroll.ActualHeight - zone)
            {
                ListScroll.ScrollToVerticalOffset(
                    Math.Min(ListScroll.ScrollableHeight, ListScroll.VerticalOffset + 12));
            }
        }

        private void EndTaskReorder()
        {
            var wasReordering = _reordering;

            _reorderArmed = false;
            _reordering = false;
            _reorderTask = null;

            if (wasReordering)
            {
                Mouse.OverrideCursor = null;
                if (Mouse.Captured == TaskList)
                {
                    Mouse.Capture(null);
                }

                AnimateDrop();
            }
        }

        /// <summary>松手后浮层滑回自己的槽位，并恢复原卡片。</summary>
        private void AnimateDrop()
        {
            var ghost = _dragGhost;
            var card = _dragCard;
            _dragGhost = null;
            _dragCard = null;

            if (ghost == null)
            {
                if (card != null) card.Opacity = 1;
                return;
            }

            var targetY = Canvas.GetTop(ghost);
            var targetX = Canvas.GetLeft(ghost);
            if (card != null)
            {
                var slot = card.TransformToAncestor(this).Transform(new Point(0, 0));
                targetY = slot.Y;
                targetX = slot.X;
            }

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var slideY = new DoubleAnimation(targetY, TimeSpan.FromMilliseconds(160))
            {
                EasingFunction = ease
            };
            slideY.Completed += (_, _) =>
            {
                DragLayer.Children.Remove(ghost);
                if (card != null) card.Opacity = 1;
            };

            ghost.BeginAnimation(Canvas.TopProperty, slideY);
            ghost.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(targetX, TimeSpan.FromMilliseconds(160))
            {
                EasingFunction = ease
            });
        }

        private FrameworkElement? ContainerOf(AppTask task)
        {
            var index = _view.IndexOf(task);
            if (index < 0) return null;
            return TaskList.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement;
        }

        private static TranslateTransform EnsureShift(FrameworkElement element)
        {
            if (element.RenderTransform is TranslateTransform existing) return existing;

            var shift = new TranslateTransform();
            element.RenderTransform = shift;
            return shift;
        }

        private static AppTask? FindTaskFromSource(DependencyObject? node)
        {
            while (node != null)
            {
                if (node is FrameworkElement element && element.DataContext is AppTask task)
                {
                    return task;
                }

                node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
            }

            return null;
        }

        // ================== 置顶 / 菜单 / 托盘 ==================

        private void Pin_Click(object sender, RoutedEventArgs e)
        {
            SetTopmost(!Topmost);
        }

        private void SetTopmost(bool value)
        {
            _settings.Topmost = value;
            Topmost = value;
            UpdatePinVisual();
            if (_editor != null)
            {
                _editor.Topmost = value;
                KeepDrawerBehind(_editor);
            }
            if (_exportDialog != null)
            {
                _exportDialog.Topmost = value;
                KeepDrawerBehind(_exportDialog);
            }
            if (_groupDialog != null)
            {
                _groupDialog.Topmost = value;
                KeepDrawerBehind(_groupDialog);
            }
            if (_versionDialog != null)
            {
                _versionDialog.Topmost = value;
                KeepDrawerBehind(_versionDialog);
            }
            if (_settingsDialog != null)
            {
                _settingsDialog.Topmost = value;
                KeepDrawerBehind(_settingsDialog);
            }
            if (_strip != null) _strip.Topmost = value;
            Store.SaveSettings(_settings);
        }

        private void UpdatePinVisual()
        {
            PinBtn.Foreground = Topmost
                ? (Brush)FindResource("B_Accent")
                : (Brush)FindResource("B_Text2");
            PinBtn.Background = Topmost
                ? (Brush)FindResource("B_AccentSoft")
                : Brushes.Transparent;
            PinBtn.ToolTip = Topmost ? "已置顶，点击取消" : "置顶显示";
            if (_trayPin != null) _trayPin.Checked = Topmost;
        }

        private void More_Click(object sender, RoutedEventArgs e)
        {
            GroupPopup.IsOpen = false;
            MenuPopup.IsOpen = !MenuPopup.IsOpen;
            if (MenuPopup.IsOpen)
            {
                UpdateAutoStartUi();
            }
        }

        private void MenuNew_Click(object sender, RoutedEventArgs e)
        {
            MenuPopup.IsOpen = false;
            OpenEditor(null);
        }

        private void MenuClearDone_Click(object sender, RoutedEventArgs e)
        {
            MenuPopup.IsOpen = false;
            ClearCompleted();
        }

        private void MenuAutoStart_Click(object sender, RoutedEventArgs e)
        {
            MenuPopup.IsOpen = false;
            ToggleAutoStart(!AutoStart.IsEnabled());
        }

        private void MenuSettings_Click(object sender, RoutedEventArgs e)
        {
            MenuPopup.IsOpen = false;
            if (_editor != null)
            {
                _editor.Activate();
                return;
            }
            if (_exportDialog != null)
            {
                _exportDialog.Activate();
                return;
            }
            if (_groupDialog != null)
            {
                _groupDialog.Activate();
                return;
            }
            if (_settingsDialog != null)
            {
                _settingsDialog.Activate();
                return;
            }

            CloseVersionDrawer();
            var dialog = new SettingsDialog
            {
                Topmost = Topmost
            };
            _settingsDialog = dialog;
            dialog.Closed += (_, _) =>
            {
                _settingsDialog = null;
                ScheduleCollapseCheck();
            };
            dialog.Activated += (_, _) => KeepDrawerBehind(dialog);
            ShowDrawer(dialog);
        }

        private void MenuVersion_Click(object sender, RoutedEventArgs e)
        {
            MenuPopup.IsOpen = false;
            if (_editor != null)
            {
                _editor.Activate();
                return;
            }
            if (_exportDialog != null)
            {
                _exportDialog.Activate();
                return;
            }
            if (_groupDialog != null)
            {
                _groupDialog.Activate();
                return;
            }
            if (_versionDialog != null)
            {
                _versionDialog.Activate();
                return;
            }

            CloseSettingsDrawer();
            var dialog = new VersionDialog
            {
                Topmost = Topmost
            };
            _versionDialog = dialog;
            dialog.Closed += (_, _) =>
            {
                _versionDialog = null;
                ScheduleCollapseCheck();
            };
            dialog.Activated += (_, _) => KeepDrawerBehind(dialog);
            ShowDrawer(dialog);
        }

        private void Theme_Click(object sender, RoutedEventArgs e)
        {
            ToggleTheme();
        }

        private void ToggleTheme()
        {
            ApplyTheme(ThemeManager.IsDark ? AppTheme.Light : AppTheme.Dark);
        }

        private void ApplyTheme(AppTheme theme)
        {
            ThemeManager.Apply(theme);
            _settings.Theme = theme.ToString();
            Store.SaveSettings(_settings);

            foreach (var task in _tasks)
            {
                task.RefreshTheme();
            }

            UpdateQuickPriorityUi();
            UpdatePinVisual();
            UpdateThemeUi();
            UpdateGroupUi();

            if (_editor != null)
            {
                _editor.RefreshTheme();
            }
        }

        private void UpdateThemeUi()
        {
            var dark = ThemeManager.IsDark;
            MoonIcon.Visibility = dark ? Visibility.Collapsed : Visibility.Visible;
            SunIcon.Visibility = dark ? Visibility.Visible : Visibility.Collapsed;
            ThemeBtn.ToolTip = dark ? "切换到亮色主题" : "切换到暗色主题";
            if (_trayTheme != null) _trayTheme.Checked = !dark;
        }

        private void MenuHide_Click(object sender, RoutedEventArgs e)
        {
            MenuPopup.IsOpen = false;
            HideToTray();
        }

        private void MenuExit_Click(object sender, RoutedEventArgs e)
        {
            MenuPopup.IsOpen = false;
            ExitApp();
        }

        private void ClearCompleted()
        {
            var done = _tasks.Where(t => t.IsDone).ToList();
            if (done.Count == 0)
            {
                ShowSnack("没有已完成的事项", false);
                return;
            }

            var result = MessageBox.Show(this,
                $"确定要清空 {done.Count} 项已完成的待办吗？此操作不可撤销。",
                "清空已完成", MessageBoxButton.OKCancel, MessageBoxImage.Question);

            if (result != MessageBoxResult.OK) return;

            foreach (var task in done)
            {
                task.PropertyChanged -= Task_PropertyChanged;
                _tasks.Remove(task);
            }

            ScheduleSave();
            RefreshView();
            ShowSnack($"已清空 {done.Count} 项已完成事项", false);
        }

        private void ToggleAutoStart(bool enable)
        {
            if (!AutoStart.SetEnabled(enable))
            {
                MessageBox.Show(this, "修改开机自启失败，请检查系统权限。", "DeskTodo",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                UpdateAutoStartUi();
                return;
            }

            _settings.AutoStart = enable;
            Store.SaveSettings(_settings);
            UpdateAutoStartUi();
            ShowSnack(enable ? "已开启开机自启" : "已关闭开机自启", false);
        }

        private void UpdateAutoStartUi()
        {
            var enabled = AutoStart.IsEnabled();
            AutoStartCheck.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            if (_trayAuto != null) _trayAuto.Checked = enabled;
        }

        private void CreateTray()
        {
            _trayIcon = AppIcon.Create();

            var menu = new WF.ContextMenuStrip
            {
                ShowImageMargin = false,
                Font = new System.Drawing.Font("Microsoft YaHei UI", 9f)
            };

            var show = new WF.ToolStripMenuItem("显示待办");
            show.Click += (_, _) => ShowFromTray();

            var add = new WF.ToolStripMenuItem("新建待办");
            add.Click += (_, _) =>
            {
                ShowFromTray();
                OpenEditor(null);
            };

            _trayPin = new WF.ToolStripMenuItem("置顶显示") { CheckOnClick = true, Checked = Topmost };
            _trayPin.Click += (_, _) => SetTopmost(_trayPin.Checked);

            _trayAuto = new WF.ToolStripMenuItem("开机自启") { CheckOnClick = true, Checked = AutoStart.IsEnabled() };
            _trayAuto.Click += (_, _) => ToggleAutoStart(_trayAuto.Checked);

            _trayCollapse = new WF.ToolStripMenuItem("贴边自动收起") { CheckOnClick = true, Checked = _settings.AutoCollapse };
            _trayCollapse.Click += (_, _) => SetAutoCollapse(_trayCollapse.Checked);

            _trayTheme = new WF.ToolStripMenuItem("浅色主题") { CheckOnClick = true, Checked = !ThemeManager.IsDark };
            _trayTheme.Click += (_, _) => ApplyTheme(_trayTheme.Checked ? AppTheme.Light : AppTheme.Dark);

            var exit = new WF.ToolStripMenuItem("退出 DeskTodo");
            exit.Click += (_, _) => ExitApp();

            menu.Items.Add(show);
            menu.Items.Add(add);
            menu.Items.Add(new WF.ToolStripSeparator());
            menu.Items.Add(_trayPin);
            menu.Items.Add(_trayCollapse);
            menu.Items.Add(_trayAuto);
            menu.Items.Add(_trayTheme);
            menu.Items.Add(new WF.ToolStripSeparator());
            menu.Items.Add(exit);

            _tray = new WF.NotifyIcon
            {
                Icon = _trayIcon,
                Text = "DeskTodo 桌面待办",
                Visible = true,
                ContextMenuStrip = menu
            };
            _tray.DoubleClick += (_, _) => ShowFromTray();
            _tray.BalloonTipClicked += (_, _) => ShowFromTray();
        }

        private void HideToTray()
        {
            _collapseTimer.Stop();
            if (_collapsed)
            {
                _collapsed = false;
                _strip?.Hide();
            }

            CloseDrawers();
            SaveWindowPosition();
            Hide();

            if (!_hiddenHintShown && _tray != null)
            {
                _hiddenHintShown = true;
                _tray.ShowBalloonTip(4000, "DeskTodo 仍在运行",
                    "双击托盘图标，或按 Ctrl+Alt+T 呼出待办清单。", WF.ToolTipIcon.None);
            }
        }

        private void ShowFromTray()
        {
            _collapseTimer.Stop();
            if (_collapsed)
            {
                _collapsed = false;
                _strip?.Hide();
            }

            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Topmost = _settings.Topmost;
            Activate();
            Focus();
        }

        private void Hide_Click(object sender, RoutedEventArgs e)
        {
            HideToTray();
        }

        private void ExitApp()
        {
            _exiting = true;
            _collapseTimer.Stop();
            CloseDrawers();
            SaveWindowPosition();
            SaveTasksNow();
            Store.SaveSettings(_settings);

            if (_strip != null)
            {
                _strip.Close();
                _strip = null;
            }

            if (_hwnd != IntPtr.Zero)
            {
                UnregisterHotKey(_hwnd, HotkeyId);
            }

            if (_tray != null)
            {
                _tray.Visible = false;
                _tray.Dispose();
                _tray = null;
            }

            _trayIcon?.Dispose();
            _trayIcon = null;

            System.Windows.Application.Current.Shutdown();
        }

        // ================== 窗口行为 ==================

        private void MainWindow_SourceInitialized(object? sender, EventArgs e)
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            _source = HwndSource.FromHwnd(_hwnd);
            _source?.AddHook(HwndHook);

            RegisterHotKey(_hwnd, HotkeyId, ModControl | ModAlt, VkT);
        }

        private IntPtr HwndHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmHotkey && wParam.ToInt32() == HotkeyId)
            {
                ShowFromTray();
                handled = true;
            }
            return IntPtr.Zero;
        }

        private void Header_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState != MouseButtonState.Pressed) return;
            if (FindAncestor<ButtonBase>(e.OriginalSource as DependencyObject) != null) return;

            _dragging = true;
            _dragMoved = false;
            _dragStartCursor = WF.Cursor.Position;
            _dragStartLeft = Left;
            _dragStartTop = Top;
            (sender as UIElement)?.CaptureMouse();
            e.Handled = true;
        }

        private void Header_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_dragging) return;
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                EndDrag();
                return;
            }

            var cursor = WF.Cursor.Position;
            var dx = cursor.X - _dragStartCursor.X;
            var dy = cursor.Y - _dragStartCursor.Y;
            if (!_dragMoved && Math.Abs(dx) + Math.Abs(dy) < 3) return;
            _dragMoved = true;

            var dpi = VisualTreeHelper.GetDpi(this);
            var left = _dragStartLeft + dx / dpi.DpiScaleX;
            var top = _dragStartTop + dy / dpi.DpiScaleY;
            ConstrainToScreen(ref left, ref top);
            Left = left;
            Top = top;
        }

        private void Header_MouseUp(object sender, MouseButtonEventArgs e)
        {
            EndDrag();
        }

        private void Header_LostMouseCapture(object sender, MouseEventArgs e)
        {
            EndDrag();
        }

        private void EndDrag()
        {
            if (!_dragging) return;
            _dragging = false;

            if (Mouse.Captured != null)
            {
                Mouse.Capture(null);
            }

            if (_dragMoved)
            {
                _dockEdge = DetectDockEdge();
                SaveWindowPosition();
            }
        }

        /// <summary>
        /// 限制窗口内容不越出当前显示器工作区，并在靠近四边时吸附（留 6px 间隙）。
        /// 透明阴影留白可以超出屏幕，但可见主界面始终完整显示。
        /// </summary>
        private void ConstrainToScreen(ref double left, ref double top)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var screen = WF.Screen.FromPoint(WF.Cursor.Position);
            var wa = screen.WorkingArea;

            var waLeft = wa.Left / dpi.DpiScaleX;
            var waTop = wa.Top / dpi.DpiScaleY;
            var waRight = wa.Right / dpi.DpiScaleX;
            var waBottom = wa.Bottom / dpi.DpiScaleY;

            const double threshold = 26;
            const double gap = 6;
            const double shellPad = 20; // 窗口四周透明阴影留白

            var minLeft = waLeft - shellPad;
            var maxLeft = waRight - Width + shellPad;
            var minTop = waTop - shellPad;
            var maxTop = waBottom - Height + shellPad;

            var loX = Math.Min(minLeft, maxLeft);
            var hiX = Math.Max(minLeft, maxLeft);
            var loY = Math.Min(minTop, maxTop);
            var hiY = Math.Max(minTop, maxTop);

            left = Math.Clamp(left, loX, hiX);
            top = Math.Clamp(top, loY, hiY);

            var snapLeft = waLeft + gap - shellPad;
            var snapRight = waRight - gap - Width + shellPad;
            var snapTop = waTop + gap - shellPad;
            var snapBottom = waBottom - gap - Height + shellPad;

            if (Math.Abs(left - snapLeft) <= threshold && snapLeft >= loX && snapLeft <= hiX) left = snapLeft;
            else if (Math.Abs(left - snapRight) <= threshold && snapRight >= loX && snapRight <= hiX) left = snapRight;

            if (Math.Abs(top - snapTop) <= threshold && snapTop >= loY && snapTop <= hiY) top = snapTop;
            else if (Math.Abs(top - snapBottom) <= threshold && snapBottom >= loY && snapBottom <= hiY) top = snapBottom;
        }

        private DockEdge DetectDockEdge()
        {
            var (waLeft, waTop, waRight, waBottom) = WorkAreaDip(ScreenForWindow());

            const double gap = 6;
            const double shellPad = 20;
            const double tol = 2;

            if (Math.Abs(Left - (waLeft + gap - shellPad)) <= tol) return DockEdge.Left;
            if (Math.Abs(Left - (waRight - gap - Width + shellPad)) <= tol) return DockEdge.Right;
            if (Math.Abs(Top - (waTop + gap - shellPad)) <= tol) return DockEdge.Top;
            if (Math.Abs(Top - (waBottom - gap - Height + shellPad)) <= tol) return DockEdge.Bottom;
            return DockEdge.None;
        }

        private void EnsureVisibleOnScreen()
        {
            if (_hwnd == IntPtr.Zero) return;

            var (waLeft, waTop, waRight, waBottom) = WorkAreaDip(ScreenForWindow());
            const double shellPad = 20;

            var loX = Math.Min(waLeft - shellPad, waRight - Width + shellPad);
            var hiX = Math.Max(waLeft - shellPad, waRight - Width + shellPad);
            var loY = Math.Min(waTop - shellPad, waBottom - Height + shellPad);
            var hiY = Math.Max(waTop - shellPad, waBottom - Height + shellPad);

            Left = Math.Round(Math.Clamp(Left, loX, hiX));
            Top = Math.Round(Math.Clamp(Top, loY, hiY));
        }

        private WF.Screen ScreenForWindow()
        {
            if (_hwnd != IntPtr.Zero)
            {
                return WF.Screen.FromHandle(_hwnd);
            }

            var dpi = VisualTreeHelper.GetDpi(this);
            var point = new System.Drawing.Point(
                (int)((Left + Width / 2) * dpi.DpiScaleX),
                (int)((Top + Height / 2) * dpi.DpiScaleY));
            return WF.Screen.FromPoint(point);
        }

        private (double Left, double Top, double Right, double Bottom) WorkAreaDip(WF.Screen screen)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var wa = screen.WorkingArea;
            return (wa.Left / dpi.DpiScaleX, wa.Top / dpi.DpiScaleY,
                    wa.Right / dpi.DpiScaleX, wa.Bottom / dpi.DpiScaleY);
        }

        private void Window_LocationChanged(object? sender, EventArgs e)
        {
            if (!_ready) return;

            if (_editor != null)
            {
                FollowDrawer(_editor);
            }
            if (_exportDialog != null)
            {
                FollowDrawer(_exportDialog);
            }
            if (_groupDialog != null)
            {
                FollowDrawer(_groupDialog);
            }
            if (_versionDialog != null)
            {
                FollowDrawer(_versionDialog);
            }
            if (_settingsDialog != null)
            {
                FollowDrawer(_settingsDialog);
            }

            _savePosTimer.Stop();
            _savePosTimer.Start();
        }

        private void Window_Deactivated(object? sender, EventArgs e)
        {
            MenuPopup.IsOpen = false;
            GroupPopup.IsOpen = false;
        }

        // ================== 贴边收起 ==================

        private void Shell_MouseEnter(object sender, MouseEventArgs e)
        {
            _collapseTimer.Stop();
        }

        private void Shell_MouseLeave(object sender, MouseEventArgs e)
        {
            ScheduleCollapseCheck();
        }

        private void MenuPopup_Closed(object? sender, EventArgs e)
        {
            ScheduleCollapseCheck();
        }

        private void AutoCollapse_Changed(object sender, RoutedEventArgs e)
        {
            if (!_ready || _suppressCollapseEvent) return;
            SetAutoCollapse(AutoCollapseToggle.IsChecked == true);
        }

        private void SetAutoCollapse(bool enabled)
        {
            if (_settings.AutoCollapse == enabled)
            {
                UpdateCollapseUi();
                return;
            }

            _settings.AutoCollapse = enabled;
            Store.SaveSettings(_settings);
            UpdateCollapseUi();

            if (!enabled)
            {
                ExpandFromDock(true);
            }
            else
            {
                ScheduleCollapseCheck();
            }
        }

        private void UpdateCollapseUi()
        {
            _suppressCollapseEvent = true;
            AutoCollapseToggle.IsChecked = _settings.AutoCollapse;
            _suppressCollapseEvent = false;
            if (_trayCollapse != null) _trayCollapse.Checked = _settings.AutoCollapse;
        }

        private void ScheduleCollapseCheck()
        {
            if (!_ready || !_loadedOnce) return;
            if (!_settings.AutoCollapse || _collapsed) return;
            if (_dockEdge == DockEdge.None || !IsVisible) return;

            _collapseTimer.Stop();
            _collapseTimer.Start();
        }

        private void AutoCollapseTick()
        {
            _collapseTimer.Stop();

            if (!_settings.AutoCollapse || _collapsed) return;
            if (_dockEdge == DockEdge.None || !IsVisible) return;
            if (_dragging || _editor != null || _exportDialog != null || _groupDialog != null ||
                _versionDialog != null || _settingsDialog != null) return;
            if (MenuPopup.IsOpen || GroupPopup.IsOpen) return;
            if (QuickBox.IsKeyboardFocusWithin) return;
            if (Snack.Visibility == Visibility.Visible) return;
            if (IsCursorInWindow(this, 20)) return;

            // 抽屉避让或用户拖动后，贴边位置可能已变化，收起前重新确认。
            var edge = DetectDockEdge();
            if (edge == DockEdge.None) return;
            _dockEdge = edge;

            CollapseToDock();
        }

        private void CollapseToDock()
        {
            if (_collapsed || _dockEdge == DockEdge.None) return;

            _collapsed = true;
            _collapseTimer.Stop();
            SaveWindowPosition();

            ShowDockStrip();
            Hide();
        }

        private void ExpandFromDock(bool activate)
        {
            if (!_collapsed)
            {
                if (activate) Activate();
                return;
            }

            _collapsed = false;
            _collapseTimer.Stop();
            _suppressStripExpand = false;
            _strip?.Hide();

            if (!IsVisible)
            {
                var previous = ShowActivated;
                ShowActivated = false;
                Show();
                ShowActivated = previous;
            }

            if (activate)
            {
                Activate();
                Focus();
            }
        }

        private DockStripWindow EnsureDockStrip()
        {
            if (_strip != null) return _strip;

            var strip = new DockStripWindow { Topmost = Topmost };
            strip.HoverEnter += (_, _) =>
            {
                if (_suppressStripExpand) return;
                ExpandFromDock(false);
            };
            strip.HoverLeave += (_, _) => _suppressStripExpand = false;
            strip.Clicked += (_, _) =>
            {
                _suppressStripExpand = false;
                ExpandFromDock(true);
            };

            _strip = strip;
            return strip;
        }

        private void ShowDockStrip()
        {
            var strip = EnsureDockStrip();
            strip.Configure(_dockEdge);
            UpdateStripCounts();
            strip.Topmost = Topmost;

            var (waLeft, waTop, waRight, waBottom) = WorkAreaDip(ScreenForWindow());

            double x;
            double y;
            switch (_dockEdge)
            {
                case DockEdge.Left:
                    x = waLeft;
                    y = Top + (Height - strip.Height) / 2;
                    break;
                case DockEdge.Right:
                    x = waRight - strip.Width;
                    y = Top + (Height - strip.Height) / 2;
                    break;
                case DockEdge.Top:
                    x = Left + (Width - strip.Width) / 2;
                    y = waTop;
                    break;
                default:
                    x = Left + (Width - strip.Width) / 2;
                    y = waBottom - strip.Height;
                    break;
            }

            const double edgePad = 8;
            x = Math.Clamp(x, waLeft + edgePad, Math.Max(waLeft + edgePad, waRight - edgePad - strip.Width));
            y = Math.Clamp(y, waTop + edgePad, Math.Max(waTop + edgePad, waBottom - edgePad - strip.Height));

            strip.Left = Math.Round(x);
            strip.Top = Math.Round(y);
            strip.Show();

            _suppressStripExpand = IsCursorInWindow(strip, 0);
        }

        private void UpdateStripCounts()
        {
            if (_strip == null) return;

            var high = _tasks.Count(t => !t.IsDone && t.Priority == 2);
            var medium = _tasks.Count(t => !t.IsDone && t.Priority == 1);
            var low = _tasks.Count(t => !t.IsDone && t.Priority == 0);
            _strip.SetCounts(high, medium, low);
        }

        private static bool IsCursorInWindow(Window window, double inset)
        {
            var position = WF.Cursor.Position;
            var dpi = VisualTreeHelper.GetDpi(window);
            var x = position.X / dpi.DpiScaleX;
            var y = position.Y / dpi.DpiScaleY;

            return x >= window.Left + inset && x <= window.Left + window.Width - inset &&
                   y >= window.Top + inset && y <= window.Top + window.Height - inset;
        }

        private void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (!MenuPopup.IsOpen && !GroupPopup.IsOpen) return;

            var source = e.OriginalSource as DependencyObject;

            if (MenuPopup.IsOpen && !IsSelfOrDescendant(source, MoreBtn) &&
                (MenuPopup.Child == null || !IsSelfOrDescendant(source, MenuPopup.Child)))
            {
                MenuPopup.IsOpen = false;
            }

            if (GroupPopup.IsOpen && !IsSelfOrDescendant(source, GroupTitleBtn) &&
                (GroupPopup.Child == null || !IsSelfOrDescendant(source, GroupPopup.Child)))
            {
                GroupPopup.IsOpen = false;
            }
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                MenuPopup.IsOpen = false;
                GroupPopup.IsOpen = false;
                if (Snack.Visibility == Visibility.Visible) HideSnack();
            }
            else if (e.Key == Key.N && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                OpenEditor(null);
                e.Handled = true;
            }
        }

        private void Window_Closing(object? sender, CancelEventArgs e)
        {
            if (!_exiting)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }

            SaveWindowPosition();
            SaveTasksNow();
            Store.SaveSettings(_settings);

            _clockTimer.Stop();
            _saveTimer.Stop();
            _snackTimer.Stop();
            _startupTimer.Stop();
            _collapseTimer.Stop();

            Store.DataDirChanging -= Store_DataDirChanging;
            Store.DataDirChanged -= Store_DataDirChanged;

            if (_strip != null)
            {
                _strip.Close();
                _strip = null;
            }

            if (_source != null)
            {
                _source.RemoveHook(HwndHook);
                _source = null;
            }

            if (_tray != null)
            {
                _tray.Visible = false;
                _tray.Dispose();
                _tray = null;
            }

            _trayIcon?.Dispose();
            _trayIcon = null;
        }

        // ================== 侧边栏 / 存储 ==================

        private void SaveWindowPosition()
        {
            if (!_ready) return;
            if (WindowState != WindowState.Normal) return;

            _settings.Left = Left;
            _settings.Top = Top;
            Store.SaveSettings(_settings);
        }

        private void ScheduleSave()
        {
            if (!_ready) return;
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        private void SaveTasksNow()
        {
            Store.SaveTasks(_tasks);
        }

        private void Store_DataDirChanging()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.Invoke(FlushBeforeDataDirChange);
                return;
            }

            FlushBeforeDataDirChange();
        }

        private void FlushBeforeDataDirChange()
        {
            _saveTimer.Stop();
            Store.SaveTasks(_tasks);
            SaveWindowPosition();
            Store.SaveSettings(_settings);
        }

        private void Store_DataDirChanged()
        {
            if (_exiting) return;
            Dispatcher.BeginInvoke(new Action(ReloadFromDataDir));
        }

        private void ReloadFromDataDir()
        {
            if (_exiting) return;

            _saveTimer.Stop();
            _savePosTimer.Stop();
            HideSnack();
            _notified.Clear();

            foreach (var task in _tasks)
            {
                task.PropertyChanged -= Task_PropertyChanged;
            }

            var groups = Store.LoadGroups();
            var tasks = Store.LoadTasks();
            _settings = Store.LoadSettings();
            _settings.AutoStart = AutoStart.IsEnabled();

            // 主题是界面偏好，不属于某个数据目录：切换目录时保持当前主题并写入新目录。
            _settings.Theme = ThemeManager.Current.ToString();

            _groups.Clear();
            foreach (var group in groups)
            {
                _groups.Add(group);
            }

            var migrated = false;
            _tasks.Clear();
            foreach (var task in tasks)
            {
                if (!_groups.Any(g => g.Id == task.GroupId))
                {
                    task.GroupId = TaskGroups.DefaultId;
                    migrated = true;
                }

                task.PropertyChanged += Task_PropertyChanged;
                _tasks.Add(task);
            }

            if (migrated) Store.SaveTasks(_tasks);

            _quickPriority = Math.Clamp(_settings.QuickPriority, 0, 2);
            _filter = ParseFilter(_settings.Filter);
            _sortMode = ParseSort(_settings.Sort);
            _groupFilterId = _groups.Any(g => g.Id == _settings.Group) ? _settings.Group : TaskGroups.AllId;
            if (_groupFilterId != _settings.Group)
            {
                _settings.Group = _groupFilterId;
                Store.SaveSettings(_settings);
            }

            _comparer.Mode = _sortMode;
            _view.CustomSort = _sortMode == TaskSortMode.Custom ? null : _comparer;
            _view.Filter = FilterPredicate;

            SetTopmost(_settings.Topmost);

            _ready = false;
            InitFilterUi();
            InitSortUi();
            _ready = true;

            if (!_settings.AutoCollapse && _collapsed)
            {
                ExpandFromDock(true);
            }

            UpdateQuickPriorityUi();
            UpdateQuickPlaceholder();
            UpdatePinVisual();
            UpdateThemeUi();
            UpdateCollapseUi();
            UpdateAutoStartUi();
            UpdateGroupUi();
            RefreshView();

            _settings.Left = Left;
            _settings.Top = Top;
            Store.SaveSettings(_settings);
        }

        // ================== 撤销提示 ==================

        private void ShowSnack(string text, bool canUndo)
        {
            SnackText.Text = text;
            SnackUndo.Visibility = canUndo ? Visibility.Visible : Visibility.Collapsed;
            if (!canUndo) _undoTask = null;
            Snack.Visibility = Visibility.Visible;
            _snackTimer.Stop();
            _snackTimer.Start();
        }

        private void HideSnack()
        {
            _snackTimer.Stop();
            Snack.Visibility = Visibility.Collapsed;
            _undoTask = null;
            _undoIndex = -1;
            SnackUndo.Visibility = Visibility.Collapsed;
            ScheduleCollapseCheck();
        }

        private void SnackUndo_Click(object sender, RoutedEventArgs e)
        {
            if (_undoTask != null)
            {
                var task = _undoTask;
                var index = Math.Clamp(_undoIndex, 0, _tasks.Count);
                task.PropertyChanged += Task_PropertyChanged;
                _tasks.Insert(index, task);
                ScheduleSave();
                RefreshView();
                _undoTask = null;
                _undoIndex = -1;
            }

            HideSnack();
        }

        // ================== 工具方法 ==================

        private static string Shorten(string text, int max)
        {
            if (string.IsNullOrEmpty(text)) return "";
            return text.Length <= max ? text : text.Substring(0, max) + "…";
        }

        private static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
        {
            while (node != null)
            {
                if (node is T match) return match;
                node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
            }
            return null;
        }

        private static bool IsSelfOrDescendant(DependencyObject? node, DependencyObject ancestor)
        {
            while (node != null)
            {
                if (node == ancestor) return true;
                node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
            }
            return false;
        }
    }
}