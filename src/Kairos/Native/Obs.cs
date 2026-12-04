using System.Runtime.InteropServices;

namespace Kairos.Native;

// Layouts and signatures follow libobs 32.2.2 (libobs/obs.h, media-io/*.h, callback/*.h).

[StructLayout(LayoutKind.Sequential)]
public struct ObsVideoInfo
{
    public IntPtr GraphicsModule;
    public uint FpsNum;
    public uint FpsDen;
    public uint BaseWidth;
    public uint BaseHeight;
    public uint OutputWidth;
    public uint OutputHeight;
    public int OutputFormat;
    public uint Adapter;
    public byte GpuConversion;
    public int Colorspace;
    public int Range;
    public int ScaleType;
}

[StructLayout(LayoutKind.Sequential)]
public struct ObsAudioInfo
{
    public uint SamplesPerSec;
    public int Speakers;
}

/// <summary>The first members of struct obs_source_info (libobs 32.2.2, obs-source.h): Kairos's own source types; the rest stay zero.</summary>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct ObsSourceInfo
{
    public IntPtr Id;
    public int Type;
    public uint OutputFlags;
    public delegate* unmanaged[Cdecl]<IntPtr, IntPtr> GetName;
    public delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr> Create;
    public delegate* unmanaged[Cdecl]<IntPtr, void> Destroy;
    public IntPtr GetWidth, GetHeight, GetDefaults, GetProperties;
    public delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void> Update;
}

/// <summary>struct obs_source_frame2 (libobs 32.2.2, obs.h): one picture handed to an async video source.</summary>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct ObsSourceFrame
{
    public IntPtr Data0, Data1, Data2, Data3, Data4, Data5, Data6, Data7;
    public fixed uint Linesize[8];
    public uint Width, Height;
    public ulong Timestamp;
    public int Format, Range;
    public fixed float ColorMatrix[16];
    public fixed float ColorRangeMin[3];
    public fixed float ColorRangeMax[3];
    public byte Flip, Flags, Trc;
}

[StructLayout(LayoutKind.Sequential)]
public struct Vec2(float x, float y)
{
    public float X = x;
    public float Y = y;
}

[StructLayout(LayoutKind.Sequential)]
public struct CallData
{
    public IntPtr Stack;
    public UIntPtr Size;
    public UIntPtr Capacity;
    public byte Fixed;
}

public static class ObsConst
{
    /// <summary>win-dshow's "res_type": the camera's own default size, or the "resolution" given.</summary>
    public const long DshowResTypePreferred = 0, DshowResTypeCustom = 1;
    /// <summary>win-dshow's "video_format" (libdshowcapture's VideoFormat): any the camera gives, or MJPEG.</summary>
    public const long DshowFormatAny = 0, DshowFormatMjpeg = 400;
    public const int VideoFormatNv12 = 2;
    public const int VideoCs709 = 2;
    /// <summary>libobs's enum video_format P010 and enum video_colorspace Rec. 2100 PQ: an HDR canvas.</summary>
    public const int VideoFormatP010 = 18, VideoCs2100Pq = 4;
    public const int VideoRangePartial = 1, VideoRangeFull = 2;
    /// <summary>enum video_format BGRA: 8-bit blue, green, red and (straight) alpha.</summary>
    public const int VideoFormatBgra = 7;
    /// <summary>enum obs_order_movement: to the top of its scene.</summary>
    public const int OrderMoveTop = 2;
    /// <summary>obs_source_info output flags: a source that draws, its pictures handed to it (obs_source_output_video).</summary>
    public const uint SourceAsyncVideo = 1u | 1u << 2;
    /// <summary>obs_scale_type for a scene item: none (drawn bilinear, no pass of its own) or Bicubic.</summary>
    public const int ScaleDisable = 0;
    public const int ScaleBicubic = 2;
    public const int ScaleArea = 5;
    public const int SpeakersStereo = 2;
    public const int VideoSuccess = 0;
    public const int ModuleSuccess = 0;
    public const int BoundsStretch = 1;
    public const int BoundsScaleInner = 2;
    /// <summary>Covers the bounds (with <see cref="Obs.obs_sceneitem_set_bounds_crop"/>: cut to them).</summary>
    public const int BoundsScaleOuter = 3;
    public const uint AlignCenter = 0;
    public const int LogError = 100, LogWarning = 200, LogInfo = 300, LogDebug = 400;
    // graphics/graphics.h: enum gs_color_space.
    public const int ColorSpaceSrgb = 0, ColorSpaceSrgb16F = 1, ColorSpace709Scrgb = 3;

    // graphics/graphics.h: enum gs_color_format, gs_zstencil_format, gs_blend_type and the clear flags.
    public const int GsBgra = 5, GsZsNone = 0, GsBlendZero = 0, GsBlendOne = 1;
    /// <summary>gs_texture_create's flag: shared with other processes through a keyed mutex (libobs graphics.h GS_SHARED_KM_TEX).</summary>
    public const uint GsSharedKmTex = 1 << 6;
    public const uint GsClearColor = 1;
}

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
public delegate void ObsLogHandler(int level, IntPtr message, IntPtr args, IntPtr param);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
public delegate void ObsSignalCallback(IntPtr data, IntPtr calldata);

/// <summary>obs_task_handler_t: <paramref name="task"/> is an obs_task_t (void (*)(void *param)).</summary>
[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
public delegate void ObsTaskHandler(IntPtr task, IntPtr param, [MarshalAs(UnmanagedType.U1)] bool wait);

/// <summary>obs_volmeter_updated_t: the three arrays are float[MAX_AUDIO_CHANNELS] in dBFS.</summary>
[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
public delegate void ObsVolmeterCallback(IntPtr param, IntPtr magnitude, IntPtr peak, IntPtr inputPeak);

/// <summary>obs_source_audio_capture_t: audio after the source's resampler, planar float at the output rate.</summary>
[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
public delegate void ObsAudioCaptureCallback(IntPtr param, IntPtr source, IntPtr audioData, [MarshalAs(UnmanagedType.U1)] bool muted);

/// <summary>audio_output_callback_t (media-io/audio-io.h): one libobs mix's audio, planar float, before encoding.</summary>
[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
public delegate void AudioOutputCallback(IntPtr param, nuint mixIndex, IntPtr audioData);

/// <summary>obs_add_tick_callback's tick: called on libobs's graphics thread once per frame.</summary>
[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
public delegate void ObsTickCallback(IntPtr param, float seconds);

/// <summary>struct vec4 (graphics/vec4.h) as gs_clear reads it.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct Vec4
{
    public float X, Y, Z, W;
}

/// <summary>struct audio_data (media-io/audio-io.h).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct ObsAudioData
{
    public IntPtr Data0, Data1, Data2, Data3, Data4, Data5, Data6, Data7;
    public uint Frames;
    public ulong Timestamp;
}

public static class Obs
{
    const string Lib = "obs";
    const CallingConvention Cc = CallingConvention.Cdecl;
    const UnmanagedType U8 = UnmanagedType.LPUTF8Str;

    // Core
    [DllImport(Lib, CallingConvention = Cc)] [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool obs_startup([MarshalAs(U8)] string locale, [MarshalAs(U8)] string moduleConfigPath, IntPtr store);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_shutdown();
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_set_ui_task_handler(ObsTaskHandler handler);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.U1)]
    public delegate bool ObsEnumProc(IntPtr param, IntPtr source);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_enum_sources(ObsEnumProc proc, IntPtr param);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_enum_scenes(ObsEnumProc proc, IntPtr param);
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr obs_source_get_name(IntPtr source);
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr obs_source_get_id(IntPtr source);
    [DllImport(Lib, CallingConvention = Cc)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool obs_wait_for_destroy_queue();
    [DllImport(Lib, CallingConvention = Cc)] public static extern int obs_reset_video(ref ObsVideoInfo ovi);
    [DllImport(Lib, CallingConvention = Cc)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool obs_reset_audio(ref ObsAudioInfo oai);
    [DllImport(Lib, CallingConvention = Cc)]
    public static extern int obs_open_module(out IntPtr module, [MarshalAs(U8)] string path, [MarshalAs(U8)] string dataPath);
    [DllImport(Lib, CallingConvention = Cc)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool obs_init_module(IntPtr module);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_post_load_modules();
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_log_loaded_modules();
    [DllImport(Lib, CallingConvention = Cc)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool obs_enum_encoder_types(UIntPtr idx, out IntPtr id);
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr obs_get_video();
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr obs_get_audio();
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_set_output_source(uint channel, IntPtr source);
    [DllImport(Lib, CallingConvention = Cc)] public static extern double obs_get_active_fps();
    [DllImport(Lib, CallingConvention = Cc)] public static extern uint obs_get_lagged_frames();
    [DllImport(Lib, CallingConvention = Cc)] public static extern uint obs_get_total_frames();
    /// <summary>The graphics thread's average time a frame (render and output), in ns: for the self-test's measurement.</summary>
    [DllImport(Lib, CallingConvention = Cc)] public static extern ulong obs_get_average_frame_time_ns();
    [DllImport(Lib, CallingConvention = Cc)] public static extern uint video_output_get_skipped_frames(IntPtr video);
    [DllImport(Lib, CallingConvention = Cc)] public static extern uint video_output_get_total_frames(IntPtr video);
    /// <summary>The picture format of a video output (enum video_format), and the video an encoder takes its pictures from.</summary>
    [DllImport(Lib, CallingConvention = Cc)] public static extern int video_output_get_format(IntPtr video);
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr obs_encoder_video(IntPtr encoder);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void base_set_log_handler(ObsLogHandler handler, IntPtr param);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void bfree(IntPtr ptr);

    // Data
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr obs_data_create();
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_data_release(IntPtr data);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_data_set_string(IntPtr data, [MarshalAs(U8)] string name, [MarshalAs(U8)] string val);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_data_set_int(IntPtr data, [MarshalAs(U8)] string name, long val);
    [DllImport(Lib, CallingConvention = Cc)] public static extern long obs_data_get_int(IntPtr data, [MarshalAs(U8)] string name);
    [DllImport(Lib, CallingConvention = Cc)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool obs_data_get_bool(IntPtr data, [MarshalAs(U8)] string name);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_register_source_s(IntPtr info, nuint size);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_source_output_audio(IntPtr source, IntPtr audio);
    /// <summary>A picture (struct obs_source_frame2) for an async source, copied by libobs.</summary>
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_source_output_video2(IntPtr source, IntPtr frame);
    /// <summary>Null: the source draws nothing until its next picture.</summary>
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_source_output_video(IntPtr source, IntPtr frame);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_source_set_async_unbuffered(IntPtr source, [MarshalAs(UnmanagedType.U1)] bool unbuffered);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_sceneitem_set_order(IntPtr item, int movement);
    [DllImport(Lib, CallingConvention = Cc)] public static extern ulong os_gettime_ns();
    [DllImport(Lib, CallingConvention = Cc)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool audio_output_connect(IntPtr audio, nuint mixIndex, IntPtr conversion, AudioOutputCallback callback, IntPtr param);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void audio_output_disconnect(IntPtr audio, nuint mixIndex, AudioOutputCallback callback, IntPtr param);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_data_set_double(IntPtr data, [MarshalAs(U8)] string name, double val);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_data_set_bool(IntPtr data, [MarshalAs(U8)] string name, [MarshalAs(UnmanagedType.U1)] bool val);

    // Properties
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr obs_get_source_properties([MarshalAs(U8)] string id);
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr obs_properties_get(IntPtr props, [MarshalAs(U8)] string name);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_properties_destroy(IntPtr props);
    /// <summary>Runs the properties' change callbacks on <paramref name="settings"/> (lists that depend on a choice fill in).</summary>
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_properties_apply_settings(IntPtr props, IntPtr settings);
    [DllImport(Lib, CallingConvention = Cc)] public static extern UIntPtr obs_property_list_item_count(IntPtr p);
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr obs_property_list_item_name(IntPtr p, UIntPtr idx);
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr obs_property_list_item_string(IntPtr p, UIntPtr idx);
    [DllImport(Lib, CallingConvention = Cc)] public static extern long obs_property_list_item_int(IntPtr p, UIntPtr idx);
    [DllImport(Lib, CallingConvention = Cc)] [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool obs_property_list_item_disabled(IntPtr p, UIntPtr idx);

    // Sources and scenes
    [DllImport(Lib, CallingConvention = Cc)]
    public static extern IntPtr obs_source_create([MarshalAs(U8)] string id, [MarshalAs(U8)] string name, IntPtr settings, IntPtr hotkeyData);
    [DllImport(Lib, CallingConvention = Cc)]
    public static extern IntPtr obs_source_create_private([MarshalAs(U8)] string id, [MarshalAs(U8)] string name, IntPtr settings);
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr obs_scene_create_private([MarshalAs(U8)] string name);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_source_release(IntPtr source);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_source_remove(IntPtr source);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_source_set_audio_mixers(IntPtr source, uint mixers);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_source_set_volume(IntPtr source, float volume);
    [DllImport(Lib, CallingConvention = Cc)] public static extern float obs_source_get_volume(IntPtr source);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_source_update(IntPtr source, IntPtr settings);
    [DllImport(Lib, CallingConvention = Cc)] public static extern uint obs_source_get_width(IntPtr source);
    /// <summary>The source's colour space among those asked for (enum gs_color_space); inside obs_enter_graphics.</summary>
    [DllImport(Lib, CallingConvention = Cc)] public static extern int obs_source_get_color_space(IntPtr source, nuint count, int[] preferred);
    /// <summary>Whether the screen (an HMONITOR) is in Windows HDR now; inside obs_enter_graphics.</summary>
    [DllImport(Lib, CallingConvention = Cc)] [return: MarshalAs(UnmanagedType.I1)] public static extern bool gs_is_monitor_hdr(IntPtr monitor);
    /// <summary>The white level of SDR on an HDR canvas, and HDR's nominal peak, in nits; needs the graphics to exist.</summary>
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_set_video_levels(float sdrWhite, float hdrNominalPeak);
    [DllImport(Lib, CallingConvention = Cc)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool obs_source_showing(IntPtr source);
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr obs_source_get_signal_handler(IntPtr source);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_source_set_muted(IntPtr source, [MarshalAs(UnmanagedType.U1)] bool muted);
    [DllImport(Lib, CallingConvention = Cc)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool obs_source_muted(IntPtr source);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_source_set_sync_offset(IntPtr source, long offsetNs);
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr obs_scene_create([MarshalAs(U8)] string name);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_scene_release(IntPtr scene);
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr obs_scene_get_source(IntPtr scene);
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr obs_scene_add(IntPtr scene, IntPtr source);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_sceneitem_set_bounds_type(IntPtr item, int type);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_sceneitem_set_bounds_alignment(IntPtr item, uint alignment);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_sceneitem_set_bounds(IntPtr item, ref Vec2 bounds);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_sceneitem_set_pos(IntPtr item, ref Vec2 pos);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_sceneitem_set_visible(IntPtr item, [MarshalAs(UnmanagedType.U1)] bool visible);
    [DllImport(Lib, CallingConvention = Cc)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool obs_sceneitem_visible(IntPtr item);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_sceneitem_set_bounds_crop(IntPtr item, [MarshalAs(UnmanagedType.U1)] bool crop);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_sceneitem_remove(IntPtr item);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_source_filter_add(IntPtr source, IntPtr filter);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_source_filter_remove(IntPtr source, IntPtr filter);
    /// <summary>The source's filter of that name, as a new reference (release it), or zero.</summary>
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr obs_source_get_filter_by_name(IntPtr source, [MarshalAs(U8)] string name);
    [DllImport(Lib, CallingConvention = Cc)] public static extern uint obs_source_get_height(IntPtr source);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_sceneitem_set_scale_filter(IntPtr item, int filter);
    /// <summary>The item's source (no reference taken).</summary>
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr obs_sceneitem_get_source(IntPtr item);
    [DllImport(Lib, CallingConvention = Cc)] public static extern int obs_sceneitem_get_scale_filter(IntPtr item);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_sceneitem_get_bounds(IntPtr item, out Vec2 bounds);
    [DllImport(Lib, CallingConvention = Cc)] public static extern int obs_sceneitem_get_bounds_type(IntPtr item);

    // Views: a second picture (the camera alone), with its own size, for its own encoder
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr obs_view_create();
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_view_destroy(IntPtr view);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_view_set_source(IntPtr view, uint channel, IntPtr source);
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr obs_view_add2(IntPtr view, ref ObsVideoInfo ovi);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_view_remove(IntPtr view);

    // Encoders
    [DllImport(Lib, CallingConvention = Cc)]
    public static extern IntPtr obs_video_encoder_create([MarshalAs(U8)] string id, [MarshalAs(U8)] string name, IntPtr settings, IntPtr hotkeyData);
    [DllImport(Lib, CallingConvention = Cc)]
    public static extern IntPtr obs_audio_encoder_create([MarshalAs(U8)] string id, [MarshalAs(U8)] string name, IntPtr settings, UIntPtr mixerIdx, IntPtr hotkeyData);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_encoder_set_video(IntPtr encoder, IntPtr video);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_source_inc_showing(IntPtr source);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_source_dec_showing(IntPtr source);
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr obs_source_get_proc_handler(IntPtr source);
    [DllImport(Lib, CallingConvention = Cc)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool obs_encoder_set_frame_rate_divisor(IntPtr encoder, uint divisor);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_encoder_set_audio(IntPtr encoder, IntPtr audio);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_encoder_release(IntPtr encoder);

    // Outputs
    [DllImport(Lib, CallingConvention = Cc)]
    public static extern IntPtr obs_output_create([MarshalAs(U8)] string id, [MarshalAs(U8)] string name, IntPtr settings, IntPtr hotkeyData);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_output_release(IntPtr output);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_output_set_video_encoder(IntPtr output, IntPtr encoder);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_output_set_audio_encoder(IntPtr output, IntPtr encoder, UIntPtr idx);
    [DllImport(Lib, CallingConvention = Cc)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool obs_output_start(IntPtr output);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_output_stop(IntPtr output);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_output_force_stop(IntPtr output);
    [DllImport(Lib, CallingConvention = Cc)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool obs_output_active(IntPtr output);
    /// <summary>The encoded pictures the output has taken since it started.</summary>
    [DllImport(Lib, CallingConvention = Cc)] public static extern int obs_output_get_total_frames(IntPtr output);
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr obs_output_get_last_error(IntPtr output);
    [DllImport(Lib, CallingConvention = Cc)] [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool obs_output_pause(IntPtr output, [MarshalAs(UnmanagedType.U1)] bool pause);
    [DllImport(Lib, CallingConvention = Cc)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool obs_output_paused(IntPtr output);
    [DllImport(Lib, CallingConvention = Cc)] public static extern ulong obs_output_get_total_bytes(IntPtr output);
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr obs_output_get_signal_handler(IntPtr output);
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr obs_output_get_proc_handler(IntPtr output);
    /// <summary>Settings merged into a running output's (a replay buffer reads its "directory" when it writes a clip).</summary>
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_output_update(IntPtr output, IntPtr settings);

    // ---- an output of Kairos's own (the replay on the disk: Engine/Replay/DiskReplayOutput.cs)
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_register_output_s(IntPtr info, nuint size);
    [DllImport(Lib, CallingConvention = Cc)] [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool obs_output_can_begin_data_capture(IntPtr output, uint flags);
    [DllImport(Lib, CallingConvention = Cc)] [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool obs_output_initialize_encoders(IntPtr output, uint flags);
    [DllImport(Lib, CallingConvention = Cc)] [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool obs_output_begin_data_capture(IntPtr output, uint flags);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_output_end_data_capture(IntPtr output);
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr obs_output_get_name(IntPtr output);
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr obs_output_get_video_encoder(IntPtr output);
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr obs_output_get_audio_encoder(IntPtr output, nuint idx);
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr obs_encoder_get_codec(IntPtr encoder);
    [DllImport(Lib, CallingConvention = Cc)] public static extern uint obs_encoder_get_width(IntPtr encoder);
    [DllImport(Lib, CallingConvention = Cc)] public static extern uint obs_encoder_get_height(IntPtr encoder);
    [DllImport(Lib, CallingConvention = Cc)] public static extern uint obs_encoder_get_sample_rate(IntPtr encoder);
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr obs_encoder_audio(IntPtr encoder);
    [DllImport(Lib, CallingConvention = Cc)] public static extern nuint audio_output_get_channels(IntPtr audio);
    [DllImport(Lib, CallingConvention = Cc)] [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool obs_encoder_get_extra_data(IntPtr encoder, out IntPtr data, out nuint size);
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr obs_data_get_string(IntPtr data, [MarshalAs(U8)] string name);
    [DllImport(Lib, CallingConvention = Cc)] [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool signal_handler_add(IntPtr handler, [MarshalAs(U8)] string declaration);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void signal_handler_signal(IntPtr handler, [MarshalAs(U8)] string signal, ref CallData calldata);
    [DllImport(Lib, CallingConvention = Cc)]
    public static extern unsafe void proc_handler_add(IntPtr handler, [MarshalAs(U8)] string declaration,
        delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void> proc, IntPtr data);
    [DllImport(Lib, CallingConvention = Cc, EntryPoint = "calldata_set_data")]
    static extern void calldata_set_data_ptr(IntPtr calldata, [MarshalAs(U8)] string name, byte[] value, UIntPtr size);
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr os_generate_formatted_filename([MarshalAs(U8)] string extension,
        [MarshalAs(UnmanagedType.U1)] bool space, [MarshalAs(U8)] string format);

    /// <summary>calldata_set_string (static inline in C) on a calldata a proc handler was given.</summary>
    public static void CallDataSetString(IntPtr cd, string name, string value)
    {
        byte[] bytes = [.. System.Text.Encoding.UTF8.GetBytes(value), 0];
        calldata_set_data_ptr(cd, name, bytes, (UIntPtr)bytes.Length);
    }

    // Volume meters (obs-audio-controls.h)
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr obs_volmeter_create(int faderType);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_volmeter_destroy(IntPtr volmeter);
    [DllImport(Lib, CallingConvention = Cc)] [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool obs_volmeter_attach_source(IntPtr volmeter, IntPtr source);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_volmeter_detach_source(IntPtr volmeter);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_volmeter_add_callback(IntPtr volmeter, ObsVolmeterCallback callback, IntPtr param);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_volmeter_remove_callback(IntPtr volmeter, ObsVolmeterCallback callback, IntPtr param);

    // Raw audio taps (obs-source.h)
    [DllImport(Lib, CallingConvention = Cc)]
    public static extern void obs_source_add_audio_capture_callback(IntPtr source, ObsAudioCaptureCallback callback, IntPtr param);
    [DllImport(Lib, CallingConvention = Cc)]
    public static extern void obs_source_remove_audio_capture_callback(IntPtr source, ObsAudioCaptureCallback callback, IntPtr param);
    /// <summary>OBS_SOURCE_FLAG_FORCE_MONO: libobs makes the source's sound mono (the mean of its channels) before anything hears it.</summary>
    public const uint SourceFlagForceMono = 2;
    [DllImport(Lib, CallingConvention = Cc)] public static extern uint obs_source_get_flags(IntPtr source);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_source_set_flags(IntPtr source, uint flags);

    // Graphics (obs.h, graphics/graphics.h): the screenshot's copy of the canvas
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_add_tick_callback(ObsTickCallback tick, IntPtr param);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_remove_tick_callback(ObsTickCallback tick, IntPtr param);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_enter_graphics();
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_leave_graphics();
    /// <summary>The graphics device under libobs (an ID3D11Device on Windows); call inside obs_enter_graphics.</summary>
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr gs_get_device_obj();
    /// <summary>The screen's (an HMONITOR) place among the outputs of libobs's graphics card, or -1; inside obs_enter_graphics.</summary>
    [DllImport(Lib, CallingConvention = Cc)] public static extern int gs_duplicator_get_monitor_index(IntPtr monitor);
    /// <summary>libobs's DXGI copy of that output (shared, counted), or null when DXGI cannot copy it; inside obs_enter_graphics.</summary>
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr gs_duplicator_create(int monitorIndex);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void gs_duplicator_destroy(IntPtr duplicator);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_render_main_texture();
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr obs_get_main_texture();
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr gs_texrender_create(int format, int zsformat);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void gs_texrender_destroy(IntPtr texrender);
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr gs_texture_create(uint width, uint height, int colorFormat, uint levels, IntPtr data, uint flags);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void gs_texture_destroy(IntPtr texture);
    /// <summary>A shared texture's handle another process opens (OpenSharedResource); 0: none.</summary>
    [DllImport(Lib, CallingConvention = Cc)] public static extern uint gs_texture_get_shared_handle(IntPtr texture);
    /// <summary>A keyed-mutex texture taken with <paramref name="key"/> within <paramref name="ms"/>: 0 when taken.</summary>
    [DllImport(Lib, CallingConvention = Cc)] public static extern int gs_texture_acquire_sync(IntPtr texture, ulong key, uint ms);
    [DllImport(Lib, CallingConvention = Cc)] public static extern int gs_texture_release_sync(IntPtr texture, ulong key);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void gs_copy_texture(IntPtr destination, IntPtr source);
    /// <summary>Lets a texrender drawn once be drawn again (begin refuses one already drawn).</summary>
    [DllImport(Lib, CallingConvention = Cc)] public static extern void gs_texrender_reset(IntPtr texrender);
    [DllImport(Lib, CallingConvention = Cc)] [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool gs_texrender_begin(IntPtr texrender, uint cx, uint cy);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void gs_texrender_end(IntPtr texrender);
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr gs_texrender_get_texture(IntPtr texrender);
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr gs_stagesurface_create(uint width, uint height, int format);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void gs_stagesurface_destroy(IntPtr stagesurf);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void gs_stage_texture(IntPtr dst, IntPtr src);
    [DllImport(Lib, CallingConvention = Cc)] [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool gs_stagesurface_map(IntPtr stagesurf, out IntPtr data, out uint linesize);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void gs_stagesurface_unmap(IntPtr stagesurf);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void gs_ortho(float left, float right, float top, float bottom, float znear, float zfar);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void gs_clear(uint flags, ref Vec4 color, float depth, byte stencil);
    [DllImport(Lib, CallingConvention = Cc)] public static extern void gs_blend_state_push();
    [DllImport(Lib, CallingConvention = Cc)] public static extern void gs_blend_state_pop();
    [DllImport(Lib, CallingConvention = Cc)] public static extern void gs_blend_function(int src, int dest);
    /// <summary>The source with one reference more (null when it is being destroyed), until obs_source_release.</summary>
    [DllImport(Lib, CallingConvention = Cc)] public static extern IntPtr obs_source_get_ref(IntPtr source);
    /// <summary>Draws the source alone at its own size (its filters too); inside a texrender, on the graphics thread.</summary>
    [DllImport(Lib, CallingConvention = Cc)] public static extern void obs_source_video_render(IntPtr source);

    // Callbacks
    [DllImport(Lib, CallingConvention = Cc)] [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool proc_handler_call(IntPtr handler, [MarshalAs(U8)] string name, ref CallData calldata);
    [DllImport(Lib, CallingConvention = Cc)]
    public static extern void signal_handler_connect(IntPtr handler, [MarshalAs(U8)] string signal, ObsSignalCallback callback, IntPtr data);
    [DllImport(Lib, CallingConvention = Cc)]
    public static extern void signal_handler_disconnect(IntPtr handler, [MarshalAs(U8)] string signal, ObsSignalCallback callback, IntPtr data);
    [DllImport(Lib, CallingConvention = Cc)] [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool calldata_get_string(ref CallData calldata, [MarshalAs(U8)] string name, out IntPtr str);
    [DllImport(Lib, CallingConvention = Cc)]
    static extern void calldata_set_data(ref CallData calldata, [MarshalAs(U8)] string name, ref byte value, UIntPtr size);

    /// <summary>calldata_set_bool from callback/calldata.h (static inline in C): a one-byte bool.</summary>
    public static void CallDataSetBool(ref CallData cd, string name, bool value)
    {
        byte b = value ? (byte)1 : (byte)0;
        calldata_set_data(ref cd, name, ref b, 1);
    }

    public static string? Utf8(IntPtr p) => p == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(p);

    /// <summary>calldata_free from callback/calldata.h (static inline in C).</summary>
    public static void FreeCallData(ref CallData cd)
    {
        if (cd.Fixed == 0 && cd.Stack != IntPtr.Zero)
            bfree(cd.Stack);
        cd = default;
    }
}

/// <summary>Owned obs_data_t handle.</summary>
public sealed class ObsData : IDisposable
{
    public IntPtr Handle { get; private set; } = Obs.obs_data_create();

    public ObsData Set(string name, string value) { Obs.obs_data_set_string(Handle, name, value); return this; }
    public ObsData Set(string name, long value) { Obs.obs_data_set_int(Handle, name, value); return this; }
    public ObsData Set(string name, bool value) { Obs.obs_data_set_bool(Handle, name, value); return this; }
    public ObsData Set(string name, double value) { Obs.obs_data_set_double(Handle, name, value); return this; }

    public void Dispose()
    {
        if (Handle != IntPtr.Zero)
            Obs.obs_data_release(Handle);
        Handle = IntPtr.Zero;
    }
}
