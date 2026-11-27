using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using DeskTodo.Models;

namespace DeskTodo.Services
{
    /// <summary>把事项整理成 CSV 或 Markdown 文本。</summary>
    public static class Exporter
    {
        public static string BuildCsv(IReadOnlyList<AppTask> tasks, IReadOnlyList<TaskGroup> groups)
        {
            var sb = new StringBuilder();
            sb.AppendLine("待办内容,所属分组,优先级,截止时间,状态,添加时间,完成时间,处理过程,备注");

            foreach (var task in Order(tasks, groups))
            {
                sb.Append(Csv(task.Title)).Append(',');
                sb.Append(Csv(GroupName(groups, task.GroupId))).Append(',');
                sb.Append(Csv(PriorityText(task.Priority))).Append(',');
                sb.Append(Csv(FormatTime(task.Due))).Append(',');
                sb.Append(Csv(task.IsDone ? "已完成" : "未完成")).Append(',');
                sb.Append(Csv(FormatTime(task.CreatedAt))).Append(',');
                sb.Append(Csv(FormatTime(task.CompletedAt))).Append(',');
                sb.Append(Csv(ProgressSummary(task))).Append(',');
                sb.Append(Csv(task.Note));
                sb.AppendLine();
            }

            return sb.ToString();
        }

        public static string BuildMarkdown(IReadOnlyList<AppTask> tasks, IReadOnlyList<TaskGroup> groups)
        {
            var ordered = Order(tasks, groups);
            var done = ordered.Count(t => t.IsDone);

            var sb = new StringBuilder();
            sb.AppendLine("# DeskTodo 事项导出");
            sb.AppendLine();
            sb.AppendLine($"导出时间：{DateTime.Now:yyyy-MM-dd HH:mm}　·　共 {ordered.Count} 项，已完成 {done} 项");
            sb.AppendLine();
            sb.AppendLine("| 待办内容 | 分组 | 优先级 | 截止时间 | 状态 | 添加时间 | 完成时间 | 处理过程 | 备注 |");
            sb.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- | --- |");

            foreach (var task in ordered)
            {
                sb.Append("| ").Append(Md(task.Title));
                sb.Append(" | ").Append(Md(GroupName(groups, task.GroupId)));
                sb.Append(" | ").Append(Md(PriorityText(task.Priority)));
                sb.Append(" | ").Append(Md(FormatTime(task.Due)));
                sb.Append(" | ").Append(task.IsDone ? "已完成" : "未完成");
                sb.Append(" | ").Append(Md(FormatTime(task.CreatedAt)));
                sb.Append(" | ").Append(Md(FormatTime(task.CompletedAt)));
                sb.Append(" | ").Append(Md(ProgressSummary(task)));
                sb.Append(" | ").Append(Md(task.Note));
                sb.AppendLine(" |");
            }

            return sb.ToString();
        }

        private static List<AppTask> Order(IReadOnlyList<AppTask> tasks, IReadOnlyList<TaskGroup> groups)
        {
            var order = new Dictionary<string, int>();
            for (var i = 0; i < groups.Count; i++)
            {
                order[groups[i].Id] = i;
            }

            return tasks
                .OrderBy(t => order.TryGetValue(t.GroupId, out var index) ? index : int.MaxValue)
                .ThenBy(t => t.Due ?? DateTime.MaxValue)
                .ThenBy(t => t.CreatedAt)
                .ToList();
        }

        private static string GroupName(IReadOnlyList<TaskGroup> groups, string? id) =>
            TaskGroups.NameOf(groups, id);

        private static string PriorityText(int priority) =>
            priority == 2 ? "高" : priority == 1 ? "中" : "低";

        private static string FormatTime(DateTime? time) =>
            time.HasValue ? time.Value.ToString("yyyy-MM-dd HH:mm") : "";

        /// <summary>把处理记录合并成“时间 说明；时间 说明”的一行文本。</summary>
        private static string ProgressSummary(AppTask task)
        {
            if (task.Progress.Count == 0) return "";

            var parts = task.Progress.Select(entry =>
            {
                var text = (entry.Text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
                while (text.Contains("  ")) text = text.Replace("  ", " ");

                var line = entry.Time.ToString("yyyy-MM-dd HH:mm");
                if (entry.Kind == TaskProgressKind.DueChange) line += " 【改期】";
                else if (entry.Kind == TaskProgressKind.PriorityChange) line += " 【优先级】";
                if (text.Length > 0) line += " " + text;
                if (entry.Attachments.Count > 0) line += "（附件 " + entry.Attachments.Count + "）";
                return line;
            });

            return string.Join("；", parts);
        }

        private static string Csv(string? value)
        {
            var text = value ?? "";
            if (text.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0) return text;
            return "\"" + text.Replace("\"", "\"\"") + "\"";
        }

        private static string Md(string? value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            return value
                .Replace("|", "\\|")
                .Replace("\r\n", "<br>")
                .Replace("\n", "<br>")
                .Replace("\r", "<br>");
        }
    }
}