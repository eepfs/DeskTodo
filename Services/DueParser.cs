using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace DeskTodo.Services
{
    /// <summary>
    /// 解析用户输入的截止时间，支持：
    /// “今晚 / 明天 9:30 / 后天 18:00 / 12-01 09:00 / 2026-12-01 09:30 / 18:00” 等写法。
    /// </summary>
    public static class DueParser
    {
        private static readonly string[] DateTimeFormats =
        {
            "yyyy-M-d H:m", "yyyy/M/d H:m", "yyyy.M.d H:m", "yyyy-M-d HH:mm", "yyyy/M/d HH:mm",
            "yyyy-M-d", "yyyy/M/d", "yyyy.M.d",
            "M-d H:m", "M/d H:m", "M.d H:m", "M月d日 H:m", "M月d日",
            "M-d", "M/d", "M.d"
        };

        public static bool TryParse(string? input, out DateTime? due)
        {
            due = null;
            var text = (input ?? "").Trim();
            if (text.Length == 0) return true;

            text = text.Replace('：', ':').Replace('点', ':').Replace("分", "").Trim();
            var now = DateTime.Now;
            var baseDate = now.Date;
            var hasDayWord = false;
            var defaultEvening = false;

            if (text.StartsWith("大后天", StringComparison.Ordinal))
            {
                baseDate = now.Date.AddDays(3);
                text = text.Substring(3).Trim();
                hasDayWord = true;
            }
            else if (text.StartsWith("后天", StringComparison.Ordinal))
            {
                baseDate = now.Date.AddDays(2);
                text = text.Substring(2).Trim();
                hasDayWord = true;
            }
            else if (text.StartsWith("明天", StringComparison.Ordinal) || text.StartsWith("明日", StringComparison.Ordinal) ||
                     text.StartsWith("明晚", StringComparison.Ordinal))
            {
                baseDate = now.Date.AddDays(1);
                defaultEvening = text.StartsWith("明晚", StringComparison.Ordinal);
                text = text.Substring(2).Trim();
                hasDayWord = true;
            }
            else if (text.StartsWith("今天", StringComparison.Ordinal) || text.StartsWith("今日", StringComparison.Ordinal) ||
                     text.StartsWith("今晚", StringComparison.Ordinal))
            {
                baseDate = now.Date;
                defaultEvening = text.StartsWith("今晚", StringComparison.Ordinal);
                text = text.Substring(2).Trim();
                hasDayWord = true;
            }

            // 只写了时间，如 “18:30” / “9:00”
            if (TimeOnlyRegex.IsMatch(text))
            {
                if (TryReadTime(text, out var h, out var m))
                {
                    if (defaultEvening && h < 12) h += 12;
                    var dt = baseDate.AddHours(h).AddMinutes(m);
                    if (!hasDayWord && dt < now) dt = dt.AddDays(1);
                    due = dt;
                    return true;
                }
            }

            if (hasDayWord)
            {
                if (text.Length == 0)
                {
                    due = baseDate.AddHours(defaultEvening ? 20 : 23).AddMinutes(defaultEvening ? 0 : 59);
                    return true;
                }

                if (TimeOnlyRegex.IsMatch(text) && TryReadTime(text, out var h2, out var m2))
                {
                    due = baseDate.AddHours(h2).AddMinutes(m2);
                    return true;
                }

                // “明天 12-01” 这类组合不常见，交回通用解析
                if (DateTime.TryParse(baseDate.ToString("yyyy-MM-dd") + " " + text,
                        CultureInfo.GetCultureInfo("zh-CN"), DateTimeStyles.None, out var combined))
                {
                    due = combined;
                    return true;
                }
            }

            if (DateTime.TryParseExact(text, DateTimeFormats, CultureInfo.InvariantCulture,
                    DateTimeStyles.AllowWhiteSpaces, out var parsed))
            {
                var hasTime = HasExplicitTime(text);
                if (!hasTime) parsed = parsed.Date.AddHours(23).AddMinutes(59);
                if (!HasFourDigitYear(text) && parsed < now.AddDays(-1)) parsed = parsed.AddYears(1);
                due = parsed;
                return true;
            }

            if (DateTime.TryParse(text, CultureInfo.GetCultureInfo("zh-CN"), DateTimeStyles.None, out var general))
            {
                if (!HasExplicitTime(text)) general = general.Date.AddHours(23).AddMinutes(59);
                due = general;
                return true;
            }

            return false;
        }

        public static string Format(DateTime? due) =>
            due.HasValue ? due.Value.ToString("yyyy-MM-dd HH:mm") : "";

        private static readonly Regex TimeOnlyRegex =
            new(@"^\d{1,2}\s*:\s*\d{0,2}$", RegexOptions.Compiled);

        private static bool TryReadTime(string text, out int hour, out int minute)
        {
            hour = 0;
            minute = 0;
            var parts = text.Split(':');
            if (!int.TryParse(parts[0], out hour) || hour < 0 || hour > 23) return false;
            if (parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[1]))
            {
                if (!int.TryParse(parts[1], out minute) || minute < 0 || minute > 59) return false;
            }
            return true;
        }

        private static bool HasExplicitTime(string text) =>
            text.Contains(':') || Regex.IsMatch(text, @"\d{1,2}\s*:\s*\d{2}");

        private static bool HasFourDigitYear(string text) =>
            Regex.IsMatch(text, @"(19|20)\d{2}");
    }
}