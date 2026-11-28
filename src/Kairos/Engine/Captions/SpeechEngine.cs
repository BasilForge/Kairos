using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Kairos.Engine.Captions;

/// <summary>Whisper (every language, and each piece's language), or the model that writes Arabic.</summary>
public enum SpeechModel { Whisper, Arabic }

/// <summary>What listens to pieces of speech (16 kHz mono). One model is loaded at a time.</summary>
public interface ISpeechEngine
{
    /// <summary>For each piece, how likely each language is (Whisper's codes; a piece it could not judge has none).</summary>
    IReadOnlyList<IReadOnlyDictionary<string, float>> Languages(IReadOnlyList<short[]> pieces, CancellationToken ct);

    /// <summary>What is said in each piece, told its language: lines in seconds from the piece's start, with their words' times.</summary>
    IReadOnlyList<IReadOnlyList<Caption>> Words(SpeechModel model, IReadOnlyList<(short[] Samples, string Language)> pieces,
        IProgress<double>? progress, CancellationToken ct);

    /// <summary>The model is on this PC (Whisper always is when a run starts).</summary>
    bool Has(SpeechModel model);
}

/// <summary>
/// The real one, on the graphics card (the processor when the card cannot take a model): Whisper through whisper.cpp's
/// functions with Kairos's settings, the Arabic model through a CrispASR session. Whisper stays loaded between the
/// language guess and its words, and is let go before the Arabic model loads.
/// </summary>
/// <param name="arabicModel">null: not on this PC.</param>
internal sealed unsafe class CrispEngine : ISpeechEngine, IDisposable
{
    readonly string _whisperModel;
    readonly string? _arabicModel;
    nint _whisper;
    string[]? _codes;

    public CrispEngine(string whisperModel, string? arabicModel, string runtimeFolder)
    {
        if (!File.Exists(whisperModel))
            throw new CaptionException("The captions model is not downloaded.", CaptionException.Files);
        CrispNative.Load(runtimeFolder);
        _whisperModel = whisperModel;
        _arabicModel = arabicModel;
    }

    static int Threads => Math.Clamp(Environment.ProcessorCount / 2, 1, 8);

    public bool Has(SpeechModel model) => model == SpeechModel.Whisper || _arabicModel != null;

    nint Whisper()
    {
        if (_whisper != 0)
            return _whisper;
        var context = CrispNative.ContextDefaultParams();
        fixed (byte* path = Encoding.UTF8.GetBytes(_whisperModel + "\0"))
        {
            context.UseGpu = CrispNative.Gpu ? (byte)1 : (byte)0;
            _whisper = CrispNative.InitFromFile(path, context);
            if (_whisper == 0 && context.UseGpu == 1)
            {
                ObsLog.Warn("captions: Whisper did not load on the graphics card; trying the processor");
                context.UseGpu = 0;
                _whisper = CrispNative.InitFromFile(path, context);
            }
        }
        return _whisper != 0 ? _whisper : throw new CaptionException("The captions model could not be loaded.", CaptionException.Files);
    }

    public void Dispose()
    {
        if (_whisper != 0)
            CrispNative.Free(_whisper);
        _whisper = 0;
    }

    /// <summary>A piece as the library takes it, with quiet added up to <paramref name="least"/> samples.</summary>
    static float[] Floats(short[] piece, int least = 0)
    {
        var samples = new float[Math.Max(piece.Length, least)];
        for (int i = 0; i < piece.Length; i++)
            samples[i] = piece[i] / (float)short.MaxValue;
        return samples;
    }

    public IReadOnlyList<IReadOnlyDictionary<string, float>> Languages(IReadOnlyList<short[]> pieces, CancellationToken ct)
    {
        nint whisper = Whisper();
        int count = CrispNative.LangMaxId() + 1;
        _codes ??= [.. Enumerable.Range(0, count).Select(id => Marshal.PtrToStringUTF8((nint)CrispNative.LangStr(id)) ?? "")];
        var chances = new float[count];
        var all = new List<IReadOnlyDictionary<string, float>>(pieces.Count);
        foreach (short[] piece in pieces)
        {
            ct.ThrowIfCancellationRequested();
            float[] samples = Floats(piece);
            int best;
            fixed (float* sound = samples)
            fixed (float* each = chances)
                best = CrispNative.PcmToMel(whisper, sound, samples.Length, Threads) == 0 ? CrispNative.LangAutoDetect(whisper, 0, Threads, each) : -1;
            var heard = new Dictionary<string, float>();
            for (int id = 0; best >= 0 && id < count; id++)
                heard[_codes[id]] = chances[id];
            all.Add(heard);
        }
        return all;
    }

    public IReadOnlyList<IReadOnlyList<Caption>> Words(SpeechModel model, IReadOnlyList<(short[] Samples, string Language)> pieces,
        IProgress<double>? progress, CancellationToken ct)
    {
        double total = Math.Max(1, pieces.Sum(p => (double)p.Samples.Length)), done = 0;
        var all = new List<IReadOnlyList<Caption>>(pieces.Count);
        if (model == SpeechModel.Whisper)
        {
            nint whisper = Whisper();
            var cancel = GCHandle.Alloc(new Cancel(ct));
            try
            {
                foreach (var (samples, language) in pieces)
                {
                    ct.ThrowIfCancellationRequested();
                    all.Add(WhisperLines(whisper, samples, language, GCHandle.ToIntPtr(cancel)));
                    ct.ThrowIfCancellationRequested();
                    progress?.Report((done += samples.Length) / total);
                }
            }
            finally
            {
                cancel.Free();
            }
            return all;
        }
        Dispose(); // Whisper leaves the graphics card before the Arabic model takes its place
        nint session = OpenArabic();
        try
        {
            CrispNative.SetMaxNewTokensPerSecond(session, CaptionGuard.TokensPerSecond, CaptionGuard.MinTokens);
            foreach (var (samples, language) in pieces)
            {
                ct.ThrowIfCancellationRequested();
                all.Add(SessionLines(session, samples, language));
                progress?.Report((done += samples.Length) / total);
            }
        }
        finally
        {
            CrispNative.SessionClose(session);
        }
        return all;
    }

    /// <summary>Whisper's shortest sound is a second: a shorter piece is given quiet after it.</summary>
    const int WhisperLeast = TrackAudio.Rate + TrackAudio.Rate / 10;

    /// <summary>
    /// One piece through Whisper. Beam search: five candidate lines weighed together, not the first that comes. A line made
    /// up in what Whisper itself hears as no speech (a laugh, the game's noise) is left out.
    /// </summary>
    static List<Caption> WhisperLines(nint whisper, short[] piece, string language, nint cancel)
    {
        var full = CrispNative.FullDefaultParams(1);
        full.Threads = Threads;
        full.PrintSpecial = full.PrintProgress = full.PrintRealtime = full.PrintTimestamps = 0;
        full.DetectLanguage = 0;
        full.SuppressNonSpeech = 1;
        full.TokenTimestamps = 1;
        full.MaxLength = Transcriber.LineBytes;
        full.SplitOnWord = 1;
        full.Abort = &OnAbort;
        full.AbortData = cancel;
        float[] samples = Floats(piece, WhisperLeast);
        int result;
        fixed (byte* code = Encoding.ASCII.GetBytes(language + "\0"))
        fixed (float* sound = samples)
        {
            full.Language = code;
            result = CrispNative.Full(whisper, full, sound, samples.Length);
        }
        if (((Cancel)GCHandle.FromIntPtr(cancel).Target!).Asked)
            return [];
        if (result != 0)
            throw new CaptionException($"Listening failed ({result}).");

        var lines = new List<Caption>();
        int eot = CrispNative.TokenEot(whisper);
        for (int i = 0, count = CrispNative.SegmentCount(whisper); i < count; i++)
        {
            if (!Transcriber.Keeps(CrispNative.NoSpeech(whisper, i)))
                continue;
            string text = Marshal.PtrToStringUTF8((nint)CrispNative.SegmentText(whisper, i)) ?? "";
            // Times are in hundredths of a second from the start of the piece.
            double start = CrispNative.SegmentT0(whisper, i) / 100.0, end = Math.Max(start, CrispNative.SegmentT1(whisper, i) / 100.0);
            var tokens = new List<(byte[] Bytes, long T0, long T1)>();
            for (int k = 0, n = CrispNative.TokenCount(whisper, i); k < n; k++)
            {
                var data = CrispNative.TokenDataOf(whisper, i, k);
                if (data.Id >= eot)
                    continue; // timestamps and other special tokens
                tokens.Add((Bytes(CrispNative.TokenText(whisper, i, k)), data.T0, data.T1));
            }
            var words = Transcriber.JoinWords(tokens).Select(w => new CaptionWord(w.T0 / 100.0, w.T1 / 100.0, w.Text)).ToList();
            lines.Add(new Caption(start, end, text.Trim()) { Words = words.Count > 0 ? words : null });
        }
        return lines;
    }

    nint OpenArabic()
    {
        if (_arabicModel == null)
            throw new CaptionException("The Arabic captions model is not downloaded.", CaptionException.Files);
        fixed (byte* path = Encoding.UTF8.GetBytes(_arabicModel + "\0"))
        fixed (byte* backend = "cohere\0"u8)
        {
            nint session = Open(path, backend, CrispNative.Gpu);
            if (session == 0 && CrispNative.Gpu)
            {
                ObsLog.Warn("captions: the Arabic model did not load on the graphics card; trying the processor");
                session = Open(path, backend, gpu: false);
            }
            return session != 0 ? session : throw new CaptionException("The Arabic captions model could not be loaded.", CaptionException.Files);
        }
    }

    static nint Open(byte* path, byte* backend, bool gpu)
    {
        var open = new CrispNative.OpenParams
        {
            AbiVersion = CrispNative.Abi, Threads = Threads, UseGpu = gpu ? 1 : 0, FlashAttention = gpu ? 1 : 0, GpuLayers = gpu ? -1 : 0,
        };
        return CrispNative.SessionOpen(path, backend, &open);
    }

    /// <summary>One piece through a session: its lines and their words, in hundredths of a second from the piece's start.</summary>
    static List<Caption> SessionLines(nint session, short[] piece, string language)
    {
        float[] samples = Floats(piece);
        nint result;
        fixed (byte* code = Encoding.ASCII.GetBytes(language + "\0"))
        fixed (float* sound = samples)
            result = CrispNative.TranscribeLang(session, sound, samples.Length, code);
        var lines = new List<Caption>();
        if (result == 0)
            return lines; // nothing it could write
        try
        {
            for (int i = 0, count = CrispNative.ResultSegments(result); i < count; i++)
            {
                string text = Marshal.PtrToStringUTF8((nint)CrispNative.ResultSegmentText(result, i)) ?? "";
                double start = CrispNative.ResultSegmentT0(result, i) / 100.0, end = Math.Max(start, CrispNative.ResultSegmentT1(result, i) / 100.0);
                var words = new List<CaptionWord>();
                for (int w = 0, n = CrispNative.ResultWords(result, i); w < n; w++)
                {
                    string word = (Marshal.PtrToStringUTF8((nint)CrispNative.ResultWordText(result, i, w)) ?? "").Trim();
                    double from = CrispNative.ResultWordT0(result, i, w) / 100.0;
                    if (word.Length > 0)
                        words.Add(new CaptionWord(from, Math.Max(from, CrispNative.ResultWordT1(result, i, w) / 100.0), word));
                }
                lines.Add(new Caption(start, end, text.Trim()) { Words = words.Count > 0 ? words : null });
            }
        }
        finally
        {
            CrispNative.ResultFree(result);
        }
        return lines;
    }

    static byte[] Bytes(byte* text)
    {
        if (text == null)
            return [];
        int length = 0;
        while (text[length] != 0)
            length++;
        return new ReadOnlySpan<byte>(text, length).ToArray();
    }

    sealed class Cancel(CancellationToken ct)
    {
        public bool Asked => ct.IsCancellationRequested;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static byte OnAbort(nint data) => ((Cancel)GCHandle.FromIntPtr(data).Target!).Asked ? (byte)1 : (byte)0;
}
