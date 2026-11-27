using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using DeskTodo.Models;

namespace DeskTodo.Services
{
    public sealed class AppSettings
    {
        public double? Left { get; set; }
        public double? Top { get; set; }
        public bool Topmost { get; set; } = true;
        public string Filter { get; set; } = "All";
        public string Group { get; set; } = TaskGroups.AllId;
        public string Sort { get; set; } = "Due";
        public int QuickPriority { get; set; } = 1;
        public bool AutoStart { get; set; }
        public bool AutoCollapse { get; set; } = true;
        public string Theme { get; set; } = "Dark";
    }

    public static class Store
    {
        private static readonly object Sync = new();
        private static string? _dataDir;

        private sealed class LocationConfig
        {
            public string? DataDir { get; set; }
            public List<string>? Directories { get; set; }
        }

        /// <summary>切换开始前触发，供界面把尚未落盘的改动写入当前目录。</summary>
        public static event Action? DataDirChanging;

        /// <summary>活动数据目录切换完成后触发。</summary>
        public static event Action? DataDirChanged;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public static string DataDir
        {
            get
            {
                if (_dataDir == null)
                {
                    // 测试时可通过环境变量指向临时目录，避免动到真实数据。
                    var overrideDir = Environment.GetEnvironmentVariable("DESKTODO_DATA_DIR");
                    _dataDir = !string.IsNullOrWhiteSpace(overrideDir)
                        ? overrideDir!
                        : TryLoadLocation() ?? DefaultDataDir;
                }

                Directory.CreateDirectory(_dataDir);
                return _dataDir;
            }
        }

        /// <summary>默认数据目录（测试时环境变量优先）；也是保存目录指针的位置。</summary>
        public static string DefaultDataDir
        {
            get
            {
                var overrideDir = Environment.GetEnvironmentVariable("DESKTODO_DATA_DIR");
                return !string.IsNullOrWhiteSpace(overrideDir)
                    ? overrideDir!
                    : Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        "DeskTodo");
            }
        }

        private static string LocationPath => Path.Combine(DefaultDataDir, "location.json");

        public static bool IsActiveDataDir(string dir)
        {
            try
            {
                return PathsEqual(DataDir, dir);
            }
            catch
            {
                return false;
            }
        }

        public static bool IsDefaultDataDir(string dir)
        {
            try
            {
                return PathsEqual(DefaultDataDir, dir);
            }
            catch
            {
                return false;
            }
        }

        public static bool IsSamePath(string left, string right)
        {
            try
            {
                return PathsEqual(left, right);
            }
            catch
            {
                return false;
            }
        }

        public static bool IsKnownDataDir(string dir) =>
            KnownDataDirs.Any(known => IsSamePath(known, dir));

        /// <summary>默认目录、当前活动目录以及用户添加过的全部目录（去重后按加入顺序）。</summary>
        public static IReadOnlyList<string> KnownDataDirs
        {
            get
            {
                lock (Sync)
                {
                    return CollectDirectories(null);
                }
            }
        }

        /// <summary>把已有目录设为活动目录，不复制任何文件。</summary>
        public static bool SetActiveDataDir(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir))
            {
                throw new ArgumentException("请选择数据目录");
            }

            var target = Path.GetFullPath(dir.Trim());
            if (PathsEqual(DataDir, target)) return false;

            DataDirChanging?.Invoke();

            lock (Sync)
            {
                var current = Path.GetFullPath(DataDir);
                EnsureSeparate(current, target);

                Directory.CreateDirectory(target);
                SaveLocation(target, CollectDirectories(target));
                _dataDir = target;
            }

            DataDirChanged?.Invoke();
            return true;
        }

        /// <summary>切换到新目录，可选择是否把当前目录的数据复制过去。</summary>
        public static bool ChangeDataDir(string newDir, bool copyCurrent)
        {
            if (string.IsNullOrWhiteSpace(newDir))
            {
                throw new ArgumentException("请选择数据目录");
            }

            var target = Path.GetFullPath(newDir.Trim());
            var current = Path.GetFullPath(DataDir);
            if (PathsEqual(current, target)) return false;

            EnsureSeparate(current, target);

            DataDirChanging?.Invoke();

            lock (Sync)
            {
                current = Path.GetFullPath(DataDir);
                if (PathsEqual(current, target)) return false;

                Directory.CreateDirectory(target);
                if (copyCurrent)
                {
                    if (HasDeskTodoData(target))
                    {
                        throw new InvalidOperationException("该目录已包含 DeskTodo 数据，无法直接复制");
                    }

                    CopyAll(current, target);
                }

                SaveLocation(target, CollectDirectories(target));
                _dataDir = target;
            }

            DataDirChanged?.Invoke();
            return true;
        }

        /// <summary>从目录列表移除（不删除任何文件）；默认目录与活动目录不能移除。</summary>
        public static bool ForgetDataDir(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return false;

            var target = Path.GetFullPath(dir.Trim());
            if (IsDefaultDataDir(target) || IsActiveDataDir(target)) return false;

            lock (Sync)
            {
                var dirs = CollectDirectories(null)
                    .Where(known => !PathsEqual(known, target))
                    .ToList();
                SaveLocation(DataDir, dirs);
            }

            return true;
        }

        public static bool ContainsData(string dir)
        {
            try
            {
                return HasDeskTodoData(Path.GetFullPath(dir));
            }
            catch
            {
                return false;
            }
        }

        private static List<string> CollectDirectories(string? extra)
        {
            var result = new List<string>();

            void Add(string? dir)
            {
                if (string.IsNullOrWhiteSpace(dir)) return;
                string full;
                try
                {
                    full = Path.GetFullPath(dir);
                }
                catch
                {
                    return;
                }

                if (result.Any(known => PathsEqual(known, full))) return;
                result.Add(full);
            }

            Add(DefaultDataDir);
            Add(DataDir);

            var saved = LoadLocationConfig().Directories;
            if (saved != null)
            {
                foreach (var dir in saved) Add(dir);
            }

            Add(extra);
            return result;
        }

        private static void EnsureSeparate(string current, string target)
        {
            if (IsSameOrNested(target, current) || IsSameOrNested(current, target))
            {
                throw new InvalidOperationException("新目录不能与当前数据目录相同或互相包含");
            }
        }

        private static LocationConfig LoadLocationConfig()
        {
            try
            {
                if (!File.Exists(LocationPath)) return new LocationConfig();
                return JsonSerializer.Deserialize<LocationConfig>(
                    File.ReadAllText(LocationPath), JsonOptions) ?? new LocationConfig();
            }
            catch
            {
                return new LocationConfig();
            }
        }

        private static string? TryLoadLocation()
        {
            var dir = LoadLocationConfig().DataDir;
            return !string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir)
                ? Path.GetFullPath(dir)
                : null;
        }

        private static void SaveLocation(string active, List<string> directories)
        {
            Directory.CreateDirectory(DefaultDataDir);
            var config = new LocationConfig
            {
                DataDir = Path.GetFullPath(active),
                Directories = directories
            };

            WriteAtomic(LocationPath, JsonSerializer.Serialize(config, JsonOptions));
        }

        private static void CopyAll(string source, string target)
        {
            foreach (var file in Directory.EnumerateFiles(source))
            {
                var name = Path.GetFileName(file);
                if (string.Equals(name, "location.json", StringComparison.OrdinalIgnoreCase) ||
                    name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                File.Copy(file, Path.Combine(target, name), true);
            }

            foreach (var dir in Directory.EnumerateDirectories(source))
            {
                CopyDirectory(dir, Path.Combine(target, Path.GetFileName(dir)));
            }
        }

        private static void CopyDirectory(string source, string target)
        {
            Directory.CreateDirectory(target);
            foreach (var file in Directory.EnumerateFiles(source))
            {
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);
            }

            foreach (var dir in Directory.EnumerateDirectories(source))
            {
                CopyDirectory(dir, Path.Combine(target, Path.GetFileName(dir)));
            }
        }

        private static bool HasDeskTodoData(string dir) =>
            File.Exists(Path.Combine(dir, "tasks.json")) ||
            File.Exists(Path.Combine(dir, "groups.json")) ||
            Directory.Exists(Path.Combine(dir, "attachments"));

        private static bool IsSameOrNested(string path, string parent)
        {
            var p = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var q = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return PathsEqual(p, q) ||
                   p.StartsWith(q + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        private static bool PathsEqual(string left, string right) =>
            string.Equals(
                Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);

        private static string TasksPath => Path.Combine(DataDir, "tasks.json");
        private static string GroupsPath => Path.Combine(DataDir, "groups.json");
        private static string SettingsPath => Path.Combine(DataDir, "settings.json");

        public static List<AppTask> LoadTasks()
        {
            try
            {
                if (!File.Exists(TasksPath)) return new List<AppTask>();
                var json = File.ReadAllText(TasksPath);
                return JsonSerializer.Deserialize<List<AppTask>>(json, JsonOptions) ?? new List<AppTask>();
            }
            catch
            {
                TryBackup(TasksPath);
                return new List<AppTask>();
            }
        }

        public static void SaveTasks(IEnumerable<AppTask> tasks)
        {
            try
            {
                lock (Sync)
                {
                    var json = JsonSerializer.Serialize(tasks, JsonOptions);
                    WriteAtomic(TasksPath, json);
                }
            }
            catch
            {
                // 磁盘异常时静默失败，不打断使用。
            }
        }

        public static List<TaskGroup> LoadGroups()
        {
            try
            {
                if (!File.Exists(GroupsPath)) return CreateDefaultGroups();
                var json = File.ReadAllText(GroupsPath);
                var groups = JsonSerializer.Deserialize<List<TaskGroup>>(json, JsonOptions);
                return NormalizeGroups(groups ?? new List<TaskGroup>());
            }
            catch
            {
                TryBackup(GroupsPath);
                return CreateDefaultGroups();
            }
        }

        public static void SaveGroups(IEnumerable<TaskGroup> groups)
        {
            try
            {
                lock (Sync)
                {
                    var json = JsonSerializer.Serialize(groups, JsonOptions);
                    WriteAtomic(GroupsPath, json);
                }
            }
            catch
            {
            }
        }

        public static List<TaskGroup> CreateDefaultGroups() =>
            new() { new TaskGroup { Id = TaskGroups.DefaultId, Name = TaskGroups.DefaultName } };

        /// <summary>默认分组固定为第一项；丢弃空名、重复 ID 或重名的分组。</summary>
        public static List<TaskGroup> NormalizeGroups(List<TaskGroup> groups)
        {
            var result = CreateDefaultGroups();
            var ids = new HashSet<string> { TaskGroups.DefaultId };
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { TaskGroups.DefaultName };

            foreach (var group in groups)
            {
                if (group == null || string.IsNullOrWhiteSpace(group.Name)) continue;
                if (group.Id == TaskGroups.DefaultId) continue;

                var name = group.Name.Trim();
                if (!ids.Add(group.Id)) continue;
                if (!names.Add(name)) continue;

                result.Add(new TaskGroup { Id = group.Id, Name = name });
            }

            return result;
        }

        public static AppSettings LoadSettings()
        {
            try
            {
                if (!File.Exists(SettingsPath)) return new AppSettings();
                var json = File.ReadAllText(SettingsPath);
                return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            }
            catch
            {
                return new AppSettings();
            }
        }

        public static void SaveSettings(AppSettings settings)
        {
            try
            {
                lock (Sync)
                {
                    WriteAtomic(SettingsPath, JsonSerializer.Serialize(settings, JsonOptions));
                }
            }
            catch
            {
            }
        }

        private static void WriteAtomic(string path, string content)
        {
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, content);
            File.Move(tmp, path, true);
        }

        private static void TryBackup(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Copy(path, path + ".bak", true);
            }
            catch
            {
            }
        }
    }
}