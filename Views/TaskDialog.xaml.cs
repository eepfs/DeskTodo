using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DeskTodo.Models;
using DeskTodo.Services;
using Microsoft.Win32;

namespace DeskTodo.Views
{
    /// <summary>侧边编辑面板：非模态窗口，由主窗口负责定位与结果处理。</summary>
    public partial class TaskDialog : Window, IDrawerPanel
    {
        private const long MaxAttachmentBytes = 200L * 1024 * 1024;

        private readonly DispatcherTimer _deleteTimer;
        private readonly List<TaskAttachment> _attachments = new();
        private readonly List<TaskAttachment> _removedAttachments = new();
        private readonly List<TaskProgressEntry> _progress = new();
        private readonly List<TaskAttachment> _removedProgressAttachments = new();
        private readonly List<ProgressCard> _progressCards = new();
        private readonly HashSet<string> _addedPaths = new(StringComparer.OrdinalIgnoreCase);
        private bool _deleteArmed;
        private bool _closing;
        private bool _progressExpanded = true;
        private DateTime _calMonth;
        private DateTime _selectedDate;
        private DateTime _lastPopupClose = DateTime.MinValue;
        private TextBox? _calTarget;
        private IReadOnlyList<TaskGroup> _groups;
        private string _defaultGroupId;
        private string _taskId = "";
        private bool _editingExisting;
        private DateTime? _originalDue;
        private int _originalPriority;

        /// <summary>一条处理记录在面板中的可编辑控件；自动调整记录不提供编辑框。</summary>
        private sealed class ProgressCard
        {
            public TaskProgressEntry Entry = null!;
            public Border Root = null!;
            public TextBox? TimeBox;
            public TextBox? TextBox;
            public WrapPanel? Dock;
            public bool IsAuto => Entry.Kind != TaskProgressKind.Note;
        }

        public AppTask? Result { get; private set; }
        public bool Deleted { get; private set; }
        public bool Accepted { get; private set; }

        /// <summary>收起时滑入主界面后方所用的窗口位置。</summary>
        public double HideLeft { get; set; } = double.NaN;

        public TaskDialog(AppTask? task, IReadOnlyList<TaskGroup> groups, string defaultGroupId)
        {
            _groups = groups;
            _defaultGroupId = defaultGroupId;
            InitializeComponent();

            GroupCombo.ItemsSource = _groups;

            HourBox.ItemsSource = Enumerable.Range(0, 24).Select(h => h.ToString("00")).ToList();
            MinuteBox.ItemsSource = Enumerable.Range(0, 60).Select(m => m.ToString("00")).ToList();
            PreviewKeyDown += Dialog_PreviewKeyDown;
            CalPanel.PreviewKeyDown += Dialog_PreviewKeyDown;
            CalPopup.Closed += (_, _) =>
            {
                _lastPopupClose = DateTime.UtcNow;
                _calTarget = null;
                CalPopup.PlacementTarget = DueRow;
            };

            _deleteTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
            _deleteTimer.Tick += (_, _) => ResetDeleteButton();

            LoadTask(task);
            NoteBox.TextChanged += Input_TextChanged;
            DataObject.AddPastingHandler(NoteBox, NoteBox_Pasting);
            UpdatePlaceholders();

            Loaded += OnLoaded;
            Closed += (_, _) =>
            {
                _deleteTimer.Stop();
                if (!Accepted) DiscardAddedFiles();
            };
        }

        /// <summary>把面板切换到指定任务；传 null 表示新建。</summary>
        public void LoadTask(AppTask? task)
        {
            Result = null;
            Deleted = false;
            Accepted = false;
            CalPopup.IsOpen = false;
            ErrorText.Visibility = Visibility.Collapsed;
            ResetDeleteButton();

            DiscardAddedFiles();
            _removedAttachments.Clear();
            _attachments.Clear();
            _progress.Clear();
            _removedProgressAttachments.Clear();
            _editingExisting = task != null;
            _originalDue = task?.Due;
            _originalPriority = task?.Priority ?? 1;

            if (task != null)
            {
                _taskId = task.Id;
                foreach (var item in task.Attachments)
                {
                    _attachments.Add(item.Copy());
                }

                foreach (var entry in task.Progress
                             .OrderBy(e => e.Time)
                             .ThenBy(e => e.Kind)
                             .ThenBy(e => e.Id, StringComparer.Ordinal))
                {
                    _progress.Add(entry.Copy());
                }

                HeaderTitle.Text = "编辑待办";
                HeaderSubtitle.Visibility = Visibility.Collapsed;
                TitleBox.Text = task.Title;
                NoteBox.Text = task.Note;
                DueBox.Text = DueParser.Format(task.Due);
                SetPriority(task.Priority);
                SelectGroup(task.GroupId);
                DeleteBtn.Visibility = Visibility.Visible;

                var meta = "添加于 " + FormatMetaTime(task.CreatedAt);
                if (task.CompletedAt.HasValue)
                {
                    meta += " · 完成于 " + FormatMetaTime(task.CompletedAt.Value);
                }
                MetaText.Text = meta;
                MetaText.Visibility = Visibility.Visible;
            }
            else
            {
                _taskId = Guid.NewGuid().ToString("N");
                HeaderTitle.Text = "新建待办";
                HeaderSubtitle.Text = "为这件事设定截止时间与优先级";
                HeaderSubtitle.Visibility = Visibility.Visible;
                TitleBox.Text = "";
                NoteBox.Text = "";
                MetaText.Text = "";
                MetaText.Visibility = Visibility.Collapsed;

                var due = DateTime.Today.AddHours(20);
                if (due <= DateTime.Now) due = due.AddDays(1);
                DueBox.Text = DueParser.Format(due);
                SetPriority((int)TaskPriority.Medium);
                SelectGroup(_defaultGroupId);
                DeleteBtn.Visibility = Visibility.Collapsed;
            }

            _progressExpanded = task != null && task.Progress.Count > 0;
            RebuildAttachments();
            RebuildProgress();
            UpdatePlaceholders();
            if (IsLoaded) FocusTitle();
        }

        private static string FormatMetaTime(DateTime time)
        {
            return time.Year == DateTime.Now.Year
                ? time.ToString("M月d日 HH:mm")
                : time.ToString("yyyy年M月d日 HH:mm");
        }

        public void FocusTitle()
        {
            TitleBox.Focus();
            TitleBox.SelectAll();
        }

        /// <summary>主题切换后刷新手工绘制的部分。</summary>
        public void RefreshTheme()
        {
            ResetDeleteButton();
            if (CalPopup.IsOpen) RebuildCalendar();
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            Opacity = 1;
            FocusTitle();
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

        /// <summary>收起时滑回主界面后方，再真正关闭；结果由主窗口在 Closed 事件中处理。</summary>
        public void CloseWithAnimation()
        {
            if (_closing) return;
            _closing = true;
            CalPopup.IsOpen = false;
            _deleteTimer.Stop();

            var target = double.IsNaN(HideLeft) ? Left : HideLeft;
            var anim = new DoubleAnimation(Left, target, TimeSpan.FromMilliseconds(170))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };
            anim.Completed += (_, _) => Close();
            BeginAnimation(LeftProperty, anim);
        }

        private void SetPriority(int priority)
        {
            PriorityCombo.SelectedIndex = Math.Clamp(priority, 0, 2);
            UpdatePriorityDot();
        }

        private void PriorityCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdatePriorityDot();
            ErrorText.Visibility = Visibility.Collapsed;
        }

        private void UpdatePriorityDot()
        {
            PriorityDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, PriorityBrushKey(GetPriority()));
        }

        private void SelectGroup(string? groupId)
        {
            GroupCombo.SelectedValue = _groups.Any(g => g.Id == groupId)
                ? groupId
                : TaskGroups.DefaultId;
        }

        /// <summary>分组管理后刷新可选项，尽量保留当前选择。</summary>
        public void RefreshGroups(IReadOnlyList<TaskGroup> groups, string defaultGroupId)
        {
            var current = GroupCombo.SelectedValue as string;
            _groups = groups;
            _defaultGroupId = defaultGroupId;
            GroupCombo.ItemsSource = _groups;
            SelectGroup(current);
        }

        private int GetPriority()
        {
            return PriorityCombo.SelectedIndex is >= 0 and <= 2 ? PriorityCombo.SelectedIndex : 1;
        }

        private void UpdatePlaceholders()
        {
            // 聚焦时隐藏占位文字，避免光标与提示文字叠在一起。
            TitlePlaceholder.Visibility = TitleBox.Text.Length == 0 && !TitleBox.IsKeyboardFocused
                ? Visibility.Visible : Visibility.Collapsed;
            NotePlaceholder.Visibility = NoteBox.Text.Length == 0 && !NoteBox.IsKeyboardFocused
                ? Visibility.Visible : Visibility.Collapsed;
            DuePlaceholder.Visibility = DueBox.Text.Length == 0 && !DueBox.IsKeyboardFocused
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Input_FocusChanged(object sender, KeyboardFocusChangedEventArgs e)
        {
            UpdatePlaceholders();
        }

        private void Input_TextChanged(object sender, TextChangedEventArgs e)
        {
            ErrorText.Visibility = Visibility.Collapsed;
            UpdatePlaceholders();
        }

        private void ShowError(string message)
        {
            ErrorText.Text = message;
            ErrorText.Visibility = Visibility.Visible;
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            var title = TitleBox.Text.Trim();
            if (title.Length == 0)
            {
                ShowError("请输入待办内容");
                TitleBox.Focus();
                return;
            }

            if (!DueParser.TryParse(DueBox.Text, out var due))
            {
                ShowError("时间格式无法识别，试试：明天 18:00 或 2026-12-01 09:30");
                DueBox.Focus();
                return;
            }

            var progress = new List<TaskProgressEntry>();
            for (var i = 0; i < _progressCards.Count; i++)
            {
                var card = _progressCards[i];
                if (card.IsAuto)
                {
                    progress.Add(new TaskProgressEntry
                    {
                        Id = card.Entry.Id,
                        Time = card.Entry.Time,
                        Text = card.Entry.Text,
                        Kind = card.Entry.Kind,
                        DueFrom = card.Entry.DueFrom,
                        DueTo = card.Entry.DueTo,
                        PriorityFrom = card.Entry.PriorityFrom,
                        PriorityTo = card.Entry.PriorityTo,
                        Attachments = card.Entry.Attachments.Select(a => a.Copy()).ToList()
                    });
                    continue;
                }

                var text = card.TextBox!.Text.Trim();
                if (text.Length == 0 && card.Entry.Attachments.Count == 0) continue;

                if (!DueParser.TryParse(card.TimeBox!.Text, out var time) || !time.HasValue)
                {
                    ShowError("第 " + (i + 1) + " 条处理过程的时间无法识别，试试：今天 14:30 或 2026-12-01 09:30");
                    card.TimeBox.Focus();
                    card.TimeBox.SelectAll();
                    return;
                }

                progress.Add(new TaskProgressEntry
                {
                    Id = card.Entry.Id,
                    Time = time.Value,
                    Text = text,
                    Attachments = card.Entry.Attachments.Select(a => a.Copy()).ToList()
                });
            }

            // 界面按最新在前展示，存储统一按时间从旧到新排列。
            if (_editingExisting && !SameDueMinute(_originalDue, due))
            {
                progress.Add(CreateDueChangeEntry(_originalDue, due));
            }

            var priority = GetPriority();
            if (_editingExisting && priority != _originalPriority)
            {
                progress.Add(CreatePriorityChangeEntry(_originalPriority, priority));
            }

            progress = progress
                .OrderBy(entry => entry.Time)
                .ThenBy(entry => entry.Kind)
                .ThenBy(entry => entry.Id, StringComparer.Ordinal)
                .ToList();

            Result = new AppTask
            {
                Id = _taskId,
                Title = title,
                Note = NoteBox.Text.Trim(),
                Due = due,
                Priority = priority,
                GroupId = GroupCombo.SelectedValue as string ?? _defaultGroupId,
                Attachments = _attachments.Select(a => a.Copy()).ToList(),
                Progress = progress
            };

            CommitAttachments();
            Accepted = true;
            CloseWithAnimation();
        }

        private static bool SameDueMinute(DateTime? left, DateTime? right)
        {
            if (!left.HasValue || !right.HasValue) return left.HasValue == right.HasValue;

            var a = left.Value;
            var b = right.Value;
            return a.Year == b.Year && a.Month == b.Month && a.Day == b.Day &&
                   a.Hour == b.Hour && a.Minute == b.Minute;
        }

        private static TaskProgressEntry CreateDueChangeEntry(DateTime? from, DateTime? to)
        {
            var text = from.HasValue && to.HasValue
                ? "截止时间从 " + FormatMetaTime(from.Value) + " 调整为 " + FormatMetaTime(to.Value)
                : from.HasValue
                    ? "清除截止时间（原为 " + FormatMetaTime(from.Value) + "）"
                    : "设置截止时间为 " + FormatMetaTime(to!.Value);

            return new TaskProgressEntry
            {
                Kind = TaskProgressKind.DueChange,
                Time = DateTime.Now,
                Text = text,
                DueFrom = from,
                DueTo = to
            };
        }

        private static string PriorityName(int priority) => priority == 2 ? "高" : priority == 0 ? "低" : "中";

        private static string PriorityBrushKey(int priority) => priority == 2 ? "B_High" : priority == 0 ? "B_Low" : "B_Med";

        private static TaskProgressEntry CreatePriorityChangeEntry(int from, int to)
        {
            return new TaskProgressEntry
            {
                Kind = TaskProgressKind.PriorityChange,
                Time = DateTime.Now,
                Text = "优先级从「" + PriorityName(from) + "」调整为「" + PriorityName(to) + "」",
                PriorityFrom = from,
                PriorityTo = to
            };
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            CloseWithAnimation();
        }

        private void QuickDue_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is string text)
            {
                DueBox.Text = text;
                DueBox.Focus();
                DueBox.CaretIndex = DueBox.Text.Length;
            }
        }

        // ================== 备注图片与附件 ==================

        private void AddAttachment_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "选择要添加的附件",
                Multiselect = true,
                CheckFileExists = true,
                Filter = "所有文件 (*.*)|*.*"
            };

            if (dialog.ShowDialog(this) == true) AddFiles(dialog.FileNames);
        }

        private void Attachment_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
                ? DragDropEffects.Copy
                : DragDropEffects.None;
            e.Handled = true;
        }

        private void Attachment_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            {
                AddFiles(files);
            }
            e.Handled = true;
        }

        private void NoteBox_Pasting(object sender, DataObjectPastingEventArgs e)
        {
            if (TryPasteAttachment(e.DataObject))
            {
                e.CancelCommand();
            }
        }

        /// <summary>剪贴板里有图片或文件时转为附件；普通文字仍走默认粘贴。</summary>
        private bool TryPasteAttachment(IDataObject? data = null)
        {
            try
            {
                data ??= Clipboard.GetDataObject();
                if (data == null) return false;

                var hasText = data.GetDataPresent(DataFormats.UnicodeText) ||
                              data.GetDataPresent(DataFormats.Text) ||
                              data.GetDataPresent(DataFormats.StringFormat);

                // 截图只有位图；从网页复制文字常同时带文本，保持原来的文字粘贴。
                if (!hasText && data.GetDataPresent(DataFormats.Bitmap))
                {
                    var image = data.GetData(DataFormats.Bitmap) as BitmapSource ?? Clipboard.GetImage();
                    if (image != null)
                    {
                        AddPastedImage(image);
                        return true;
                    }
                }

                if (data.GetDataPresent(DataFormats.FileDrop) &&
                    data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
                {
                    AddFiles(files);
                    return true;
                }
            }
            catch
            {
                // 剪贴板被占用时退回默认粘贴。
            }

            return false;
        }

        private void AddFiles(IEnumerable<string> paths)
        {
            var added = 0;
            string? error = null;

            foreach (var path in paths)
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) continue;

                var info = new FileInfo(path);
                if (info.Length > MaxAttachmentBytes)
                {
                    error = "「" + info.Name + "」超过 200 MB，未添加";
                    continue;
                }

                try
                {
                    var item = AttachmentStore.AddFile(_taskId, path);
                    _attachments.Add(item);
                    _addedPaths.Add(AttachmentStore.PathOf(_taskId, item));
                    added++;
                }
                catch (Exception ex)
                {
                    error = "「" + info.Name + "」添加失败：" + ex.Message;
                }
            }

            if (added > 0)
            {
                ErrorText.Visibility = Visibility.Collapsed;
                RebuildAttachments();
            }

            if (error != null) ShowError(error);
        }

        private void AddPastedImage(BitmapSource image)
        {
            try
            {
                var item = AttachmentStore.AddImage(_taskId, image);
                _attachments.Add(item);
                _addedPaths.Add(AttachmentStore.PathOf(_taskId, item));
                ErrorText.Visibility = Visibility.Collapsed;
                RebuildAttachments();
            }
            catch (Exception ex)
            {
                ShowError("粘贴图片失败：" + ex.Message);
            }
        }

        private void RemoveAttachment(TaskAttachment item)
        {
            if (!_attachments.Remove(item)) return;

            var path = AttachmentStore.PathOf(_taskId, item);
            if (_addedPaths.Remove(path))
            {
                try
                {
                    if (File.Exists(path)) File.Delete(path);
                }
                catch
                {
                    // 文件暂时被占用时留作下次清理。
                }
            }
            else
            {
                _removedAttachments.Add(item);
            }

            ErrorText.Visibility = Visibility.Collapsed;
            RebuildAttachments();
        }

        private void OpenAttachment(TaskAttachment item)
        {
            var path = AttachmentStore.PathOf(_taskId, item);
            if (!File.Exists(path))
            {
                ShowError("附件文件已不存在，可能已被移动或删除");
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                ShowError("无法打开附件：" + ex.Message);
            }
        }

        private void RebuildAttachments()
        {
            AttachPanel.Children.Clear();

            foreach (var item in _attachments)
            {
                FrameworkElement card;
                if (item.IsImage)
                {
                    var thumb = TryLoadThumbnail(AttachmentStore.PathOf(_taskId, item));
                    card = thumb != null ? BuildImageCard(item, thumb) : BuildFileCard(item);
                }
                else
                {
                    card = BuildFileCard(item);
                }

                AttachPanel.Children.Add(card);
            }

            AttachScroll.Visibility = _attachments.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        private FrameworkElement BuildImageCard(TaskAttachment item, BitmapImage thumbnail)
        {
            var card = new Grid
            {
                Width = 64,
                Height = 64,
                Margin = new Thickness(0, 0, 6, 6),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                ToolTip = BuildAttachmentToolTip(item)
            };

            card.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(1),
                BorderBrush = (Brush)FindResource("B_Line"),
                Background = new ImageBrush(thumbnail) { Stretch = Stretch.UniformToFill }
            });

            var remove = CreateRemoveButton(item);
            remove.HorizontalAlignment = HorizontalAlignment.Right;
            remove.VerticalAlignment = VerticalAlignment.Top;
            remove.Margin = new Thickness(0, 3, 3, 0);
            card.Children.Add(remove);

            card.MouseLeftButtonUp += (_, _) => OpenAttachment(item);
            return card;
        }

        private FrameworkElement BuildFileCard(TaskAttachment item)
        {
            var border = new Border
            {
                Width = 162,
                Height = 44,
                Margin = new Thickness(0, 0, 6, 6),
                Padding = new Thickness(7, 0, 5, 0),
                CornerRadius = new CornerRadius(9),
                Background = (Brush)FindResource("B_SubtleFill"),
                BorderBrush = (Brush)FindResource("B_Line"),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                ToolTip = BuildAttachmentToolTip(item)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var ext = Path.GetExtension(item.Name).TrimStart('.');
            grid.Children.Add(new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(6),
                Background = (Brush)FindResource("B_AccentSoft"),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = ext.Length == 0 ? "?" : ext.ToUpperInvariant(),
                    FontSize = 8,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = (Brush)FindResource("B_AccentSoftText"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    MaxWidth = 22,
                    TextTrimming = TextTrimming.CharacterEllipsis
                }
            });

            var texts = new StackPanel
            {
                Margin = new Thickness(6, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            texts.Children.Add(new TextBlock
            {
                Text = item.Name,
                FontSize = 11,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = (Brush)FindResource("B_Text")
            });
            texts.Children.Add(new TextBlock
            {
                Text = SizeText(item.Size),
                FontSize = 9,
                Foreground = (Brush)FindResource("B_Text3"),
                Margin = new Thickness(0, 1, 0, 0)
            });
            Grid.SetColumn(texts, 1);
            grid.Children.Add(texts);

            var remove = CreateRemoveButton(item);
            remove.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(remove, 2);
            grid.Children.Add(remove);

            border.Child = grid;
            border.MouseLeftButtonUp += (_, _) => OpenAttachment(item);
            return border;
        }

        private Button CreateRemoveButton(TaskAttachment item)
        {
            var button = new Button
            {
                Style = (Style)FindResource("TinyIcon"),
                Width = 18,
                Height = 18,
                ToolTip = "移除",
                Content = new Border
                {
                    Width = 15,
                    Height = 15,
                    CornerRadius = new CornerRadius(8),
                    Background = new SolidColorBrush(Color.FromArgb(140, 0, 0, 0)),
                    Child = new TextBlock
                    {
                        Text = "✕",
                        Foreground = Brushes.White,
                        FontSize = 8,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                }
            };

            button.Click += (_, e) =>
            {
                e.Handled = true;
                RemoveAttachment(item);
            };
            return button;
        }

        private static BitmapImage? TryLoadThumbnail(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;

                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                image.DecodePixelWidth = 128;
                image.UriSource = new Uri(path, UriKind.Absolute);
                image.EndInit();
                image.Freeze();
                return image;
            }
            catch
            {
                return null;
            }
        }

        private static string BuildAttachmentToolTip(TaskAttachment item) =>
            item.Name + "\n" + (item.IsImage ? "图片" : "附件") + " · " + SizeText(item.Size) + "\n点击打开";

        private static string SizeText(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.#") + " KB";
            return (bytes / 1024.0 / 1024.0).ToString("0.#") + " MB";
        }

        /// <summary>保存成功：已提交的临时文件转正，被移除的旧附件从磁盘删除。</summary>
        private void CommitAttachments()
        {
            _addedPaths.Clear();

            foreach (var item in _removedAttachments)
            {
                AttachmentStore.DeleteFile(_taskId, item);
            }

            foreach (var item in _removedProgressAttachments)
            {
                AttachmentStore.DeleteFile(_taskId, item);
            }

            _removedAttachments.Clear();
            _removedProgressAttachments.Clear();
        }

        /// <summary>放弃编辑：删掉本次新复制进来的文件，已有附件保持不动。</summary>
        private void DiscardAddedFiles()
        {
            foreach (var path in _addedPaths)
            {
                try
                {
                    if (File.Exists(path)) File.Delete(path);
                }
                catch
                {
                    // 文件被占用时忽略，不影响数据。
                }
            }

            _addedPaths.Clear();
        }

        // ================== 处理过程 ==================

        private void RebuildProgress()
        {
            ProgressPanel.Children.Clear();
            _progressCards.Clear();

            // 处理过程按时间倒序展示，最新的记录在最上方。
            for (var i = _progress.Count - 1; i >= 0; i--)
            {
                var card = BuildProgressCard(_progress[i]);
                _progressCards.Add(card);
                ProgressPanel.Children.Add(card.Root);
            }

            UpdateProgressChrome();
            ApplyProgressExpanded();
        }

        private void ProgressToggle_Click(object sender, RoutedEventArgs e)
        {
            _progressExpanded = !_progressExpanded;
            ApplyProgressExpanded();
        }

        private void ApplyProgressExpanded()
        {
            ProgressBody.Visibility = _progressExpanded ? Visibility.Visible : Visibility.Collapsed;
            ProgressChevron.Data = Geometry.Parse(_progressExpanded ? "M1,3 L6,8 L11,3" : "M3,1 L8,6 L3,11");
            ProgressToggle.ToolTip = _progressExpanded ? "收起处理过程" : "展开处理过程";
        }

        private void UpdateProgressChrome()
        {
            var count = _progressCards.Count;
            var dueChanges = _progressCards.Count(c => c.Entry.Kind == TaskProgressKind.DueChange);
            var priorityChanges = _progressCards.Count(c => c.Entry.Kind == TaskProgressKind.PriorityChange);
            ProgressEmpty.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ProgressCountText.Text = "共 " + count + " 条" +
                                     (dueChanges > 0 ? " · 改期 " + dueChanges + " 次" : "") +
                                     (priorityChanges > 0 ? " · 优先级 " + priorityChanges + " 次" : "");
            ProgressCountText.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        private void AddProgress_Click(object sender, RoutedEventArgs e)
        {
            var entry = new TaskProgressEntry { Time = DateTime.Now };
            _progress.Add(entry);

            var card = BuildProgressCard(entry);
            _progressCards.Insert(0, card);
            ProgressPanel.Children.Insert(0, card.Root);
            UpdateProgressChrome();
            _progressExpanded = true;
            ApplyProgressExpanded();
            ErrorText.Visibility = Visibility.Collapsed;

            Dispatcher.BeginInvoke(new Action(() =>
            {
                card.Root.BringIntoView();
                card.TextBox?.Focus();
            }), DispatcherPriority.Input);
        }

        private ProgressCard BuildProgressCard(TaskProgressEntry entry)
        {
            if (entry.Kind != TaskProgressKind.Note) return BuildChangeCard(entry);

            var root = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = (Brush)FindResource("B_SubtleFill"),
                BorderBrush = (Brush)FindResource("B_Line"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 7, 7, 7),
                Margin = new Thickness(0, 0, 0, 6),
                AllowDrop = true
            };

            var dock = new WrapPanel
            {
                Margin = new Thickness(0, 6, 0, 0),
                Visibility = Visibility.Collapsed
            };

            var stack = new StackPanel();

            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var timeGrid = new Grid { Width = 150, VerticalAlignment = VerticalAlignment.Center };
            var timeBox = new TextBox
            {
                Style = (Style)FindResource("Input"),
                Height = 26,
                FontSize = 11,
                Padding = new Thickness(8, 0, 24, 0),
                MaxLength = 40,
                VerticalContentAlignment = VerticalAlignment.Center,
                Text = entry.Time.ToString("yyyy-MM-dd HH:mm"),
                ToolTip = "处理时间，可输入：今天 14:30 / 2026-12-01 09:30"
            };
            timeBox.TextChanged += (_, _) => ErrorText.Visibility = Visibility.Collapsed;
            AutomationProperties.SetName(timeBox, "处理时间");
            timeGrid.Children.Add(timeBox);

            var calBtn = new Button
            {
                Style = (Style)FindResource("TinyIcon"),
                Width = 20,
                Height = 20,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 3, 0),
                ToolTip = "从日历选择处理时间"
            };
            var calIcon = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M3,5 H21 V21 H3 Z M3,10 H21 M8,3 V7 M16,3 V7"),
                StrokeThickness = 1.7,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            };
            calIcon.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(
                    System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1)
            });
            calBtn.Content = new Viewbox { Width = 11, Height = 11, Child = calIcon };
            AutomationProperties.SetName(calBtn, "选择处理时间");
            calBtn.Click += (_, _) =>
            {
                var seed = DueParser.TryParse(timeBox.Text, out var parsed) && parsed.HasValue
                    ? parsed.Value
                    : DateTime.Now;
                OpenCalendar(timeBox, seed);
            };
            timeGrid.Children.Add(calBtn);
            head.Children.Add(timeGrid);

            var nowBtn = new Button
            {
                Content = "现在",
                Style = (Style)FindResource("ChipButton"),
                Height = 22,
                FontSize = 10,
                Padding = new Thickness(6, 0, 6, 0),
                Margin = new Thickness(4, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "把处理时间设置为当前时间"
            };
            nowBtn.Click += (_, _) =>
            {
                timeBox.Text = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                timeBox.CaretIndex = timeBox.Text.Length;
                timeBox.Focus();
            };
            Grid.SetColumn(nowBtn, 1);
            head.Children.Add(nowBtn);

            var imageBtn = CreateProgressActionButton("添加图片附件",
                "M3,5 H21 V19 H3 Z M3,15 L8,10 L12,14 L16,9 L21,14",
                () => PickProgressFiles(entry, true));
            Grid.SetColumn(imageBtn, 3);
            head.Children.Add(imageBtn);

            var fileBtn = CreateProgressActionButton("添加文件附件",
                "M6,2 H14 L18,6 V22 H6 Z M14,2 V7 H18",
                () => PickProgressFiles(entry, false));
            fileBtn.Margin = new Thickness(1, 0, 0, 0);
            Grid.SetColumn(fileBtn, 4);
            head.Children.Add(fileBtn);

            var removeBtn = CreateSmallRemoveX(() => RemoveProgressEntry(entry), "删除这条处理记录");
            removeBtn.Margin = new Thickness(1, 0, 0, 0);
            Grid.SetColumn(removeBtn, 5);
            head.Children.Add(removeBtn);

            stack.Children.Add(head);

            var textGrid = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            var textBox = new TextBox
            {
                Style = (Style)FindResource("Input"),
                MinHeight = 42,
                MaxHeight = 96,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalContentAlignment = VerticalAlignment.Top,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(8, 6, 8, 6),
                FontSize = 12,
                Text = entry.Text
            };
            var placeholder = new TextBlock
            {
                Text = "这步做了什么？例如：设计已更改，重新生成",
                Margin = new Thickness(9, 8, 8, 0),
                FontSize = 11.5,
                Foreground = (Brush)FindResource("B_Text3"),
                VerticalAlignment = VerticalAlignment.Top,
                TextWrapping = TextWrapping.Wrap,
                IsHitTestVisible = false
            };
            void SyncPlaceholder() =>
                placeholder.Visibility = textBox.Text.Length == 0 && !textBox.IsKeyboardFocused
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            AutomationProperties.SetName(textBox, "处理说明");
            textBox.TextChanged += (_, _) =>
            {
                entry.Text = textBox.Text;
                SyncPlaceholder();
                ErrorText.Visibility = Visibility.Collapsed;
            };
            textBox.GotKeyboardFocus += (_, _) => SyncPlaceholder();
            textBox.LostKeyboardFocus += (_, _) => SyncPlaceholder();
            SyncPlaceholder();
            textGrid.Children.Add(textBox);
            textGrid.Children.Add(placeholder);
            stack.Children.Add(textGrid);

            stack.Children.Add(dock);
            root.Child = stack;

            var card = new ProgressCard
            {
                Entry = entry,
                Root = root,
                TimeBox = timeBox,
                TextBox = textBox,
                Dock = dock
            };

            root.DragOver += Attachment_DragOver;
            root.Drop += (_, e) =>
            {
                if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
                {
                    AddProgressFiles(card, files);
                }
                e.Handled = true;
            };

            FillProgressDock(card);
            return card;
        }

        /// <summary>自动调整记录只读展示：记录时间 + 截止时间或优先级的前后对比。</summary>
        private ProgressCard BuildChangeCard(TaskProgressEntry entry)
        {
            var isDue = entry.Kind == TaskProgressKind.DueChange;
            var root = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = (Brush)FindResource("B_SubtleFill"),
                BorderBrush = (Brush)FindResource("B_Line"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 7, 7, 7),
                Margin = new Thickness(0, 0, 0, 6),
                ToolTip = string.IsNullOrEmpty(entry.Text) ? null : entry.Text
            };

            var stack = new StackPanel();

            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var tag = new Border
            {
                CornerRadius = new CornerRadius(5),
                Background = (Brush)FindResource("B_AccentSoft"),
                Padding = new Thickness(5, 1, 5, 1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = isDue ? "改期" : "优先级",
                    FontSize = 9.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = (Brush)FindResource("B_AccentSoftText")
                }
            };
            head.Children.Add(tag);

            var timeText = new TextBlock
            {
                Text = "记录于 " + entry.Time.ToString("M月d日 HH:mm"),
                FontSize = 10.5,
                Foreground = (Brush)FindResource("B_Text3"),
                Margin = new Thickness(7, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(timeText, 1);
            head.Children.Add(timeText);

            var removeBtn = CreateSmallRemoveX(() => RemoveProgressEntry(entry), "删除这条调整记录");
            removeBtn.Margin = new Thickness(1, 0, 0, 0);
            Grid.SetColumn(removeBtn, 3);
            head.Children.Add(removeBtn);

            stack.Children.Add(head);
            stack.Children.Add(isDue ? BuildDueChangeDetail(entry) : BuildPriorityChangeDetail(entry));

            root.Child = stack;
            return new ProgressCard { Entry = entry, Root = root };
        }

        private FrameworkElement BuildDueChangeDetail(TaskProgressEntry entry)
        {
            if (!entry.DueFrom.HasValue && !entry.DueTo.HasValue && !string.IsNullOrEmpty(entry.Text))
            {
                return BuildChangeTextDetail(entry.Text);
            }

            var detail = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            detail.Children.Add(new TextBlock
            {
                Text = "截止时间",
                FontSize = 11.5,
                Foreground = (Brush)FindResource("B_Text3"),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            });

            detail.Children.Add(new TextBlock
            {
                Text = entry.DueFrom.HasValue ? FormatMetaTime(entry.DueFrom.Value) : "未设定",
                FontSize = 11.5,
                Foreground = (Brush)FindResource("B_Text3"),
                VerticalAlignment = VerticalAlignment.Center,
                TextDecorations = entry.DueFrom.HasValue ? TextDecorations.Strikethrough : null
            });

            detail.Children.Add(new TextBlock
            {
                Text = "→",
                FontSize = 11.5,
                Foreground = (Brush)FindResource("B_Text3"),
                Margin = new Thickness(6, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            });

            detail.Children.Add(new TextBlock
            {
                Text = entry.DueTo.HasValue ? FormatMetaTime(entry.DueTo.Value) : "已清空",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource(entry.DueTo.HasValue ? "B_Text" : "B_Text3"),
                VerticalAlignment = VerticalAlignment.Center
            });
            return detail;
        }

        private FrameworkElement BuildPriorityChangeDetail(TaskProgressEntry entry)
        {
            if (!entry.PriorityFrom.HasValue && !entry.PriorityTo.HasValue && !string.IsNullOrEmpty(entry.Text))
            {
                return BuildChangeTextDetail(entry.Text);
            }

            var detail = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            if (entry.PriorityFrom.HasValue) AddPriorityToken(detail, entry.PriorityFrom.Value, false);
            else detail.Children.Add(BuildMutedText("未设定"));

            detail.Children.Add(new TextBlock
            {
                Text = "→",
                FontSize = 11.5,
                Foreground = (Brush)FindResource("B_Text3"),
                Margin = new Thickness(6, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            });

            if (entry.PriorityTo.HasValue) AddPriorityToken(detail, entry.PriorityTo.Value, true);
            else detail.Children.Add(BuildMutedText("未设定"));
            return detail;
        }

        private void AddPriorityToken(WrapPanel panel, int priority, bool strong)
        {
            panel.Children.Add(new System.Windows.Shapes.Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = (Brush)FindResource(PriorityBrushKey(priority)),
                VerticalAlignment = VerticalAlignment.Center
            });
            panel.Children.Add(new TextBlock
            {
                Text = PriorityName(priority),
                FontSize = strong ? 12 : 11.5,
                FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = (Brush)FindResource(strong ? "B_Text" : "B_Text3"),
                Margin = new Thickness(5, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        private TextBlock BuildMutedText(string text) => new()
        {
            Text = text,
            FontSize = 11.5,
            Foreground = (Brush)FindResource("B_Text3"),
            VerticalAlignment = VerticalAlignment.Center
        };

        private TextBlock BuildChangeTextDetail(string text) => new()
        {
            Text = text,
            FontSize = 12,
            Foreground = (Brush)FindResource("B_Text"),
            Margin = new Thickness(0, 6, 0, 0),
            TextWrapping = TextWrapping.Wrap
        };

        private Button CreateProgressActionButton(string tooltip, string pathData, Action click)
        {
            var button = new Button
            {
                Style = (Style)FindResource("TinyIcon"),
                Width = 21,
                Height = 21,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = tooltip
            };

            var path = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(pathData),
                StrokeThickness = 1.5,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            };
            path.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(
                    System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1)
            });

            button.Content = new Viewbox { Width = 12, Height = 12, Child = path };
            AutomationProperties.SetName(button, tooltip);
            button.Click += (_, _) => click();
            return button;
        }

        private Button CreateSmallRemoveX(Action click, string tooltip)
        {
            var button = new Button
            {
                Style = (Style)FindResource("TinyIcon"),
                Width = 18,
                Height = 18,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = tooltip,
                Content = new Border
                {
                    Width = 15,
                    Height = 15,
                    CornerRadius = new CornerRadius(8),
                    Background = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)),
                    Child = new TextBlock
                    {
                        Text = "✕",
                        Foreground = Brushes.White,
                        FontSize = 8,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                }
            };

            AutomationProperties.SetName(button, tooltip);
            button.Click += (_, e) =>
            {
                e.Handled = true;
                click();
            };
            return button;
        }

        private void FillProgressDock(ProgressCard card)
        {
            if (card.Dock == null) return;

            card.Dock.Children.Clear();

            foreach (var item in card.Entry.Attachments)
            {
                card.Dock.Children.Add(item.IsImage
                    ? BuildProgressImageChip(card, item)
                    : BuildProgressFileChip(card, item));
            }

            card.Dock.Visibility = card.Entry.Attachments.Count == 0
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        private FrameworkElement BuildProgressImageChip(ProgressCard card, TaskAttachment item)
        {
            var thumb = TryLoadThumbnail(AttachmentStore.PathOf(_taskId, item));
            var chip = new Grid
            {
                Width = 40,
                Height = 40,
                Margin = new Thickness(0, 0, 5, 5),
                Cursor = Cursors.Hand,
                ToolTip = BuildAttachmentToolTip(item)
            };

            chip.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(7),
                BorderThickness = new Thickness(1),
                BorderBrush = (Brush)FindResource("B_Line"),
                Background = thumb != null
                    ? new ImageBrush(thumb) { Stretch = Stretch.UniformToFill }
                    : (Brush)FindResource("B_SubtleFill")
            });

            var remove = CreateSmallRemoveX(() => RemoveProgressAttachment(card, item), "移除图片");
            remove.Width = 16;
            remove.Height = 16;
            remove.HorizontalAlignment = HorizontalAlignment.Right;
            remove.VerticalAlignment = VerticalAlignment.Top;
            remove.Margin = new Thickness(0, 2, 2, 0);
            chip.Children.Add(remove);

            chip.MouseLeftButtonUp += (_, _) => OpenAttachment(item);
            return chip;
        }

        private FrameworkElement BuildProgressFileChip(ProgressCard card, TaskAttachment item)
        {
            var border = new Border
            {
                Height = 26,
                MaxWidth = 172,
                Margin = new Thickness(0, 0, 5, 5),
                Padding = new Thickness(6, 0, 2, 0),
                CornerRadius = new CornerRadius(7),
                Background = (Brush)FindResource("B_SubtleFill"),
                BorderBrush = (Brush)FindResource("B_Line"),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                ToolTip = BuildAttachmentToolTip(item)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var ext = Path.GetExtension(item.Name).TrimStart('.');
            grid.Children.Add(new TextBlock
            {
                Text = ext.Length == 0 ? "?" : ext.ToUpperInvariant(),
                FontSize = 8,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("B_AccentSoftText"),
                VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 30,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            var name = new TextBlock
            {
                Text = item.Name,
                FontSize = 10,
                Foreground = (Brush)FindResource("B_Text"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(5, 0, 3, 0),
                MaxWidth = 96,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(name, 1);
            grid.Children.Add(name);

            var remove = CreateSmallRemoveX(() => RemoveProgressAttachment(card, item), "移除附件");
            remove.Width = 17;
            remove.Height = 17;
            Grid.SetColumn(remove, 2);
            grid.Children.Add(remove);

            border.Child = grid;
            border.MouseLeftButtonUp += (_, _) => OpenAttachment(item);
            return border;
        }

        private void PickProgressFiles(TaskProgressEntry entry, bool imagesOnly)
        {
            var dialog = new OpenFileDialog
            {
                Title = imagesOnly ? "选择处理过程图片" : "选择处理过程附件",
                Multiselect = true,
                CheckFileExists = true,
                Filter = imagesOnly
                    ? "图片文件|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp;*.tif;*.tiff|所有文件 (*.*)|*.*"
                    : "所有文件 (*.*)|*.*"
            };

            if (dialog.ShowDialog(this) != true) return;

            var card = _progressCards.FirstOrDefault(c => c.Entry == entry);
            if (card != null) AddProgressFiles(card, dialog.FileNames);
        }

        private void AddProgressFiles(ProgressCard card, IEnumerable<string> paths)
        {
            var added = 0;
            string? error = null;

            foreach (var path in paths)
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) continue;

                var info = new FileInfo(path);
                if (info.Length > MaxAttachmentBytes)
                {
                    error = "「" + info.Name + "」超过 200 MB，未添加";
                    continue;
                }

                try
                {
                    var item = AttachmentStore.AddFile(_taskId, path);
                    card.Entry.Attachments.Add(item);
                    _addedPaths.Add(AttachmentStore.PathOf(_taskId, item));
                    added++;
                }
                catch (Exception ex)
                {
                    error = "「" + info.Name + "」添加失败：" + ex.Message;
                }
            }

            if (added > 0)
            {
                ErrorText.Visibility = Visibility.Collapsed;
                FillProgressDock(card);
            }

            if (error != null) ShowError(error);
        }

        /// <summary>焦点在某条处理记录内时，把剪贴板里的图片或文件贴到这条记录。</summary>
        private bool TryPasteProgressClipboard(ProgressCard card)
        {
            if (card.IsAuto) return false;

            try
            {
                var data = Clipboard.GetDataObject();
                if (data == null) return false;

                var hasText = data.GetDataPresent(DataFormats.UnicodeText) ||
                              data.GetDataPresent(DataFormats.Text) ||
                              data.GetDataPresent(DataFormats.StringFormat);

                if (!hasText && data.GetDataPresent(DataFormats.Bitmap))
                {
                    var image = data.GetData(DataFormats.Bitmap) as BitmapSource ?? Clipboard.GetImage();
                    if (image != null)
                    {
                        var item = AttachmentStore.AddImage(_taskId, image);
                        card.Entry.Attachments.Add(item);
                        _addedPaths.Add(AttachmentStore.PathOf(_taskId, item));
                        ErrorText.Visibility = Visibility.Collapsed;
                        FillProgressDock(card);
                        return true;
                    }
                }

                if (data.GetDataPresent(DataFormats.FileDrop) &&
                    data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
                {
                    AddProgressFiles(card, files);
                    return true;
                }
            }
            catch
            {
                // 剪贴板被占用时退回普通粘贴。
            }

            return false;
        }

        private void RemoveProgressAttachment(ProgressCard card, TaskAttachment item)
        {
            if (!card.Entry.Attachments.Remove(item)) return;
            CleanupProgressAttachment(item);
            FillProgressDock(card);
            ErrorText.Visibility = Visibility.Collapsed;
        }

        /// <summary>移除处理记录中的附件：本次新加入的直接删除，原有的等保存后再删。</summary>
        private void CleanupProgressAttachment(TaskAttachment item)
        {
            var path = AttachmentStore.PathOf(_taskId, item);
            if (_addedPaths.Remove(path))
            {
                try
                {
                    if (File.Exists(path)) File.Delete(path);
                }
                catch
                {
                    // 文件暂时被占用时忽略，不影响数据。
                }
            }
            else
            {
                _removedProgressAttachments.Add(item);
            }
        }

        private void RemoveProgressEntry(TaskProgressEntry entry)
        {
            var card = _progressCards.FirstOrDefault(c => c.Entry == entry);
            if (card == null) return;

            foreach (var item in entry.Attachments.ToList())
            {
                CleanupProgressAttachment(item);
            }

            _progress.Remove(entry);
            _progressCards.Remove(card);
            ProgressPanel.Children.Remove(card.Root);
            UpdateProgressChrome();
            ErrorText.Visibility = Visibility.Collapsed;
        }

        // ================== 日历 + 时间选择 ==================

        private void PickDue_Click(object sender, RoutedEventArgs e)
        {
            var seed = DateTime.Today.AddHours(20);
            if (seed <= DateTime.Now) seed = seed.AddDays(1);
            if (DueParser.TryParse(DueBox.Text, out var parsed) && parsed.HasValue)
            {
                seed = parsed.Value;
            }

            OpenCalendar(DueBox, seed);
        }

        /// <summary>为截止时间或某条处理记录打开日历弹层。</summary>
        private void OpenCalendar(TextBox target, DateTime seed)
        {
            // 点击日历按钮时，StaysOpen=False 的弹层已因“点到外部”而关闭，这里不再重开。
            if ((DateTime.UtcNow - _lastPopupClose).TotalMilliseconds < 300) return;

            _selectedDate = seed.Date;
            _calMonth = new DateTime(seed.Year, seed.Month, 1);
            HourBox.SelectedIndex = seed.Hour;
            MinuteBox.SelectedIndex = seed.Minute;
            RebuildCalendar();

            _calTarget = target;
            CalPopup.PlacementTarget = target;
            CalPopup.IsOpen = true;
            Dispatcher.BeginInvoke(new Action(FocusSelectedDay), DispatcherPriority.Input);
        }

        private void FocusSelectedDay()
        {
            foreach (var button in DayGrid.Children.OfType<RadioButton>())
            {
                if (button.IsChecked == true)
                {
                    button.Focus();
                    return;
                }
            }
        }

        private void RebuildCalendar()
        {
            MonthLabel.Text = _calMonth.ToString("yyyy年M月");
            DayGrid.Children.Clear();

            var offset = ((int)_calMonth.DayOfWeek + 6) % 7;
            var start = _calMonth.AddDays(-offset);
            var today = DateTime.Today;

            for (var i = 0; i < 42; i++)
            {
                var day = start.AddDays(i);
                var muted = day.Month != _calMonth.Month;
                var tag = day.Date == today
                    ? (muted ? "muted-today" : "today")
                    : (muted ? "muted" : null);

                var button = new RadioButton
                {
                    Style = (Style)FindResource("CalDay"),
                    GroupName = "CalDay",
                    Content = day.Day.ToString(),
                    IsChecked = day.Date == _selectedDate,
                    Tag = tag
                };
                button.Click += (_, _) => SelectDay(day);
                DayGrid.Children.Add(button);
            }
        }

        private void SelectDay(DateTime day)
        {
            _selectedDate = day.Date;
            if (day.Month != _calMonth.Month || day.Year != _calMonth.Year)
            {
                _calMonth = new DateTime(day.Year, day.Month, 1);
                RebuildCalendar();
            }
        }

        private void PrevMonth_Click(object sender, RoutedEventArgs e)
        {
            _calMonth = _calMonth.AddMonths(-1);
            RebuildCalendar();
        }

        private void NextMonth_Click(object sender, RoutedEventArgs e)
        {
            _calMonth = _calMonth.AddMonths(1);
            RebuildCalendar();
        }

        private void CalConfirm_Click(object sender, RoutedEventArgs e)
        {
            ConfirmCalendar();
        }

        private void ConfirmCalendar()
        {
            var hour = HourBox.SelectedIndex < 0 ? 20 : HourBox.SelectedIndex;
            var minute = MinuteBox.SelectedIndex < 0 ? 0 : MinuteBox.SelectedIndex;
            var due = _selectedDate.Date.AddHours(hour).AddMinutes(minute);
            var target = _calTarget ?? DueBox;

            CalPopup.IsOpen = false;
            target.Text = due.ToString("yyyy-MM-dd HH:mm");
            target.CaretIndex = target.Text.Length;
            target.Focus();
        }

        private void CalCancel_Click(object sender, RoutedEventArgs e)
        {
            var target = _calTarget ?? DueBox;
            CalPopup.IsOpen = false;
            target.Focus();
        }

        private void CalClear_Click(object sender, RoutedEventArgs e)
        {
            var target = _calTarget ?? DueBox;
            CalPopup.IsOpen = false;
            target.Text = "";
            target.Focus();
        }

        private void Dialog_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (CalPopup.IsOpen)
            {
                if (HourBox.IsDropDownOpen || MinuteBox.IsDropDownOpen) return;

                if (e.Key == Key.Escape)
                {
                    CalPopup.IsOpen = false;
                    e.Handled = true;
                }
                else if (e.Key == Key.Enter)
                {
                    ConfirmCalendar();
                    e.Handled = true;
                }
                return;
            }

            var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
            var shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
            if ((e.Key == Key.V && ctrl) || (e.Key == Key.Insert && shift))
            {
                var focusedCard = _progressCards.FirstOrDefault(c => c.Root.IsKeyboardFocusWithin);
                if (focusedCard != null && TryPasteProgressClipboard(focusedCard))
                {
                    e.Handled = true;
                    return;
                }

                if (TryPasteAttachment())
                {
                    e.Handled = true;
                    return;
                }
            }

            if (e.Key == Key.Escape)
            {
                CloseWithAnimation();
                e.Handled = true;
            }
        }

        private void Delete_Click(object sender, RoutedEventArgs e)
        {
            if (!_deleteArmed)
            {
                _deleteArmed = true;
                DeleteBtn.Content = "确认删除？";
                DeleteBtn.Foreground = (Brush)FindResource("B_DangerStrong");
                _deleteTimer.Stop();
                _deleteTimer.Start();
                return;
            }

            Deleted = true;
            CloseWithAnimation();
        }

        private void ResetDeleteButton()
        {
            _deleteTimer.Stop();
            _deleteArmed = false;
            DeleteBtn.Content = "删除";
            DeleteBtn.Foreground = (Brush)FindResource("B_Danger");
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            CloseWithAnimation();
        }
    }
}