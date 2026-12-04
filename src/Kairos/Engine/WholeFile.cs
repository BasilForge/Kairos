using System.IO;
using System.Text;

namespace Kairos.Engine;

/// <summary>
/// A file put in place whole: written to a file of its own, on the disk itself before it takes the name, so a power cut
/// leaves the old file or the new one (never a file of zeros, which NTFS may keep when the rename reached the disk first).
/// </summary>
static class WholeFile
{
    static readonly Encoding Utf8 = new UTF8Encoding(false);

    public static void Write(string path, string text)
    {
        string temp = $"{path}.{Environment.ProcessId}.tmp"; // the engine and the window both write some: a name of each
        try
        {
            using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            using (var writer = new StreamWriter(file, Utf8))
                writer.Write(text);
            HeldFile.Retry(() => File.Move(temp, path, overwrite: true)); // a reader (an antivirus) may hold the old one
        }
        finally
        {
            if (File.Exists(temp))
                try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    public static void WriteLines(string path, IEnumerable<string> lines) =>
        Write(path, string.Concat(lines.Select(l => l + Environment.NewLine)));

    /// <summary>Puts what Windows still holds of <paramref name="path"/> (a file another program just wrote) on the disk.</summary>
    public static void Flush(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        file.Flush(flushToDisk: true);
    }
}
