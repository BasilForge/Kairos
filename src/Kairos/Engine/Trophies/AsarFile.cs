using System.Text.Json;

namespace Kairos.Engine.Trophies;

/// <summary>
/// One file read out of an Electron <c>app.asar</c> (a JSON header listing each file's offset and size, then the files'
/// bytes): how Kairos takes another trophy notifier's fonts and words from its own install. Nothing is unpacked to disk.
/// </summary>
public static class AsarFile
{
    /// <summary>The bytes of <paramref name="inner"/> ("fonts/x.ttf"); null when the archive or the file is not there.</summary>
    public static byte[]? Read(string asar, string inner)
    {
        try
        {
            using var file = File.OpenRead(asar);
            using var reader = new BinaryReader(file);
            reader.ReadUInt32(); // 4: the size of the next field
            uint headerSize = reader.ReadUInt32();
            reader.ReadUInt32();
            int jsonLength = reader.ReadInt32();
            if (jsonLength <= 0 || jsonLength > 64 << 20)
                return null;
            using var json = JsonDocument.Parse(reader.ReadBytes(jsonLength));
            var node = json.RootElement;
            foreach (string part in inner.Split('/'))
                if (!node.TryGetProperty("files", out var files) || !files.TryGetProperty(part, out node))
                    return null;
            if (node.TryGetProperty("unpacked", out var unpacked) && unpacked.ValueKind == JsonValueKind.True)
                return File.ReadAllBytes(Path.Combine(asar + ".unpacked", inner.Replace('/', Path.DirectorySeparatorChar)));
            long offset = node.GetProperty("offset") is { ValueKind: JsonValueKind.String } text ? long.Parse(text.GetString()!, System.Globalization.CultureInfo.InvariantCulture)
                : node.GetProperty("offset").GetInt64();
            int size = node.GetProperty("size").GetInt32();
            file.Position = 8 + headerSize + offset;
            byte[] bytes = reader.ReadBytes(size);
            return bytes.Length == size ? bytes : null;
        }
        // ArgumentException: no install found ("" for the archive), or a negative place or size in a damaged one
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or FormatException or KeyNotFoundException
                                   or InvalidOperationException or OverflowException or ArgumentException)
        {
            return null;
        }
    }
}
