using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Kairos.Engine.Captions;

/// <summary>
/// CrispASR 0.8.55 (downloaded on first use, its own build with Vulkan; built on whisper.cpp). Whisper runs through
/// whisper.cpp's own functions, as before; the Arabic model through a session. Only the settings Kairos changes are named;
/// the rest keep the library's defaults. Names, sizes and offsets are from that version's crispasr.h and
/// crispasr_session.h: they must be checked again if the library is ever updated (tools\get-captions-engine.ps1).
/// </summary>
internal static unsafe class CrispNative
{
    /// <summary>Set to 1, captions run on the processor and leave the graphics card alone (tests beside a running game).</summary>
    public const string ProcessorSwitch = "KAIROS_CAPTIONS_CPU";

    /// <summary>The graphics card is tried first, unless <see cref="ProcessorSwitch"/> says otherwise.</summary>
    public static bool WantsGpu(string? processorSwitch) => processorSwitch != "1";

    public static bool Gpu => WantsGpu(Environment.GetEnvironmentVariable(ProcessorSwitch));

    [StructLayout(LayoutKind.Explicit, Size = 48)]
    public struct ContextParams
    {
        [FieldOffset(0)] public byte UseGpu;
        [FieldOffset(4)] public int GpuDevice;
    }

    /// <summary>whisper_full_params: whisper.cpp 1.9.5's 304 bytes, then CrispASR's alt_n and grammar_strict.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 312)]
    public struct FullParams
    {
        [FieldOffset(4)] public int Threads;
        [FieldOffset(24)] public byte PrintSpecial;
        [FieldOffset(25)] public byte PrintProgress;
        [FieldOffset(26)] public byte PrintRealtime;
        [FieldOffset(27)] public byte PrintTimestamps;
        /// <summary>1 = a time for each word (lines then start and end with their words).</summary>
        [FieldOffset(28)] public byte TokenTimestamps;
        /// <summary>Longest line in characters (0 = no limit; needs <see cref="TokenTimestamps"/>).</summary>
        [FieldOffset(40)] public int MaxLength;
        /// <summary>1 = <see cref="MaxLength"/> breaks lines between words.</summary>
        [FieldOffset(44)] public byte SplitOnWord;
        /// <summary>"auto" = detect the language.</summary>
        [FieldOffset(104)] public byte* Language;
        /// <summary>1 = only detect the language and stop (kept 0).</summary>
        [FieldOffset(112)] public byte DetectLanguage;
        /// <summary>1 = leave out non-speech tokens ("[Music]" and the like).</summary>
        [FieldOffset(114)] public byte SuppressNonSpeech;
        [FieldOffset(176)] public delegate* unmanaged[Cdecl]<nint, nint, int, nint, void> Progress;
        [FieldOffset(184)] public nint ProgressData;
        [FieldOffset(208)] public delegate* unmanaged[Cdecl]<nint, byte> Abort;
        [FieldOffset(216)] public nint AbortData;
    }

    /// <summary>whisper_token_data: id, tid, p, plog, pt, ptsum (4 bytes each), t0, t1, t_dtw (8 each), vlen.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 56)]
    public struct TokenData
    {
        [FieldOffset(0)] public int Id;
        /// <summary>Hundredths of a second, from the start of the sound listened to.</summary>
        [FieldOffset(24)] public long T0;
        [FieldOffset(32)] public long T1;
    }

    /// <summary>crispasr_open_params_v1: twelve 4-byte fields.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct OpenParams
    {
        /// <summary><see cref="Abi"/>.</summary>
        public int AbiVersion;
        public int Threads;
        /// <summary>1 = the graphics card, 0 = the processor.</summary>
        public int UseGpu;
        /// <summary>0 = nothing written to the console.</summary>
        public int Verbosity;
        public int FlashAttention;
        /// <summary>-1 = the whole model on the graphics card.</summary>
        public int GpuLayers;
        fixed int _reserved[6];
    }

    /// <summary>The version of <see cref="OpenParams"/> 0.8.55 reads.</summary>
    public const int Abi = 2;

    static readonly Lock LoadLock = new();
    static nint _library;

    // Whisper, through whisper.cpp's functions.
    public static delegate* unmanaged[Cdecl]<ContextParams> ContextDefaultParams;
    public static delegate* unmanaged[Cdecl]<int, FullParams> FullDefaultParams;
    public static delegate* unmanaged[Cdecl]<byte*, ContextParams, nint> InitFromFile;
    public static delegate* unmanaged[Cdecl]<nint, FullParams, float*, int, int> Full;
    public static delegate* unmanaged[Cdecl]<nint, int> SegmentCount;
    public static delegate* unmanaged[Cdecl]<nint, int, long> SegmentT0;
    public static delegate* unmanaged[Cdecl]<nint, int, long> SegmentT1;
    public static delegate* unmanaged[Cdecl]<nint, int, byte*> SegmentText;
    public static delegate* unmanaged[Cdecl]<nint, void> Free;
    /// <summary>How sure Whisper is that a line's part held no speech, 0..1.</summary>
    public static delegate* unmanaged[Cdecl]<nint, int, float> NoSpeech;
    public static delegate* unmanaged[Cdecl]<nint, int, int> TokenCount;
    public static delegate* unmanaged[Cdecl]<nint, int, int, byte*> TokenText;
    public static delegate* unmanaged[Cdecl]<nint, int, int, TokenData> TokenDataOf;
    public static delegate* unmanaged[Cdecl]<nint, int> TokenEot;
    /// <summary>Context, samples, count, threads: 0 when the sound is ready for <see cref="LangAutoDetect"/>.</summary>
    public static delegate* unmanaged[Cdecl]<nint, float*, int, int, int> PcmToMel;
    /// <summary>Context, offset (ms), threads, a chance for every language id (<see cref="LangMaxId"/> + 1 of them): the
    /// likeliest id, or negative.</summary>
    public static delegate* unmanaged[Cdecl]<nint, int, int, float*, int> LangAutoDetect;
    public static delegate* unmanaged[Cdecl]<byte*, int> LangId;
    public static delegate* unmanaged[Cdecl]<int> LangMaxId;
    /// <summary>A language id's code ("ar").</summary>
    public static delegate* unmanaged[Cdecl]<int, byte*> LangStr;
    static delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<int, byte*, nint, void>, nint, void> LogSet;

    // Another model (the Arabic one), through a session.
    /// <summary>Model path, backend name ("cohere"), parameters: a session, or 0 when it could not open.</summary>
    public static delegate* unmanaged[Cdecl]<byte*, byte*, OpenParams*, nint> SessionOpen;
    public static delegate* unmanaged[Cdecl]<nint, void> SessionClose;
    /// <summary>At most this many tokens for each second of a piece, and never fewer than the minimum: a loop ends.</summary>
    public static delegate* unmanaged[Cdecl]<nint, float, int, int> SetMaxNewTokensPerSecond;
    /// <summary>16 kHz mono samples and a language code: a result to read and free, or 0.</summary>
    public static delegate* unmanaged[Cdecl]<nint, float*, int, byte*, nint> TranscribeLang;
    public static delegate* unmanaged[Cdecl]<nint, void> ResultFree;
    public static delegate* unmanaged[Cdecl]<nint, int> ResultSegments;
    public static delegate* unmanaged[Cdecl]<nint, int, byte*> ResultSegmentText;
    /// <summary>Hundredths of a second from the start of the piece (words too).</summary>
    public static delegate* unmanaged[Cdecl]<nint, int, long> ResultSegmentT0;
    public static delegate* unmanaged[Cdecl]<nint, int, long> ResultSegmentT1;
    public static delegate* unmanaged[Cdecl]<nint, int, int> ResultWords;
    public static delegate* unmanaged[Cdecl]<nint, int, int, byte*> ResultWordText;
    public static delegate* unmanaged[Cdecl]<nint, int, int, long> ResultWordT0;
    public static delegate* unmanaged[Cdecl]<nint, int, int, long> ResultWordT1;

    /// <summary>Loads crispasr.dll and its ggml libraries from <paramref name="folder"/> once per process (the captions
    /// process: it ends when the captions are done).</summary>
    public static void Load(string folder)
    {
        lock (LoadLock)
        {
            if (_library != 0)
                return;
            string path = Path.Combine(folder, "crispasr.dll");
            if (!File.Exists(path))
                throw new CaptionException("The captions runtime is missing from Kairos's folder.", CaptionException.Files);
            nint library;
            try
            {
                // A full path: Windows finds ggml*.dll beside it.
                library = NativeLibrary.Load(path);
            }
            catch (DllNotFoundException)
            {
                throw new CaptionException("The captions runtime could not start (it needs a graphics driver with Vulkan).", CaptionException.Driver);
            }
            nint Export(string name) => NativeLibrary.GetExport(library, name);
            ContextDefaultParams = (delegate* unmanaged[Cdecl]<ContextParams>)Export("whisper_context_default_params");
            FullDefaultParams = (delegate* unmanaged[Cdecl]<int, FullParams>)Export("whisper_full_default_params");
            InitFromFile = (delegate* unmanaged[Cdecl]<byte*, ContextParams, nint>)Export("whisper_init_from_file_with_params");
            Full = (delegate* unmanaged[Cdecl]<nint, FullParams, float*, int, int>)Export("whisper_full");
            SegmentCount = (delegate* unmanaged[Cdecl]<nint, int>)Export("whisper_full_n_segments");
            SegmentT0 = (delegate* unmanaged[Cdecl]<nint, int, long>)Export("whisper_full_get_segment_t0");
            SegmentT1 = (delegate* unmanaged[Cdecl]<nint, int, long>)Export("whisper_full_get_segment_t1");
            SegmentText = (delegate* unmanaged[Cdecl]<nint, int, byte*>)Export("whisper_full_get_segment_text");
            Free = (delegate* unmanaged[Cdecl]<nint, void>)Export("whisper_free");
            NoSpeech = (delegate* unmanaged[Cdecl]<nint, int, float>)Export("whisper_full_get_segment_no_speech_prob");
            TokenCount = (delegate* unmanaged[Cdecl]<nint, int, int>)Export("whisper_full_n_tokens");
            TokenText = (delegate* unmanaged[Cdecl]<nint, int, int, byte*>)Export("whisper_full_get_token_text");
            TokenDataOf = (delegate* unmanaged[Cdecl]<nint, int, int, TokenData>)Export("whisper_full_get_token_data");
            TokenEot = (delegate* unmanaged[Cdecl]<nint, int>)Export("whisper_token_eot");
            PcmToMel = (delegate* unmanaged[Cdecl]<nint, float*, int, int, int>)Export("whisper_pcm_to_mel");
            LangAutoDetect = (delegate* unmanaged[Cdecl]<nint, int, int, float*, int>)Export("whisper_lang_auto_detect");
            LangId = (delegate* unmanaged[Cdecl]<byte*, int>)Export("whisper_lang_id");
            LangMaxId = (delegate* unmanaged[Cdecl]<int>)Export("whisper_lang_max_id");
            LangStr = (delegate* unmanaged[Cdecl]<int, byte*>)Export("whisper_lang_str");
            LogSet = (delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<int, byte*, nint, void>, nint, void>)Export("whisper_log_set");
            SessionOpen = (delegate* unmanaged[Cdecl]<byte*, byte*, OpenParams*, nint>)Export("crispasr_session_open_with_params");
            SessionClose = (delegate* unmanaged[Cdecl]<nint, void>)Export("crispasr_session_close");
            SetMaxNewTokensPerSecond = (delegate* unmanaged[Cdecl]<nint, float, int, int>)Export("crispasr_session_set_max_new_tokens_per_second");
            TranscribeLang = (delegate* unmanaged[Cdecl]<nint, float*, int, byte*, nint>)Export("crispasr_session_transcribe_lang");
            ResultFree = (delegate* unmanaged[Cdecl]<nint, void>)Export("crispasr_session_result_free");
            ResultSegments = (delegate* unmanaged[Cdecl]<nint, int>)Export("crispasr_session_result_n_segments");
            ResultSegmentText = (delegate* unmanaged[Cdecl]<nint, int, byte*>)Export("crispasr_session_result_segment_text");
            ResultSegmentT0 = (delegate* unmanaged[Cdecl]<nint, int, long>)Export("crispasr_session_result_segment_t0");
            ResultSegmentT1 = (delegate* unmanaged[Cdecl]<nint, int, long>)Export("crispasr_session_result_segment_t1");
            ResultWords = (delegate* unmanaged[Cdecl]<nint, int, int>)Export("crispasr_session_result_n_words");
            ResultWordText = (delegate* unmanaged[Cdecl]<nint, int, int, byte*>)Export("crispasr_session_result_word_text");
            ResultWordT0 = (delegate* unmanaged[Cdecl]<nint, int, int, long>)Export("crispasr_session_result_word_t0");
            ResultWordT1 = (delegate* unmanaged[Cdecl]<nint, int, int, long>)Export("crispasr_session_result_word_t1");
            // The library writes its progress to the console, which is the helper's line to the editor: kept quiet.
            LogSet(&Quiet, 0);
            _library = library;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void Quiet(int level, byte* text, nint data)
    {
    }
}
