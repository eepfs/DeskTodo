using System;
using System.Collections.Generic;
using System.Reflection;

namespace DeskTodo.Core
{
    /// <summary>一次版本发布的信息。</summary>
    internal sealed class VersionRelease
    {
        public VersionRelease(string version, string notes)
        {
            Version = version;
            Notes = notes;
        }

        public string Version { get; }

        public string Notes { get; }

        public bool IsCurrent => string.Equals(Version, AppVersion.Display, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>版本号与历次版本的发布说明。</summary>
    internal static class AppVersion
    {
        public static string Display { get; } =
            "V" + (Assembly.GetExecutingAssembly().GetName().Version?.ToString(2) ?? "1.0");

        /// <summary>按发布时间倒序排列，发布新版本时在最前面追加。</summary>
        public static IReadOnlyList<VersionRelease> History { get; } = new[]
        {
            new VersionRelease("V1.0", "软件第一个发布版")
        };
    }
}