using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;

namespace DeskTodo.Models
{
    public enum TaskPriority
    {
        Low = 0,
        Medium = 1,
        High = 2
    }

    public sealed class AppTask : INotifyPropertyChanged
    {
        private string _title = "";
        private string _note = "";
        private string _groupId = TaskGroups.DefaultId;
        private DateTime? _due;
        private int _priority = (int)TaskPriority.Medium;
        private bool _isDone;
        private List<TaskAttachment> _attachments = new();
        private List<TaskProgressEntry> _progress = new();

        public string Id { get; set; } = Guid.NewGuid().ToString("N");

        public string Title
        {
            get => _title;
            set
            {
                if (_title == value) return;
                _title = value ?? "";
                OnPropertyChanged();
            }
        }

        public string Note
        {
            get => _note;
            set
            {
                if (_note == value) return;
                _note = value ?? "";
                OnPropertyChanged();
                OnPropertyChanged(nameof(NotePreview));
                OnPropertyChanged(nameof(NoteVisibility));
            }
        }

        public List<TaskAttachment> Attachments
        {
            get => _attachments;
            set
            {
                _attachments = value ?? new();
                OnPropertyChanged();
                OnPropertyChanged(nameof(NotePreview));
                OnPropertyChanged(nameof(NoteVisibility));
            }
        }

        public List<TaskProgressEntry> Progress
        {
            get => _progress;
            set
            {
                _progress = value ?? new();
                OnPropertyChanged();
                OnPropertyChanged(nameof(ProgressCount));
                OnPropertyChanged(nameof(HasProgress));
                OnPropertyChanged(nameof(ProgressText));
                OnPropertyChanged(nameof(ProgressVisibility));
                OnPropertyChanged(nameof(ProgressTooltip));
            }
        }

        public string GroupId
        {
            get => _groupId;
            set
            {
                var next = string.IsNullOrWhiteSpace(value) ? TaskGroups.DefaultId : value;
                if (_groupId == next) return;
                _groupId = next;
                OnPropertyChanged();
            }
        }

        public DateTime? Due
        {
            get => _due;
            set
            {
                if (_due == value) return;
                _due = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DueText));
                OnPropertyChanged(nameof(DueBrush));
                OnPropertyChanged(nameof(HasDue));
            }
        }

        public int Priority
        {
            get => _priority;
            set
            {
                if (_priority == value) return;
                _priority = Math.Max(0, Math.Min(2, value));
                OnPropertyChanged();
                OnPropertyChanged(nameof(PriorityText));
                OnPropertyChanged(nameof(PriorityBrush));
            }
        }

        public bool IsDone
        {
            get => _isDone;
            set
            {
                if (_isDone == value) return;
                _isDone = value;
                CompletedAt = value ? DateTime.Now : null;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CompletedAt));
                OnPropertyChanged(nameof(AgeText));
                OnPropertyChanged(nameof(DueText));
                OnPropertyChanged(nameof(DueBrush));
                OnPropertyChanged(nameof(DueVisibility));
            }
        }

        public DateTime CreatedAt { get; set; } = DateTime.Now;

        public DateTime? CompletedAt { get; set; }

        [JsonIgnore]
        public bool HasDue => _due.HasValue;

        [JsonIgnore]
        public string PriorityText => _priority == 2 ? "高" : _priority == 1 ? "中" : "低";

        [JsonIgnore]
        public Brush PriorityBrush => _priority == 2 ? Palette.High : _priority == 1 ? Palette.Medium : Palette.Low;

        [JsonIgnore]
        public string NotePreview
        {
            get
            {
                var text = _note.Replace("\r", " ").Replace("\n", " ").Trim();
                while (text.Contains("  ")) text = text.Replace("  ", " ");

                if (_attachments.Count > 0)
                {
                    var badge = "附件 " + _attachments.Count;
                    text = text.Length == 0 ? badge : text + " · " + badge;
                }

                return text;
            }
        }

        [JsonIgnore]
        public System.Windows.Visibility NoteVisibility =>
            string.IsNullOrWhiteSpace(_note) && _attachments.Count == 0
                ? System.Windows.Visibility.Collapsed
                : System.Windows.Visibility.Visible;

        [JsonIgnore]
        public int ProgressCount => _progress.Count;

        [JsonIgnore]
        public bool HasProgress => _progress.Count > 0;

        [JsonIgnore]
        public string ProgressText => "进展 " + ProgressCount;

        [JsonIgnore]
        public System.Windows.Visibility ProgressVisibility =>
            HasProgress ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

        [JsonIgnore]
        public string ProgressTooltip
        {
            get
            {
                if (!HasProgress) return "";

                var lines = _progress.AsEnumerable().Reverse().Take(8).Select(entry =>
                {
                    var text = (entry.Text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
                    while (text.Contains("  ")) text = text.Replace("  ", " ");
                    if (text.Length > 26) text = text.Substring(0, 26) + "…";
                    if (text.Length == 0)
                    {
                        text = entry.Attachments.Count > 0
                            ? "附件 " + entry.Attachments.Count
                            : "（无说明）";
                    }

                    var prefix = entry.Kind switch
                    {
                        TaskProgressKind.DueChange => "改期 · ",
                        TaskProgressKind.PriorityChange => "优先级 · ",
                        _ => ""
                    };
                    return "• " + entry.Time.ToString("M月d日 HH:mm") + "  " + prefix + text;
                }).ToList();

                if (ProgressCount > 8)
                {
                    lines.Add("… 还有 " + (ProgressCount - 8) + " 条更早记录");
                }

                return "处理过程：" + Environment.NewLine + string.Join(Environment.NewLine, lines);
            }
        }

        [JsonIgnore]
        public string AgeText
        {
            get
            {
                var end = _isDone ? (CompletedAt ?? DateTime.Now) : DateTime.Now;
                var span = end - CreatedAt;
                if (span < TimeSpan.Zero) span = TimeSpan.Zero;

                var hours = (long)Math.Floor(span.TotalHours);
                var prefix = _isDone ? "历时 " : "已持续 ";
                return hours < 1 ? prefix + "不到 1 小时" : prefix + hours + " 小时";
            }
        }

        [JsonIgnore]
        public string CreatedText => "添加于 " + FormatDate(CreatedAt);

        [JsonIgnore]
        public string DueText
        {
            get
            {
                if (!_due.HasValue) return "无期限";

                var due = _due.Value;
                var now = DateTime.Now;

                if (_isDone)
                    return "截止 " + FormatDate(due);

                if (due < now)
                {
                    var span = now - due;
                    if (span.TotalMinutes < 1) return "刚刚到期";
                    if (span.TotalMinutes < 60) return "已逾期 " + (int)span.TotalMinutes + " 分钟";
                    if (span.TotalHours < 24) return "已逾期 " + (int)span.TotalHours + " 小时";
                    return "已逾期 " + (int)span.TotalDays + " 天";
                }

                if (due.Date == now.Date) return "今天 " + due.ToString("HH:mm");
                if (due.Date == now.Date.AddDays(1)) return "明天 " + due.ToString("HH:mm");
                if (due.Date == now.Date.AddDays(2)) return "后天 " + due.ToString("HH:mm");
                if (due.Date == now.Date.AddDays(3)) return "大后天 " + due.ToString("HH:mm");

                var days = (due.Date - now.Date).TotalDays;
                if (days > 3 && days < 7)
                {
                    string[] week = { "周日", "周一", "周二", "周三", "周四", "周五", "周六" };
                    return week[(int)due.DayOfWeek] + " " + due.ToString("HH:mm");
                }

                return FormatDate(due);
            }
        }

        [JsonIgnore]
        public Brush DueBrush
        {
            get
            {
                if (_isDone) return Palette.Muted;
                if (!_due.HasValue) return Palette.Muted;
                var due = _due.Value;
                if (due < DateTime.Now) return Palette.High;
                if (due < DateTime.Now.AddHours(24)) return Palette.Warn;
                return Palette.Muted;
            }
        }

        [JsonIgnore]
        public System.Windows.Visibility DueVisibility => System.Windows.Visibility.Visible;

        private static string FormatDate(DateTime d)
        {
            var date = d.Year == DateTime.Now.Year
                ? d.ToString("M月d日")
                : d.ToString("yyyy年M月d日");
            return date + " " + d.ToString("HH:mm");
        }

        /// <summary>重新计算与当前时间相关的展示文本（到期倒计时、颜色）。</summary>
        public void RefreshTime()
        {
            OnPropertyChanged(nameof(DueText));
            OnPropertyChanged(nameof(DueBrush));
            OnPropertyChanged(nameof(AgeText));
        }

        /// <summary>主题切换后刷新依赖主题颜色的画刷。</summary>
        public void RefreshTheme()
        {
            OnPropertyChanged(nameof(DueBrush));
            OnPropertyChanged(nameof(PriorityBrush));
        }

        public AppTask Clone()
        {
            return new AppTask
            {
                Title = Title,
                Note = Note,
                GroupId = GroupId,
                Due = Due,
                Priority = Priority,
                CreatedAt = CreatedAt,
                Attachments = _attachments.Select(a => a.Copy()).ToList(),
                Progress = _progress.Select(p => p.Copy()).ToList()
            };
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? name = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }

    public static class Palette
    {
        public static Brush High => Resolve("B_High", "#FF7070");
        public static Brush Medium => Resolve("B_Med", "#F2B24C");
        public static Brush Low => Resolve("B_Low", "#5AA8FF");
        public static Brush Warn => Resolve("B_Med", "#F2B24C");
        public static Brush Muted => Resolve("B_Text3", "#8A8F9B");

        private static readonly Dictionary<string, Brush> Fallbacks = new();

        private static Brush Resolve(string key, string fallback)
        {
            if (Application.Current?.TryFindResource(key) is Brush brush) return brush;

            lock (Fallbacks)
            {
                if (!Fallbacks.TryGetValue(fallback, out var cached))
                {
                    cached = (SolidColorBrush)new BrushConverter().ConvertFromString(fallback)!;
                    cached.Freeze();
                    Fallbacks[fallback] = cached;
                }
                return cached;
            }
        }
    }
}