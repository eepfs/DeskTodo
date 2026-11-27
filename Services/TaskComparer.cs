using System;
using System.Collections;
using DeskTodo.Models;

namespace DeskTodo.Services
{
    public enum TaskSortMode
    {
        Due,
        Created,
        Priority,
        Custom
    }

    public sealed class TaskComparer : IComparer
    {
        public TaskSortMode Mode { get; set; } = TaskSortMode.Due;

        /// <summary>自定义排序时返回任务在底层集合中的位置。</summary>
        public Func<AppTask, int>? OrderOf { get; set; }

        public int Compare(object? x, object? y)
        {
            if (x is not AppTask a || y is not AppTask b) return 0;
            if (ReferenceEquals(a, b)) return 0;

            if (Mode == TaskSortMode.Custom)
            {
                var oa = OrderOf?.Invoke(a) ?? 0;
                var ob = OrderOf?.Invoke(b) ?? 0;
                if (oa != ob) return oa.CompareTo(ob);
                return a.CreatedAt.CompareTo(b.CreatedAt);
            }

            // 已完成事项统一沉底，最近完成的在前。
            if (a.IsDone != b.IsDone) return a.IsDone ? 1 : -1;
            if (a.IsDone)
            {
                var ca = a.CompletedAt ?? DateTime.MinValue;
                var cb = b.CompletedAt ?? DateTime.MinValue;
                var done = cb.CompareTo(ca);
                return done != 0 ? done : a.CreatedAt.CompareTo(b.CreatedAt);
            }

            switch (Mode)
            {
                case TaskSortMode.Created:
                    var created = b.CreatedAt.CompareTo(a.CreatedAt);
                    return created != 0 ? created : CompareDue(a, b);

                case TaskSortMode.Priority:
                    if (a.Priority != b.Priority) return b.Priority.CompareTo(a.Priority);
                    return CompareDue(a, b);

                default:
                    return CompareDue(a, b);
            }
        }

        /// <summary>截止时间越早越靠前；无截止时间排后面；同日再按优先级、创建时间。</summary>
        private static int CompareDue(AppTask a, AppTask b)
        {
            if (a.Due.HasValue != b.Due.HasValue) return a.Due.HasValue ? -1 : 1;

            if (a.Due.HasValue && b.Due.HasValue)
            {
                var due = a.Due.Value.CompareTo(b.Due.Value);
                if (due != 0) return due;
            }

            if (a.Priority != b.Priority) return b.Priority.CompareTo(a.Priority);
            return a.CreatedAt.CompareTo(b.CreatedAt);
        }
    }
}