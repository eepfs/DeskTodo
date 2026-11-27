using System;
using System.Collections.Generic;
using System.Linq;

namespace DeskTodo.Models
{
    public enum TaskProgressKind
    {
        Note = 0,
        DueChange = 1,
        PriorityChange = 2
    }

    /// <summary>待办的一次处理记录：处理时间、经过说明，以及图片或文件附件。</summary>
    public sealed class TaskProgressEntry
    {
        private List<TaskAttachment> _attachments = new();

        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public DateTime Time { get; set; } = DateTime.Now;
        public string Text { get; set; } = "";
        public TaskProgressKind Kind { get; set; } = TaskProgressKind.Note;
        public DateTime? DueFrom { get; set; }
        public DateTime? DueTo { get; set; }
        public int? PriorityFrom { get; set; }
        public int? PriorityTo { get; set; }

        public List<TaskAttachment> Attachments
        {
            get => _attachments;
            set => _attachments = value ?? new();
        }

        public TaskProgressEntry Copy() => new()
        {
            Id = Id,
            Time = Time,
            Text = Text,
            Kind = Kind,
            DueFrom = DueFrom,
            DueTo = DueTo,
            PriorityFrom = PriorityFrom,
            PriorityTo = PriorityTo,
            Attachments = _attachments.Select(a => a.Copy()).ToList()
        };
    }
}