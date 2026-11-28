using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Kairos.Engine.Edit;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using Blend = Kairos.Engine.Edit.Blend;
using Rect = System.Windows.Rect;

namespace Kairos.Engine.Gpu;

/// <summary>How one picture is to be drawn: its look (the FFmpeg text, the only description of it), blurred boxes, and the area shown.</summary>
/// <param name="Boxes">Blurred boxes, 0..1 of the picture.</param>
/// <param name="Area">The part of the picture shown (a part zooming in), 0..1; null: all of it.</param>
public sealed record PictureRecipe(string? Look = null, IReadOnlyList<Rect>? Boxes = null, Rect? Area = null)
{
    public static readonly PictureRecipe Plain = new();

    /// <summary>The effects on the picture, in the order they apply: after its look, its boxes and its area (<see cref="Edit.Effects.Steps"/>).</summary>
    public IReadOnlyList<EffectStep>? Effects { get; init; }

    /// <summary>Blended items mixed into the picture as it is shown, bottom first, over everything else of it (null: none, and no step for them).</summary>
    public IReadOnlyList<PictureLayer>? Layers { get; init; }

    /// <summary>
    /// The clip's flips and turn: the stored picture is read that way in its first step (no step more), and its look, boxes,
    /// area and effects are of the picture that gives. None: the first step it always was.
    /// </summary>
    public ClipTurn Turn { get; init; }
}

/// <summary>A blended item's drawing on the card (its colours times its alpha) and where it lies on the picture.</summary>
/// <param name="Quad">Its box before it is turned, 0..1 of the picture.</param>
/// <param name="Rotation">Degrees it is turned clockwise about the box's middle.</param>
/// <param name="Opacity">How much of it shows, 0..1.</param>
public sealed record PictureLayer(FrameTexture Texture, Rect Quad, double Rotation, double Opacity, Blend Blend);

/// <summary>Two pictures meeting: the second, its recipe, the way and how far.</summary>
public sealed record PictureCross(FrameTexture Other, PictureRecipe Recipe, TransitionKind Kind, double Progress, bool OtherIsFirst);

/// <summary>
/// Draws a decoded picture with pixel shaders: to RGB (16-bit float, the colour planes by Catmull-Rom), the look's steps, the blurred boxes,
/// to the size it is shown at (Lanczos both ways) and into the target. Each shader is built the first time it is needed. A look whose steps
/// cannot run here (a shader the driver refuses, a filter <see cref="GpuLook"/> does not know) runs on the processor, that look alone.
/// Draws on one thread at a time (the window's); its shaders may be built from any, and <see cref="Trim"/> runs when nobody draws.
/// </summary>
public sealed class PictureRenderer : IDisposable
{
    readonly GpuDevice _gpu;
    readonly ID3D11VertexShader _vertex;
    readonly ID3D11SamplerState _near, _linear;
    readonly ID3D11Buffer _values;
    /// <summary>Built on the device as first needed; the warm-up builds the first ones from its own thread.</summary>
    readonly ConcurrentDictionary<string, ID3D11PixelShader?> _shaders = new();
    readonly List<(Working Texture, bool Busy)> _pool = [];
    readonly Dictionary<string, (ID3D11Texture2D Texture, ID3D11ShaderResourceView View)> _curves = [];
    readonly Dictionary<string, IReadOnlyList<LookStep>?> _looks = [];

    /// <summary>What the working pictures may keep on the card when idle: beyond this the oldest go.</summary>
    const int PoolMost = 10;

    ID3D11DeviceContext Context => _gpu.Context;

    /// <summary>
    /// Each shader compiled once for the process: the device is made again for a player or editor opened after a while, and
    /// compiling them there held the window's thread 50 to 150 ms every time (measured 2026-11-08).
    /// </summary>
    static readonly ConcurrentDictionary<string, byte[]> Compiled = new();

    static readonly Lazy<string> Source = new(() =>
    {
        using var stream = typeof(PictureRenderer).Assembly.GetManifestResourceStream("Picture.hlsl")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    static byte[] Bytecode(string entry, string profile) => Compiled.GetOrAdd(entry + " " + profile,
        _ => Compiler.Compile(Source.Value, entry, "Picture.hlsl", profile, ShaderFlags.OptimizationLevel3).ToArray());

    internal PictureRenderer(GpuDevice gpu)
    {
        _gpu = gpu;
        _vertex = gpu.Device.CreateVertexShader(Bytecode("Fullscreen", "vs_4_0"));
        _near = gpu.Device.CreateSamplerState(new SamplerDescription(Filter.MinMagMipPoint, TextureAddressMode.Clamp, TextureAddressMode.Clamp, TextureAddressMode.Clamp));
        _linear = gpu.Device.CreateSamplerState(new SamplerDescription(Filter.MinMagMipLinear, TextureAddressMode.Clamp, TextureAddressMode.Clamp, TextureAddressMode.Clamp));
        _values = gpu.Device.CreateBuffer(new BufferDescription(64, BindFlags.ConstantBuffer));
    }

    ID3D11PixelShader? Shader(string entry)
    {
        if (_shaders.TryGetValue(entry, out var known))
            return known;
        ID3D11PixelShader? shader;
        try
        {
            shader = _gpu.Device.CreatePixelShader(Bytecode(entry, "ps_4_0"));
        }
        catch (SharpGen.Runtime.SharpGenException e)
        {
            ObsLog.Warn($"gpu preview: step {entry} not built: 0x{e.HResult:X}");
            shader = null;
        }
        if (_shaders.TryAdd(entry, shader))
            return shader;
        shader?.Dispose(); // the warm-up built it meanwhile
        return _shaders[entry];
    }

    /// <summary>Builds on the card what every picture needs (from any thread: the device makes shaders on any).</summary>
    internal void PrepareShaders()
    {
        foreach (string entry in new[] { "ToRgb", "Resize", "Copy" })
            Shader(entry);
    }

    /// <summary>Lets go of the pictures it worked on (nobody draws: the last user let go of the device), keeping its shaders.</summary>
    internal void Trim()
    {
        foreach (var (texture, _) in _pool)
            texture.Dispose();
        _pool.Clear();
        _processorTarget?.Dispose();
        _processorView?.Dispose();
        _processorPicture?.Dispose();
        _processorLook?.Dispose();
        (_processorTarget, _processorView, _processorPicture, _processorLook) = (null, null, null, null);
        _trail?.Dispose();
        _trail = null;
    }

    /// <summary>A working picture the size asked for (16-bit float).</summary>
    sealed class Working(ID3D11Device device, int width, int height) : IDisposable
    {
        public readonly int Width = width, Height = height;
        public readonly ID3D11Texture2D Texture = device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.R16G16B16A16_Float,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
        });
        public ID3D11RenderTargetView Target => _target ??= device.CreateRenderTargetView(Texture);
        public ID3D11ShaderResourceView View => _view ??= device.CreateShaderResourceView(Texture);
        ID3D11RenderTargetView? _target;
        ID3D11ShaderResourceView? _view;

        public void Dispose()
        {
            _target?.Dispose();
            _view?.Dispose();
            Texture.Dispose();
        }
    }

    Working Take(int width, int height)
    {
        for (int i = 0; i < _pool.Count; i++)
            if (!_pool[i].Busy && _pool[i].Texture.Width == width && _pool[i].Texture.Height == height)
            {
                var found = _pool[i].Texture;
                _pool[i] = (found, true);
                return found;
            }
        // Another size (the window changed): the ones not in use go, the oldest first, before more are made.
        for (int i = 0; i < _pool.Count && _pool.Count >= PoolMost; )
        {
            if (_pool[i].Busy)
            {
                i++;
                continue;
            }
            _pool[i].Texture.Dispose();
            _pool.RemoveAt(i);
        }
        var made = new Working(_gpu.Device, width, height);
        _pool.Add((made, true));
        return made;
    }

    void Give(Working texture)
    {
        for (int i = 0; i < _pool.Count; i++)
            if (ReferenceEquals(_pool[i].Texture, texture))
            {
                _pool[i] = (texture, false);
                return;
            }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Values
    {
        public Vector4f A, B, C, D;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Vector4f(float x = 0, float y = 0, float z = 0, float w = 0)
    {
        public float X = x, Y = y, Z = z, W = w;
    }

    void Draw(string entry, ID3D11RenderTargetView target, int width, int height, Values values, RawRect? only = null,
        ID3D11ShaderResourceView? y = null, ID3D11ShaderResourceView? uv = null, ID3D11ShaderResourceView? source = null, ID3D11ShaderResourceView? curve = null, ID3D11ShaderResourceView? other = null)
    {
        var shader = RefusedForTest.Contains(entry) ? null : Shader(entry);
        if (shader == null)
            throw new StepRefused(entry);
        var context = Context;
        context.UpdateSubresource(in values, _values);
        context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        context.IASetInputLayout(null);
        context.VSSetShader(_vertex);
        context.PSSetShader(shader);
        context.PSSetConstantBuffer(0, _values);
        context.PSSetSampler(0, _near);
        context.PSSetSampler(1, _linear);
        context.OMSetRenderTargets(target);
        context.RSSetViewport(new Viewport(width, height));
        context.RSSetScissorRect(only?.Left ?? 0, only?.Top ?? 0, (only?.Right ?? width) - (only?.Left ?? 0), (only?.Bottom ?? height) - (only?.Top ?? 0));
        context.RSSetState(only == null ? null : Scissored());
        context.PSSetShaderResource(0, y!);
        context.PSSetShaderResource(1, uv!);
        context.PSSetShaderResource(2, source!);
        context.PSSetShaderResource(3, curve!);
        context.PSSetShaderResource(4, other!);
        context.Draw(3, 0);
        // A picture cannot be read and drawn on at once: everything is let go after each step.
        context.PSSetShaderResource(0, null!);
        context.PSSetShaderResource(1, null!);
        context.PSSetShaderResource(2, null!);
        context.PSSetShaderResource(3, null!);
        context.PSSetShaderResource(4, null!);
        context.UnsetRenderTargets();
    }

    readonly record struct RawRect(int Left, int Top, int Right, int Bottom);

    ID3D11RasterizerState? _scissored;

    ID3D11RasterizerState Scissored() => _scissored ??= _gpu.Device.CreateRasterizerState(new RasterizerDescription(CullMode.None, FillMode.Solid) { ScissorEnable = true });

    sealed class StepRefused(string step) : Exception("Refused: " + step);

    /// <summary>
    /// Draws <paramref name="frame"/> by <paramref name="recipe"/> (with <paramref name="cross"/> meeting another) on <paramref name="target"/>,
    /// <paramref name="width"/> × <paramref name="height"/> pixels. True when it is all queued on the card.
    /// </summary>
    public bool Render(FrameTexture frame, PictureRecipe recipe, ID3D11RenderTargetView target, int width, int height, PictureCross? cross = null)
    {
        Working? first = null, second = null;
        try
        {
            first = Side(frame, recipe, width, height);
            if (cross != null)
            {
                second = Side(cross.Other, cross.Recipe, width, height, trail: false);
                var (a, b) = cross.OtherIsFirst ? (second, first) : (first, second);
                var mixed = Take(width, height);
                Draw("Mix", mixed.Target, width, height, new Values { A = new((float)Mode(cross.Kind), (float)cross.Progress) }, source: a.View, other: b.View);
                Give(first);
                first = mixed;
            }
            foreach (var layer in recipe.Layers ?? [])
            {
                if (layer.Texture.Colour == null || layer.Quad.Width <= 0 || layer.Quad.Height <= 0)
                    continue;
                double turn = layer.Rotation * Math.PI / 180;
                LayerPasses++;
                first = Pass("Layer", first, new Values
                {
                    A = new((float)layer.Quad.X, (float)layer.Quad.Y, (float)layer.Quad.Width, (float)layer.Quad.Height),
                    B = new((float)Math.Cos(turn), (float)Math.Sin(turn), (float)Math.Clamp(layer.Opacity, 0, 1), (int)layer.Blend),
                    D = new(width, height),
                }, layer.Texture.Colour);
            }
            Draw("Copy", target, width, height, default, source: first.View);
            Context.Flush();
            return true;
        }
        catch (StepRefused)
        {
            return false;
        }
        finally
        {
            if (first != null)
                Give(first);
            if (second != null)
                Give(second);
        }
    }

    /// <summary>How many blended layers were mixed in so far (tests: a picture without one costs no step).</summary>
    internal int LayerPasses { get; private set; }

    static int Mode(TransitionKind kind) => kind switch
    {
        TransitionKind.FadeBlack => 2,
        TransitionKind.Wipe => 3,
        TransitionKind.Slide => 4,
        _ => 1,
    };

    /// <summary>One picture all the way to the size shown, in a working picture the caller gives back.</summary>
    /// <param name="trail">False for the other side of a transition (a held picture): the one motion-blur trail stays this side's.</param>
    Working Side(FrameTexture frame, PictureRecipe recipe, int width, int height, bool trail = true)
    {
        // Flipped or turned: the same first step reads the stored picture from where each shown point is in it (C and D:
        // the shown point times a matrix, plus a corner), into a picture of the turned size. Everything after is of that size.
        var turn = recipe.Turn;
        bool turned = !turn.IsPlain;
        var (shownWidth, shownHeight) = turn.Size(frame.Width, frame.Height);
        var (corner, right, down) = (turn.ToStored(new Point(0, 0)), turn.ToStored(new Point(1, 0)), turn.ToStored(new Point(0, 1)));
        Vector4f matrix = turned ? new((float)(right.X - corner.X), (float)(down.X - corner.X), (float)(right.Y - corner.Y), (float)(down.Y - corner.Y)) : default;
        Vector4f origin = turned ? new((float)corner.X, (float)corner.Y) : default;
        var current = Take(shownWidth, shownHeight);
        if (frame.Colour != null)
            Draw(turned ? "CopyTurned" : "Copy", current.Target, shownWidth, shownHeight, new Values { C = matrix, D = origin }, source: frame.Colour);
        else
        {
            var (yScale, yOffset, cScale, cOffset) = frame.Range();
            Draw(turned ? "ToRgbTurned" : "ToRgb", current.Target, shownWidth, shownHeight,
                new Values { A = new(yScale, yOffset, cScale, cOffset), B = new(frame.Kr, frame.Kb, frame.Pq ? 1 : 0), C = matrix, D = origin }, y: frame.Luma, uv: frame.Chroma);
        }

        if (!_looks.TryGetValue(recipe.Look ?? "", out var steps))
            _looks[recipe.Look ?? ""] = steps = GpuLook.Parse(recipe.Look);
        if (recipe.Look != null && (steps == null || !_refusedLooks.Contains(recipe.Look) && !TrySteps(steps, frame, ref current)))
        {
            // This look alone runs on the processor, the rest of the picture stays here.
            if (_refusedLooks.Add(recipe.Look))
                ObsLog.Warn("gpu preview: a look runs on the processor");
            current = LookOnProcessor(recipe.Look, frame, current);
        }
        else if (recipe.Look != null && _refusedLooks.Contains(recipe.Look))
            current = LookOnProcessor(recipe.Look, frame, current);
        foreach (var box in recipe.Boxes ?? [])
            current = BlurBox(box, current);
        var area = recipe.Area ?? new Rect(0, 0, 1, 1);
        bool sameSize = width == shownWidth && height == shownHeight && area == new Rect(0, 0, 1, 1);
        if (!sameSize)
        {
            var wide = Take(width, shownHeight);
            Draw("Resize", wide.Target, width, shownHeight, new Values { A = new(1, (float)area.X, (float)area.Width), D = new(width, height) }, source: current.View);
            Give(current);
            current = Take(width, height);
            Draw("Resize", current.Target, width, height, new Values { A = new(0, (float)area.Y, (float)area.Height), D = new(width, height) }, source: wide.View);
            Give(wide);
        }
        // The effects change the picture as it is shown: its look, its boxes and its area are in it.
        foreach (var step in recipe.Effects ?? [])
            current = Effect(step, frame, current, trail);
        return current;
    }

    /// <summary>One more step from <paramref name="from"/>, which goes back to the pool.</summary>
    Working Pass(string entry, Working from, Values values, ID3D11ShaderResourceView? other = null)
    {
        var to = Take(from.Width, from.Height);
        Draw(entry, to.Target, to.Width, to.Height, values, source: from.View, other: other);
        Give(from);
        return to;
    }

    Working? _trail;
    double _trailAt = double.NaN;

    /// <summary>
    /// An effect on the picture, with the numbers its filter text is written from (<see cref="Effects"/>), so the card's
    /// picture and the saved clip's are one description. A step the card refuses ends the drawing (the caller's other way shows it).
    /// </summary>
    Working Effect(EffectStep step, FrameTexture frame, Working current, bool trail)
    {
        int w = current.Width, h = current.Height;
        var matrix = new Vector4f(0, 0, frame.Kr, frame.Kb);
        Working Shift(Working from) => Pass("Shift", from, new Values { A = new(Effects.ShiftPixels(step.A, w), Effects.ShiftPixels(step.B, w)) });
        Working Grain(Working from) => Pass("Grain", from, new Values { A = new(Effects.Noise(step.Kind, step.Strength) / 255f, frame.Number % 1024), D = matrix });
        Working Vignette(Working from) => Pass("Vignette", from, new Values { A = new((float)Effects.VignetteAngle(step.Kind, step.Strength)) });
        switch (step.Kind)
        {
            case EffectKind.Flash:
                return Pass("Eq", current, new Values { A = new((float)step.A, 1, 1), D = matrix });
            case EffectKind.RgbSplit or EffectKind.Glitch:
                return Shift(current);
            case EffectKind.Vignette:
                return Vignette(current);
            case EffectKind.OldFilm:
                var m = Effects.Sepia(step.Strength);
                var tinted = Pass("Matrix", Grain(current), new Values { A = new((float)m[0], (float)m[1], (float)m[2]), B = new((float)m[3], (float)m[4], (float)m[5]), C = new((float)m[6], (float)m[7], (float)m[8]) });
                return Vignette(tinted);
            case EffectKind.Vhs:
                var (rows, thick) = Effects.Lines(h);
                return Pass("Lines", Grain(Shift(current)), new Values { A = new(rows, thick, (float)Effects.LineShade(step.Strength)) });
            case EffectKind.Glow:
            {
                // The soft copy is made small (a soft picture loses nothing by it) and read back smoothly.
                int shrink = h >= 720 ? 4 : h >= 360 ? 2 : 1, sw = Math.Max(2, w / shrink), sh = Math.Max(2, h / shrink);
                var narrow = Take(sw, h);
                Draw("Resize", narrow.Target, sw, h, new Values { A = new(1, 0, 1), D = new(sw, sh) }, source: current.View);
                var small = Take(sw, sh);
                Draw("Resize", small.Target, sw, sh, new Values { A = new(0, 0, 1), D = new(sw, sh) }, source: narrow.View);
                Give(narrow);
                float sigma = (float)(Effects.GlowSigma(h) / shrink);
                var along = Pass("Gauss", small, new Values { A = new(1f / sw, 0, sigma) });
                var soft = Pass("Gauss", along, new Values { A = new(0, 1f / sh, sigma) });
                var lit = Take(w, h);
                Draw("Screen", lit.Target, w, h, new Values { A = new((float)Effects.GlowOpacity(step.Strength)) }, source: current.View, other: soft.View);
                Give(soft);
                Give(current);
                return lit;
            }
            case EffectKind.MotionBlur:
            {
                if (!trail)
                    return current; // a held picture's blur is itself: the other side never restarts this side's trail
                // Mixed with the last picture drawn, which is kept: a jump in time (or another size) starts the trail again.
                bool follows = _trail != null && _trail.Width == w && _trail.Height == h && Math.Abs(step.B - _trailAt) < 0.25;
                if (_trail == null || _trail.Width != w || _trail.Height != h)
                {
                    _trail?.Dispose();
                    _trail = new Working(_gpu.Device, w, h);
                }
                var mixed = current;
                if (follows && step.B != _trailAt)
                    mixed = Pass("Trail", current, new Values { A = new(2f / (Effects.BlurFrames(step.Strength) + 1)) }, _trail.View);
                else if (follows)
                    return CopyOf(_trail, current); // the same picture drawn again (paused, the window resized): its trail as it was
                Context.CopyResource(_trail.Texture, mixed.Texture);
                _trailAt = step.B;
                return mixed;
            }
            default:
                return current;
        }
    }

    /// <summary>The kept picture copied over a working one.</summary>
    Working CopyOf(Working kept, Working into)
    {
        Context.CopyResource(into.Texture, kept.Texture);
        return into;
    }

    readonly HashSet<string> _refusedLooks = [];

    /// <summary>Steps said to be refused, whatever the driver says (tests).</summary>
    internal HashSet<string> RefusedForTest { get; } = [];

    /// <summary>The look's steps on the card; false, the picture as it was, if a step cannot run here.</summary>
    bool TrySteps(IReadOnlyList<LookStep> steps, FrameTexture frame, ref Working current)
    {
        var from = current;
        Working? latest = null;
        try
        {
            foreach (var step in steps)
            {
                var next = Take(from.Width, from.Height); // the picture's size as it is shown (a turned one's is not the frame's)
                try
                {
                    ApplyStep(step, frame, latest ?? from, next);
                }
                catch (StepRefused)
                {
                    Give(next);
                    throw;
                }
                if (latest != null)
                    Give(latest);
                latest = next;
            }
        }
        catch (StepRefused)
        {
            if (latest != null)
                Give(latest);
            return false;
        }
        if (latest != null)
        {
            Give(from);
            current = latest;
        }
        return true;
    }

    FrameFilter? _processorLook;
    ID3D11Texture2D? _processorPicture;
    ID3D11RenderTargetView? _processorTarget;
    ID3D11ShaderResourceView? _processorView;
    (int Width, int Height) _processorSize;

    /// <summary>The picture read back, the look's FFmpeg text run on it, and put back. Slower, and only for a look the card refuses.</summary>
    Working LookOnProcessor(string look, FrameTexture frame, Working current)
    {
        int w = current.Width, h = current.Height;
        if (_processorPicture == null || _processorSize != (w, h))
        {
            _processorTarget?.Dispose();
            _processorView?.Dispose();
            _processorPicture?.Dispose();
            _processorLook?.Dispose();
            _processorPicture = _gpu.Device.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)w,
                Height = (uint)h,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
            });
            _processorTarget = _gpu.Device.CreateRenderTargetView(_processorPicture);
            _processorView = _gpu.Device.CreateShaderResourceView(_processorPicture);
            _processorLook = new FrameFilter(w, h, look);
            _processorSize = (w, h);
        }
        _processorLook!.SetFilter(look);
        Draw("Copy", _processorTarget!, w, h, default, source: current.View);
        var bytes = Read(_processorPicture, w, h);
        _processorLook.Apply(bytes);
        var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        Context.UpdateSubresource(_processorPicture, 0, null, pin.AddrOfPinnedObject(), (uint)(w * 4), 0);
        pin.Free();
        Draw("Copy", current.Target, w, h, default, source: _processorView);
        return current;
    }

    void ApplyStep(LookStep step, FrameTexture frame, Working from, Working to)
    {
        int w = to.Width, h = to.Height;
        switch (step)
        {
            case EqStep e:
                Draw("Eq", to.Target, w, h, new Values { A = new(e.Brightness, e.Contrast, e.Saturation), D = new(0, 0, frame.Kr, frame.Kb) }, source: from.View);
                break;
            case BalanceStep b:
                Draw("Balance", to.Target, w, h, new Values
                {
                    A = new(b.Shadows[0], b.Shadows[1], b.Shadows[2]),
                    B = new(b.Midtones[0], b.Midtones[1], b.Midtones[2]),
                    C = new(b.Highlights[0], b.Highlights[1], b.Highlights[2]),
                }, source: from.View);
                break;
            case CurveStep c:
                Draw("Curves", to.Target, w, h, default, source: from.View, curve: CurveView(c));
                break;
            case UnsharpStep u:
                Draw("Unsharp", to.Target, w, h, new Values { A = new(u.Amount), D = new(0, 0, frame.Kr, frame.Kb) }, source: from.View);
                break;
            case GrainStep g:
                Draw("Grain", to.Target, w, h, new Values { A = new(g.Strength, frame.Number % 1024), D = new(0, 0, frame.Kr, frame.Kb) }, source: from.View);
                break;
        }
    }

    ID3D11ShaderResourceView CurveView(CurveStep step)
    {
        string key = string.Join(',', step.Table.Where((_, i) => i % 32 == 0));
        if (_curves.TryGetValue(key, out var known))
            return known.View;
        foreach (var old in _curves.Values)
        {
            old.View.Dispose();
            old.Texture.Dispose();
        }
        _curves.Clear();
        var texture = _gpu.Device.CreateTexture2D(new Texture2DDescription
        {
            Width = 256,
            Height = 1,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.R32_Float,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource,
        });
        var pin = GCHandle.Alloc(step.Table, GCHandleType.Pinned);
        Context.UpdateSubresource(texture, 0, null, pin.AddrOfPinnedObject(), 256 * sizeof(float), 0);
        pin.Free();
        var view = _gpu.Device.CreateShaderResourceView(texture);
        _curves[key] = (texture, view);
        return view;
    }

    /// <summary>The preview's blur: radius 20 on a 720-line picture, as the export.</summary>
    const double BlurPerLine = 20 / 720.0;

    Working BlurBox(Rect box, Working picture)
    {
        int w = picture.Width, h = picture.Height;
        var only = new RawRect((int)(box.Left * w), (int)(box.Top * h), (int)Math.Ceiling(box.Right * w), (int)Math.Ceiling(box.Bottom * h));
        if (only.Right - only.Left < 2 || only.Bottom - only.Top < 2)
            return picture;
        float radius = (float)Math.Max(1, BlurPerLine * h);
        var bounds = new Vector4f((only.Left + 0.5f) / w, (only.Top + 0.5f) / h, (only.Right - 0.5f) / w, (only.Bottom - 0.5f) / h);
        var along = Take(w, h);
        Context.CopyResource(along.Texture, picture.Texture);
        Draw("Blur", along.Target, w, h, new Values { A = new(1f / w, 0, radius), B = bounds }, only, source: picture.View);
        var down = Take(w, h);
        Context.CopyResource(down.Texture, along.Texture);
        Draw("Blur", down.Target, w, h, new Values { A = new(0, 1f / h, radius), B = bounds }, only, source: along.View);
        Give(along);
        Give(picture);
        return down;
    }

    public void Dispose()
    {
        foreach (var (texture, _) in _pool)
            texture.Dispose();
        _pool.Clear();
        foreach (var shader in _shaders.Values)
            shader?.Dispose();
        foreach (var (texture, view) in _curves.Values)
        {
            view.Dispose();
            texture.Dispose();
        }
        _vertex.Dispose();
        _near.Dispose();
        _linear.Dispose();
        _values.Dispose();
        _scissored?.Dispose();
        _trail?.Dispose();
        _processorLook?.Dispose();
        _processorTarget?.Dispose();
        _processorView?.Dispose();
        _processorPicture?.Dispose();
    }

    /// <summary>Reads a target back as BGRA (tests, and a look that runs on the processor).</summary>
    internal byte[] Read(ID3D11Texture2D texture, int width, int height)
    {
        var description = texture.Description;
        description.Usage = ResourceUsage.Staging;
        description.BindFlags = BindFlags.None;
        description.CPUAccessFlags = CpuAccessFlags.Read;
        description.MiscFlags = ResourceOptionFlags.None;
        using var staging = _gpu.Device.CreateTexture2D(description);
        Context.CopyResource(staging, texture);
        var map = Context.Map(staging, 0, MapMode.Read);
        var bytes = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            Marshal.Copy(map.DataPointer + (nint)(y * map.RowPitch), bytes, y * width * 4, width * 4);
        Context.Unmap(staging, 0);
        return bytes;
    }
}
