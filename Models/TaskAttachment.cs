using System;

namespace DeskTodo.Models
{
    /// <summary>待办备注里的图片或文件附件，磁盘副本由 AttachmentStore 管理。</summary>
    public sealed class TaskAttachment
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "";
        public string StoredName { get; set; } = "";
        public bool IsImage { get; set; }
        public long Size { get; set; }

        public TaskAttachment Copy() => new()
        {
            Id = Id,
            Name = Name,
            StoredName = StoredName,
            IsImage = IsImage,
            Size = Size
        };
    }
}