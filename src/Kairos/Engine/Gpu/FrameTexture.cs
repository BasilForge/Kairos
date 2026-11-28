using System.Runtime.InteropServices;
using FFmpeg.AutoGen;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using ID3D11Texture2D = Vortice.Direct3D11.ID3D11Texture2D;

namespace Kairos.Engine.Gpu;

/// <summary>
/// One decoded picture on the card, as the decoder gave it (NV12 or P010: copied on the card, never through memory), or a picture
/// decoded by the processor (BGRA). It stays on the card as long as it is kept, so changing a look shows at once with no decoding.
/// </summary>
public sealed unsafe class FrameTexture : IDisposable
{
    readonly ID3D11Texture2D _texture;
    readonly GpuDevice _gpu;
    /// <summary>A processor's picture on its way to the card: one for the texture's life, not one a picture (33 MB at 4K).</summary>
    byte[]? _pixels;

    public int Width { get; }
    public int Height { get; }
    public Format Format { get; }
    internal ID3D11ShaderResourceView? Luma { get; }
    internal ID3D11ShaderResourceView? Chroma { get; }
    internal ID3D11ShaderResourceView? Colour { get; }

    /// <summary>The time in the clip of the picture it holds now.</summary>
    public double Time { get; set; }

    /// <summary>How its numbers turn to colours.</summary>
    internal float Kr { get; private set; } = 0.2126f;
    internal float Kb { get; private set; } = 0.0722f;
    internal bool FullRange { get; private set; }

    /// <summary>An HDR10 picture (PQ): shown through the SDR tone curve (Picture.hlsl's PqToSdr).</summary>
    internal bool Pq { get; private set; }

    /// <summary>Which picture this is, for the grain (it changes from picture to picture).</summary>
    internal int Number { get; set; }

    FrameTexture(GpuDevice gpu, int width, int height, Format format)
    {
        _gpu = gpu;
        Width = width;
        Height = height;
        Format = format;
        bool colour = format == Format.B8G8R8A8_UNorm;
        _texture = gpu.Device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = format,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource,
        });
        if (colour)
            Colour = gpu.Device.CreateShaderResourceView(_texture);
        else
        {
            bool tenBit = format == Format.P010;
            Luma = gpu.Device.CreateShaderResourceView(_texture, new ShaderResourceViewDescription(_texture, ShaderResourceViewDimension.Texture2D, tenBit ? Format.R16_UNorm : Format.R8_UNorm));
            Chroma = gpu.Device.CreateShaderResourceView(_texture, new ShaderResourceViewDescription(_texture, ShaderResourceViewDimension.Texture2D, tenBit ? Format.R16G16_UNorm : Format.R8G8_UNorm));
        }
    }

    /// <summary>An empty colour picture of this size, filled by copies on the card (the Status page's live picture).</summary>
    internal static FrameTexture Bgra(GpuDevice gpu, int width, int height) => new(gpu, width, height, Format.B8G8R8A8_UNorm);

    /// <summary>A colour picture's pixels put in from memory (BGRA, its own size).</summary>
    internal void Fill(byte[] bgra)
    {
        fixed (byte* p = bgra)
            _gpu.Context.UpdateSubresource(_texture, 0, null, (IntPtr)p, (uint)(Width * 4), 0);
    }

    /// <summary>The texture itself (a copy on the card goes into it).</summary>
    internal ID3D11Texture2D Texture => _texture;

    /// <summary>The bytes a picture of this kind takes on the card.</summary>
    public long Bytes => Width * (long)Height * (Format == Format.P010 ? 3 : Format == Format.NV12 ? 2 : 4);

    /// <summary>What a decoded picture is held in.</summary>
    internal static Format FormatOf(AVFrame* frame)
    {
        if ((AVPixelFormat)frame->format != AVPixelFormat.AV_PIX_FMT_D3D11 || frame->hw_frames_ctx == null)
            return Format.B8G8R8A8_UNorm;
        return ((AVHWFramesContext*)frame->hw_frames_ctx->data)->sw_format switch
        {
            AVPixelFormat.AV_PIX_FMT_P010LE => Format.P010,
            AVPixelFormat.AV_PIX_FMT_NV12 => Format.NV12,
            _ => Format.B8G8R8A8_UNorm, // 4:2:2, 4:4:4: read back and converted (they would copy as nothing)
        };
    }

    /// <summary>A texture fit for this picture (<paramref name="reuse"/> when it already is), holding it.</summary>
    internal static FrameTexture From(GpuDevice gpu, AVFrame* frame, double time, FrameTexture? reuse, Share.BgraConverter converter)
    {
        var format = FormatOf(frame);
        int width = frame->width & ~1, height = frame->height & ~1;
        var texture = reuse;
        if (texture == null || texture.Width != width || texture.Height != height || texture.Format != format)
        {
            texture?.Dispose();
            texture = new FrameTexture(gpu, width, height, format);
        }
        texture.Time = time;
        texture.Number = (int)(time * 120); // the grain moves with the clip's time, the same each time it plays
        texture.Read(frame, converter);
        return texture;
    }

    void Read(AVFrame* frame, Share.BgraConverter converter)
    {
        (Kr, Kb) = frame->colorspace switch
        {
            AVColorSpace.AVCOL_SPC_BT2020_NCL or AVColorSpace.AVCOL_SPC_BT2020_CL => (0.2627f, 0.0593f),
            AVColorSpace.AVCOL_SPC_BT470BG or AVColorSpace.AVCOL_SPC_SMPTE170M => (0.299f, 0.114f),
            AVColorSpace.AVCOL_SPC_BT709 => (0.2126f, 0.0722f),
            _ => Height >= 720 ? (0.2126f, 0.0722f) : (0.299f, 0.114f),
        };
        FullRange = frame->color_range == AVColorRange.AVCOL_RANGE_JPEG;
        Pq = Colour == null && HdrVideo.IsPq(frame->color_trc); // a processor's picture had its curve on the way (BgraConverter)
        if (Colour != null)
        {
            fixed (byte* p = _pixels ??= new byte[Width * Height * 4])
            {
                converter.ConvertBest(frame, Width, Height, p, Width * 4);
                _gpu.Context.UpdateSubresource(_texture, 0, null, (IntPtr)p, (uint)(Width * 4), 0);
            }
            return;
        }
        IntPtr source = (IntPtr)frame->data[0];
        Marshal.AddRef(source);
        using var from = new ID3D11Texture2D(source);
        _gpu.Context.CopySubresourceRegion(_texture, 0, 0, 0, 0, from, (uint)(long)frame->data[1], new Box(0, 0, 0, Width, Height, 1));
    }

    /// <summary>The numbers that turn its luma and colour planes to 0..1: luma scale and offset, colour scale and offset.</summary>
    internal (float YScale, float YOffset, float CScale, float COffset) Range()
    {
        if (Format == Format.P010)
        {
            const float Unit = 65535f;
            return FullRange
                ? (Unit / (1023 * 64), 0, Unit / (1023 * 64), 512 * 64 / Unit)
                : (Unit / (876 * 64), 64 * 64 / Unit, Unit / (896 * 64), 512 * 64 / Unit);
        }
        return FullRange ? (1, 0, 1, 128 / 255f) : (255 / 219f, 16 / 255f, 255 / 224f, 128 / 255f);
    }

    public void Dispose()
    {
        Luma?.Dispose();
        Chroma?.Dispose();
        Colour?.Dispose();
        _texture.Dispose();
    }
}
