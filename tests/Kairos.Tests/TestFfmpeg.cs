using Kairos.Engine.Share;

namespace Kairos.Tests;

/// <summary>The FFmpeg 8 DLLs the tests run on: OBS's own, or the installed Kairos's copy of them.</summary>
static class TestFfmpeg
{
    /// <summary>The folder with the FFmpeg 8 DLLs (OBS's, else the installed Kairos's), or null.</summary>
    public static string? Folder => new[]
        {
            @"C:\Program Files\obs-studio\bin\64bit",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kairos", "current"),
        }
        .FirstOrDefault(d => File.Exists(Path.Combine(d, "avcodec-62.dll")));

    public static void Load()
    {
        string? dir = Folder;
        Assert.True(dir != null, "FFmpeg 8 DLLs from OBS not found");
        ClipTranscoder.Load(dir!);
    }

    /// <summary>
    /// FFmpeg's own reading of an expression with <c>t</c> at <paramref name="t"/> (its binding leaves
    /// <c>av_expr_parse_and_eval</c> out, so it is asked of the DLL itself).
    /// </summary>
    public static unsafe double Eval(string text, double t)
    {
        nint library = System.Runtime.InteropServices.NativeLibrary.Load(Path.Combine(Folder!, "avutil-60.dll"));
        var read = (delegate* unmanaged[Cdecl]<double*, byte*, byte**, double*, byte**, void*, byte**, void*, void*, int, void*, int>)
            System.Runtime.InteropServices.NativeLibrary.GetExport(library, "av_expr_parse_and_eval");
        double value;
        byte* name = stackalloc byte[] { (byte)'t', 0 };
        byte** names = stackalloc byte*[] { name, null };
        fixed (byte* s = System.Text.Encoding.UTF8.GetBytes(text + (char)0))
            Assert.True(read(&value, s, names, &t, null, null, null, null, null, 0, null) >= 0, $"FFmpeg reads '{text}'");
        return value;
    }
}
