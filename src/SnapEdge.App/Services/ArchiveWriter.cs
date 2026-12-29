using SnapEdge.Core;

namespace SnapEdge.App.Services;

internal static class ArchiveWriter
{
    // Publish only after encoding and flushing. Two writers can race for the same filename
    // without exposing an incomplete PNG or ever deleting a file created by the other.
    public static string Write(ArchivePlan plan, DateTimeOffset time, Action<Stream> encode,
        CancellationToken cancellationToken = default)
    {
        var path = plan.Preview(time);
        var directory = Path.GetDirectoryName(path)!;
        var stem = Path.GetFileNameWithoutExtension(path);
        cancellationToken.ThrowIfCancellationRequested();
        CreateDirectory(plan.Root, directory);
        var temporary = Path.Combine(directory, $".SnapEdge-{Guid.NewGuid():N}.tmp");
        var owned = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 64 * 1024, FileOptions.SequentialScan))
            {
                owned = true;
                encode(stream);
                cancellationToken.ThrowIfCancellationRequested();
                stream.Flush(flushToDisk: true);
            }
            for (var suffix = 0; suffix < 10_000; suffix++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var candidate = suffix == 0 ? path : Path.Combine(directory, $"{stem}_{suffix}.png");
                try
                {
                    File.Move(temporary, candidate, overwrite: false);
                    owned = false;
                    return candidate;
                }
                catch (IOException ex) when ((ex.HResult & 0xFFFF) is 80 or 183)
                {
                    // ERROR_FILE_EXISTS or ERROR_ALREADY_EXISTS
                }
            }
            throw new IOException("同名文件太多，请调整文件名模板。");
        }
        finally
        {
            if (owned)
            {
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static void CreateDirectory(string root, string directory)
    {
        root = Path.GetFullPath(root);
        Directory.CreateDirectory(root);
        var relative = Path.GetRelativePath(root, directory);
        if (relative == ".")
            return;
        foreach (var part in relative.Split(Path.DirectorySeparatorChar))
        {
            root = Path.Combine(root, part);
            var info = Directory.CreateDirectory(root);
            if (info.LinkTarget != null)
                throw new IOException("归档子目录是链接，请选择普通文件夹。");
        }
    }
}
