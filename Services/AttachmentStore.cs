using System;
using System.IO;
using System.Linq;
using System.Windows.Media.Imaging;
using DeskTodo.Models;

namespace DeskTodo.Services
{
    /// <summary>把附件复制到数据目录，并为每个附件生成稳定的磁盘文件名。</summary>
    public static class AttachmentStore
    {
        private static readonly string[] ImageExtensions =
        {
            ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".ico"
        };

        public static string RootDir => Path.Combine(Store.DataDir, "attachments");

        public static string DirFor(string taskId) =>
            Path.Combine(RootDir, SafeId(taskId));

        public static string PathOf(string taskId, TaskAttachment item) =>
            Path.Combine(DirFor(taskId), Path.GetFileName(item.StoredName));

        public static bool IsImagePath(string path) =>
            ImageExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

        public static TaskAttachment AddFile(string taskId, string sourcePath)
        {
            var dir = DirFor(taskId);
            Directory.CreateDirectory(dir);

            var ext = Path.GetExtension(sourcePath).ToLowerInvariant();
            var storedName = Guid.NewGuid().ToString("N") + ext;
            var target = Path.Combine(dir, storedName);
            File.Copy(sourcePath, target, false);

            return new TaskAttachment
            {
                Name = Path.GetFileName(sourcePath),
                StoredName = storedName,
                IsImage = IsImagePath(sourcePath),
                Size = new FileInfo(target).Length
            };
        }

        public static TaskAttachment AddImage(string taskId, BitmapSource image)
        {
            var dir = DirFor(taskId);
            Directory.CreateDirectory(dir);

            var storedName = Guid.NewGuid().ToString("N") + ".png";
            var target = Path.Combine(dir, storedName);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var stream = File.Create(target))
            {
                encoder.Save(stream);
            }

            return new TaskAttachment
            {
                Name = "粘贴图片 " + DateTime.Now.ToString("MMdd-HHmmss-fff") + ".png",
                StoredName = storedName,
                IsImage = true,
                Size = new FileInfo(target).Length
            };
        }

        public static void DeleteFile(string taskId, TaskAttachment item)
        {
            try
            {
                var path = PathOf(taskId, item);
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
                // 文件被占用或已删除时忽略，不影响待办数据。
            }
        }

        private static string SafeId(string taskId)
        {
            var safe = new string((taskId ?? "").Where(char.IsLetterOrDigit).ToArray());
            return safe.Length == 0 ? "default" : safe;
        }
    }
}