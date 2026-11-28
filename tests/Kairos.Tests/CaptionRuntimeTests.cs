using Kairos.Engine.Captions;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>
/// Auto captions' engine (CrispASR, 21 MB) downloads on first use with the model, under one consent, into Kairos's local
/// folder; a damaged or cut download leaves nothing behind.
/// </summary>
public static class CaptionRuntimeTests
{
    /// <summary>The runtime zip the release script keeps in the repository's releases folder (git-ignored).</summary>
    static readonly string Zip = FindZip();

    static string FindZip()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "releases", "captions-runtime", CaptionRuntime.AssetName);
            if (File.Exists(candidate))
                return candidate;
        }
        throw new FileNotFoundException("releases\\captions-runtime\\" + CaptionRuntime.AssetName + " not found (tools\\release.ps1 makes it from third_party\\crispasr\\bin)");
    }

    static string Temp(string name) => Path.Combine(Path.GetTempPath(), "kairos-tests", name + "-" + Guid.NewGuid().ToString("N"));

    static CaptionRuntime Runtime(string folder, string source) => new(folder, source);

    [Test]
    public static void The_runtime_downloads_checks_and_unpacks()
    {
        string root = Temp("runtime");
        try
        {
            var runtime = Runtime(Path.Combine(root, "runtime"), Path.GetFullPath(Zip));
            Assert.True(!runtime.IsPresent, "not yet");
            double last = 0;
            runtime.Download(consent: true, new InlineProgress(v => last = v), CancellationToken.None).GetAwaiter().GetResult();
            Assert.True(runtime.IsPresent, "unpacked");
            foreach (string dll in CaptionRuntime.Files)
                Assert.True(File.Exists(Path.Combine(root, "runtime", dll)), dll);
            Assert.True(last >= 0.99, $"progress to the end ({last})");
            Assert.True(Directory.GetFiles(root, "*.part").Length == 0, "no part file left");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>The engine's own folder in the repository (git-ignored; null where it was never fetched).</summary>
    internal static string? EngineFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "third_party", "crispasr", "bin");
            if (File.Exists(Path.Combine(candidate, "crispasr.dll")))
                return candidate;
        }
        return null;
    }

    /// <summary>A file's first sound track through the real engine and the Whisper model on this PC (the callers skip without them).</summary>
    internal static IReadOnlyList<Caption> Listen(string clip, IProgress<double>? progress = null)
    {
        using var engine = new CrispEngine(CaptionModel.Default.Path, null, EngineFolder() ?? CaptionRuntime.Default.Folder);
        return Transcriber.Run(clip, [new CaptionSource(0, Kairos.Engine.Audio.TrackRole.Mix, "Mix", true)], CaptionLanguage.Auto, "en", progress,
            CancellationToken.None, engine);
    }

    /// <summary>The engine has every function Kairos calls by name: a missing one stops here, not in a user's captions.</summary>
    [Test]
    public static void The_engine_has_every_function_Kairos_calls()
    {
        Assert.Equal(48, System.Runtime.InteropServices.Marshal.SizeOf<CrispNative.OpenParams>(), "crispasr_open_params_v1: twelve ints");
        if (EngineFolder() is not { } folder)
        {
            throw new SkipException("the captions engine is not on this PC");
        }
        CrispNative.Load(folder);
        unsafe
        {
            Assert.True(CrispNative.LangMaxId() >= 98, "Whisper's languages are there");
        }
    }

    /// <summary>Captions take the graphics card unless told to stay on the processor (tests beside a running game).</summary>
    [Test]
    public static void The_processor_can_be_asked_for()
    {
        Assert.True(CrispNative.WantsGpu(null), "nothing said: the graphics card");
        Assert.True(!CrispNative.WantsGpu("1"), CrispNative.ProcessorSwitch + "=1: the processor");
        Assert.Equal(312, System.Runtime.InteropServices.Marshal.SizeOf<CrispNative.FullParams>(), "crispasr.h 0.8.55's whisper_full_params");
    }

    /// <summary>The engine before this one (whisper.cpp) on disk: it does not count, and the new one takes its place whole.</summary>
    [Test]
    public static void An_older_engine_is_replaced()
    {
        string root = Temp("runtime-old");
        string folder = Path.Combine(root, "runtime");
        Directory.CreateDirectory(folder);
        try
        {
            foreach (string old in new[] { "whisper.dll", "ggml.dll", "ggml-base.dll", "ggml-cpu.dll", "ggml-vulkan.dll" })
                File.WriteAllText(Path.Combine(folder, old), "old");
            var runtime = Runtime(folder, Path.GetFullPath(Zip));
            Assert.True(!runtime.IsPresent, "the old engine is not this one: captions ask for the new one");
            runtime.Download(consent: true, null, CancellationToken.None).GetAwaiter().GetResult();
            Assert.True(runtime.IsPresent, "the new engine");
            string[] expected = [.. CaptionRuntime.Files, "LICENSE", "THIRD_PARTY_NOTICES.txt"];
            Assert.Equal(string.Join(",", expected.Order()), string.Join(",", Directory.GetFiles(folder).Select(Path.GetFileName).Order()),
                "the engine and its notices, nothing of the old one");
            Assert.True(new FileInfo(Path.Combine(folder, "ggml.dll")).Length > 3, "the old ggml files are replaced too");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>A damaged or cut download keeps nothing (no half folder, no part file) and can be tried again.</summary>
    [Test]
    public static void A_wrong_or_cut_download_leaves_nothing()
    {
        string root = Temp("runtime-bad");
        Directory.CreateDirectory(root);
        try
        {
            byte[] bytes = File.ReadAllBytes(Zip);
            bytes[bytes.Length / 2] ^= 0xFF;
            string damaged = Path.Combine(root, "damaged.zip");
            File.WriteAllBytes(damaged, bytes);
            string cut = Path.Combine(root, "cut.zip");
            File.WriteAllBytes(cut, bytes[..(bytes.Length / 3)]);
            string folder = Path.Combine(root, "runtime");
            foreach (string source in new[] { damaged, cut })
            {
                bool failed = false;
                try
                {
                    Runtime(folder, source).Download(consent: true, null, CancellationToken.None).GetAwaiter().GetResult();
                }
                catch (IOException)
                {
                    failed = true;
                }
                Assert.True(failed, $"{Path.GetFileName(source)}: refused");
                Assert.True(!Directory.Exists(folder) && Directory.GetFiles(root, "*.part").Length == 0 && Directory.GetDirectories(root).Length == 0,
                    $"{Path.GetFileName(source)}: nothing kept");
            }
            var good = Runtime(folder, Path.GetFullPath(Zip));
            good.Download(consent: true, null, CancellationToken.None).GetAwaiter().GetResult();
            Assert.True(good.IsPresent, "the real one works after");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public static void It_downloads_only_after_consent()
    {
        string root = Temp("runtime-ask");
        bool refused = false;
        try
        {
            Runtime(Path.Combine(root, "runtime"), Path.GetFullPath(Zip)).Download(consent: false, null, CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (InvalidOperationException)
        {
            refused = true;
        }
        Assert.True(refused && !Directory.Exists(root), "nothing fetched without a yes");
    }

    /// <summary>
    /// The consent sheet names the size of what is missing: the engine, Whisper, and the Arabic model only when Arabic may
    /// be spoken (it is chosen, or "detected" in an Arabic Kairos).
    /// </summary>
    [Test]
    public static void The_download_names_only_what_is_missing()
    {
        string root = Temp("captions");
        try
        {
            // Small stand-ins: a model counts as here when its file has its size.
            var whisper = new CaptionModel(Path.Combine(root, "model"), CaptionModelFile.Whisper with { Bytes = 5 });
            var arabic = new CaptionModel(Path.Combine(root, "model"), CaptionModelFile.Arabic with { Bytes = 7 });
            var runtime = Runtime(Path.Combine(root, "runtime"), Path.GetFullPath(Zip));
            string ui = "en";
            var maker = new CaptionMaker(whisper, arabic, runtime, "Kairos.exe", () => ui);
            Assert.True(!maker.Ready("en") && !maker.Ready("ar"), "nothing yet");
            Assert.Equal(CaptionRuntime.Bytes + 5 + 7, maker.DownloadBytes("ar"), "Arabic: the engine and both models");
            Assert.Equal(CaptionRuntime.Bytes + 5, maker.DownloadBytes("en"), "English: no Arabic model");
            runtime.Download(consent: true, null, CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal(5L, maker.DownloadBytes("en"), "Whisper only");
            Directory.CreateDirectory(whisper.Folder);
            File.WriteAllText(whisper.Path, "12345");
            Assert.True(maker.Ready("en"), "English is ready");
            Assert.True(maker.Ready("auto"), "detected, in an English Kairos: ready too");
            Assert.True(!maker.Ready("ar"), "Arabic still wants its model");
            Assert.Equal(7L, maker.DownloadBytes("ar"), "the Arabic model alone");
            ui = "ar";
            Assert.True(!maker.Ready("auto"), "detected, in an Arabic Kairos: Arabic may be spoken");
            Assert.Equal(7L, maker.DownloadBytes("auto"), "so it is asked for");
            Assert.True(maker.Ready("en"), "English chosen: not needed");
            File.WriteAllText(arabic.Path, "1234567");
            Assert.True(maker.Ready("ar") && maker.Ready("auto"), "all here");
            Assert.Equal(0L, maker.DownloadBytes("ar"), "nothing to fetch");
            whisper.Remove();
            Assert.True(File.Exists(arabic.Path), "removing one model leaves the other");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>The Arabic model comes from one fixed revision of its repository, as the Whisper model does.</summary>
    [Test]
    public static void The_arabic_model_comes_from_one_fixed_revision()
    {
        string url = CaptionModelFile.Arabic.Source.ToString();
        Assert.True(System.Text.RegularExpressions.Regex.IsMatch(url, "/resolve/[0-9a-f]{40}/") && !url.Contains("/resolve/main/"), url);
        Assert.True(url.EndsWith("/" + CaptionModelFile.Arabic.FileName, StringComparison.Ordinal), "the model's file");
        Assert.Equal(2_423_806_208, CaptionModelFile.Arabic.Bytes, "its pinned size");
        Assert.Equal(CaptionModel.Bytes, CaptionModelFile.Whisper.Bytes, "Whisper's file is the one it was");
        Assert.True(CaptionModel.DefaultArabic.Folder == CaptionModel.Default.Folder && CaptionModel.DefaultArabic.Path != CaptionModel.Default.Path,
            "both models in one folder, each its own file");
    }

    /// <summary>A model already downloaded (in the old roaming folder) moves to Kairos's local folder instead of downloading again.</summary>
    [Test]
    public static void The_old_model_moves_instead_of_downloading()
    {
        string root = Temp("model-move");
        string old = Path.Combine(root, "old");
        Directory.CreateDirectory(old);
        File.WriteAllText(Path.Combine(old, CaptionModel.FileName), "model");
        try
        {
            var model = new CaptionModel(Path.Combine(root, "new"));
            Assert.True(model.MoveFrom(old), "moved");
            Assert.True(File.Exists(model.Path) && !File.Exists(Path.Combine(old, CaptionModel.FileName)), "now in the new folder only");
            File.WriteAllText(Path.Combine(old, CaptionModel.FileName), "another");
            Assert.True(!model.MoveFrom(old), "the new one is kept");
            Assert.True(File.ReadAllText(model.Path) == "model", "untouched");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
