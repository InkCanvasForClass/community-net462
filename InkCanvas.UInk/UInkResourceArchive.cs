using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using InkUInk.Model;

namespace InkUInk
{
    /// <summary>有界读取 .uink.extra；资源始终留在内存中，不解压到文件系统。</summary>
    public sealed class UInkResourceArchive : IDisposable
    {
        private const int MaxEntries = 1024;
        private const int MaxEntryBytes = 32 * 1024 * 1024;
        private const int MaxTotalBytes = 128 * 1024 * 1024;
        private readonly ZipArchive archive;
        private readonly Dictionary<string, ZipArchiveEntry> entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        private readonly Dictionary<string, byte[]> cache = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        private long expandedBytes;

        private UInkResourceArchive(ZipArchive archive)
        {
            this.archive = archive;
            if (archive.Entries.Count > MaxEntries) throw new InvalidDataException("UInk 资源包条目过多");
            long declaredBytes = 0;
            foreach (var entry in archive.Entries)
            {
                string path = NormalizePath(entry.FullName);
                if (path == null) continue;
                if (entry.Length < 0 || entry.Length > MaxTotalBytes - declaredBytes)
                    throw new InvalidDataException("UInk 资源包超过解压大小限制");
                declaredBytes += entry.Length;
                bool usable = entry.Length <= MaxEntryBytes && entry.Length / 250.0 <= entry.CompressedLength;
                entries[path] = usable && !entries.ContainsKey(path) ? entry : null;
            }
        }

        internal static string NormalizePath(string path)
        {
            if (string.IsNullOrEmpty(path) || path.Contains(":") || path.Contains("\\") || path.Any(char.IsControl)) return null;
            if (path.Split('/').Any(part => part.Length == 0 || part == "." || part == "..")) return null;
            try { return path.Normalize(NormalizationForm.FormC); }
            catch (ArgumentException) { return null; }
        }

        public static UInkResourceArchive Open(string archivePath)
        {
            if (archivePath == null || !File.Exists(archivePath)) return null;
            var stream = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            ZipArchive zip = null;
            try
            {
                if (stream.Length > MaxTotalBytes) throw new InvalidDataException("UInk 资源包超过文件大小限制");
                zip = new ZipArchive(stream, ZipArchiveMode.Read);
                return new UInkResourceArchive(zip);
            }
            catch
            {
                zip?.Dispose();
                stream.Dispose();
                throw;
            }
        }

        public byte[] Read(string path)
        {
            path = NormalizePath(path);
            if (path == null || !entries.TryGetValue(path, out var entry) || entry == null) return null;
            if (cache.TryGetValue(path, out var cached)) return cached;

            using (var stream = entry.Open())
            {
                var bytes = new byte[(int)entry.Length];
                int count = 0;
                while (count < bytes.Length)
                {
                    int read = stream.Read(bytes, count, bytes.Length - count);
                    if (read == 0) throw new InvalidDataException("UInk 资源长度与 ZIP 目录不符");
                    count += read;
                    expandedBytes += read;
                    if (expandedBytes > MaxTotalBytes) throw new InvalidDataException("UInk 资源超出解压预算");
                }
                if (stream.ReadByte() != -1) throw new InvalidDataException("UInk 资源超出 ZIP 声明长度");
                cache.Add(path, bytes);
                return bytes;
            }
        }

        public void Dispose() => archive.Dispose();

        internal static HashSet<string> Paths(IEnumerable<UInkLayer> layers) => new HashSet<string>(
            layers.SelectMany(layer => layer.Blocks.OfType<UInkMedia>()).Select(media =>
                NormalizePath(media.Path) ?? throw new InvalidDataException("无效的 UInk 资源路径：" + media.Path)), StringComparer.Ordinal);

        internal static void WriteUnion(string temp, string oldPath, HashSet<string> old,
            string sourcePath, HashSet<string> needed, IEnumerable<UInkLayer> layers, List<string> warnings)
        {
            var supplied = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (var media in layers.SelectMany(layer => layer.Blocks.OfType<UInkMedia>()))
            {
                if (media.ResourceData == null) continue;
                if (supplied.TryGetValue(media.Path, out var bytes) && !bytes.SequenceEqual(media.ResourceData))
                    throw new InvalidDataException("不同的 UInk 资源必须使用不同的路径：" + media.Path);
                supplied[media.Path] = media.ResourceData;
            }
            using (var oldArchive = Open(oldPath))
            using (var source = string.Equals(sourcePath, oldPath, StringComparison.OrdinalIgnoreCase) ? null : Open(sourcePath))
            {
                var resources = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                var paths = new HashSet<string>(old, StringComparer.Ordinal);
                paths.UnionWith(needed);
                if (paths.Count > MaxEntries) throw new InvalidDataException("UInk 资源并集条目过多");
                long total = 0;
                foreach (string path in paths)
                {
                    var existing = oldArchive?.Read(path);
                    var replacement = needed.Contains(path) ? source?.Read(path) : null;
                    if (supplied.TryGetValue(path, out var data))
                    {
                        if (replacement != null && !replacement.SequenceEqual(data))
                            throw new InvalidDataException("不同的 UInk 资源必须使用不同的路径：" + path);
                        replacement = data;
                    }
                    if (old.Contains(path) && existing != null && replacement != null && !existing.SequenceEqual(replacement))
                        throw new InvalidDataException("不同的 UInk 资源必须使用不同的路径：" + path);
                    byte[] bytes = replacement ?? (old.Contains(path) || string.Equals(sourcePath, oldPath, StringComparison.OrdinalIgnoreCase) ? existing : null);
                    if (bytes == null)
                    {
                        // 缺失的原始资源仍保留引用，让读取器能显示占位。
                        if (needed.Contains(path)) warnings.Add("UInk 资源缺失，已保留引用：" + path);
                        continue;
                    }
                    total += bytes.Length;
                    if (bytes.Length > MaxEntryBytes || total > MaxTotalBytes) throw new InvalidDataException("UInk 资源并集超过大小限制");
                    resources.Add(path, bytes);
                }

                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
                    {
                        foreach (var resource in resources)
                        {
                            using (var entry = zip.CreateEntry(resource.Key, CompressionLevel.NoCompression).Open())
                                entry.Write(resource.Value, 0, resource.Value.Length);
                        }
                    }
                    stream.Flush(true);
                }

                using (var check = Open(temp))
                {
                    foreach (var resource in resources)
                        if (!(check.Read(resource.Key)?.SequenceEqual(resource.Value) ?? false))
                            throw new InvalidDataException("UInk 临时资源包校验失败：" + resource.Key);
                }
            }
        }
    }
}
