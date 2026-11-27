using System;

namespace DeskTodo.Models
{
    /// <summary>事项分组。默认分组固定存在，不可重命名或删除。</summary>
    public sealed class TaskGroup
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "";

        public TaskGroup Clone() => new() { Id = Id, Name = Name };

        public override string ToString() => Name;
    }

    public static class TaskGroups
    {
        public const string DefaultId = "default";
        public const string DefaultName = "默认分组";
        public const string AllId = "all";
        public const string AllName = "全部分组";

        public static string NameOf(System.Collections.Generic.IEnumerable<TaskGroup> groups, string? id)
        {
            foreach (var group in groups)
            {
                if (group.Id == id) return group.Name;
            }
            return DefaultName;
        }
    }
}