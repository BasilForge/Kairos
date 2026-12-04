using System.Buffers.Binary;
using System.Globalization;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Kairos.Engine;

namespace Kairos.App;

public sealed record NameValue(string Name, string Value);

public sealed record StatusDto(
    EngineStatus? Engine,
    string? LastClip,
    string? Error,
    bool PausedByUser,
    bool WaitingForGame,
    string Version,
    Engine.Voice.VoiceStatus? Voice = null,
    string? LastShot = null,
    Engine.Updates.UpdateStatus? Update = null,
    Engine.Updates.UpdateLook? Look = null,
    /// <summary>The recorder's process: the Status page's load line reads its CPU, memory and writes while it shows.</summary>
    int EnginePid = 0);

public sealed record CapsDto(
    List<MonitorInfo> Monitors,
    List<NameValue> Windows,
    List<NameValue> Mics,
    List<NameValue> Speakers,
    List<string> Encoders,
    string LibobsVersion,
    string? DefaultSpeaker = null,
    int RefreshHz = 0,
    string? DefaultMic = null,
    Engine.Audio.MicFacts? MicFacts = null,
    /// <summary>Windows' default communications playback device, which All PC sound records beside it (<see cref="Engine.Audio.ProcessAudioSupport.CallsToRecord"/>).</summary>
    string? DefaultCalls = null);

public static class Ipc
{
    /// <summary>
    /// The settings window's volumes and mutes while a slider moves: one pipe line the engine sets on its sources at once,
    /// its saved settings left as they are (Save or Revert then settles them).
    /// </summary>
    public static string LiveLine(Settings.AudioSettings a) => "live " + JsonSerializer.Serialize(Settings.LiveAudio.Of(a), Json);

    public static Settings.LiveAudio ParseLive(string json) =>
        JsonSerializer.Deserialize<Settings.LiveAudio>(json, Json) ?? throw new JsonException("no live audio");

    /// <summary>The engine's pipe (KAIROS_PIPE: the walk check's own made-up engine, never the running one).</summary>
    public static string PipeName { get; } = Environment.GetEnvironmentVariable("KAIROS_PIPE") is { Length: > 0 } pipe ? pipe : AppInfo.PipeName;

    /// <summary>
    /// A stream from the engine for as long as <paramref name="stop"/> allows: connects, asks <paramref name="request"/>, and
    /// lets <paramref name="read"/> read until the pipe ends; then <paramref name="gone"/>, and again a second later
    /// (overlapped reads: a cancel ends the one waiting, so the pipe closes at once and the engine stops its work for it).
    /// On the thread pool from the start: begun on the window's thread, its first step waited there for the window's first
    /// frame (200 ms of the Status page's picture, measured 2026-11-10).
    /// </summary>
    internal static Task Follow(string pipeName, string request, Func<NamedPipeClientStream, CancellationToken, Task> read, Action gone, CancellationToken stop) =>
        Task.Run(() => FollowNow(pipeName, request, read, gone, stop));

    static async Task FollowNow(string pipeName, string request, Func<NamedPipeClientStream, CancellationToken, Task> read, Action gone, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await client.ConnectAsync(1000, stop);
                await using (var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true })
                    await writer.WriteLineAsync(request.AsMemory(), stop);
                await read(client, stop);
            }
            catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException or OperationCanceledException)
            {
            }
            if (stop.IsCancellationRequested)
                return;
            gone();
            try
            {
                await Task.Delay(1000, stop);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
}

/// <summary>
/// One request line in, one response line out; "levels" instead keeps the connection open and streams
/// "systemDb micDb" lines about 30 times a second. Each connection is served on its own task, so a
/// stream never blocks other commands. Only the current user can connect.
/// </summary>
public sealed class PipeServer : IDisposable
{
    readonly Action<string, int>? _onRequest;
    readonly Func<IPreviewFeed>? _preview;
    readonly Func<ICardPreviewFeed>? _previewCard;
    const int MaxConnections = 8;
    static readonly TimeSpan LevelInterval = TimeSpan.FromMilliseconds(33);
    /// <summary>The live preview's turn: often enough for its 30 pictures a second (Windows's timer steps by about 16 ms).</summary>
    internal static readonly TimeSpan PreviewInterval = TimeSpan.FromMilliseconds(15);
    /// <summary>How often the shared texture's line is written (it changes only with the canvas's size or the recording).</summary>
    static readonly TimeSpan CardLookInterval = TimeSpan.FromMilliseconds(250);
    /// <summary>Turns with nothing new before a head is written anyway, so a client that went away fails a write (about 0.3 s).</summary>
    const int PreviewQuietTurns = 20;

    readonly Func<string, string> _handle;
    readonly Func<IReadOnlyList<(string Id, double Db)>> _levels;
    readonly CancellationTokenSource _cts = new();
    readonly string _name;
    /// <summary>A client that connects but sends no command is dropped after this, so it cannot hold a connection slot.</summary>
    readonly TimeSpan _idleTimeout;

    /// <param name="onRequest">Told each request and the id of the process that sent it (the engine logs who asked it to exit).</param>
    /// <param name="preview">
    /// "preview" streams the pictures of a feed made for that connection (<see cref="PreviewWire"/>) while the client
    /// stays; the feed is disposed with the connection, so nothing draws once the Status page goes.
    /// </param>
    public PipeServer(Func<string, string> handle, Func<IReadOnlyList<(string Id, double Db)>> levels, string? pipeName = null, TimeSpan? idleTimeout = null,
        Action<string, int>? onRequest = null, Func<IPreviewFeed>? preview = null, Func<ICardPreviewFeed>? previewCard = null)
    {
        _preview = preview;
        _previewCard = previewCard;
        _onRequest = onRequest;
        _name = pipeName ?? Ipc.PipeName;
        _idleTimeout = idleTimeout ?? TimeSpan.FromSeconds(5);
        _handle = handle;
        _levels = levels;
        _ = Task.Run(LoopAsync);
    }

    async Task LoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(_name, PipeDirection.InOut, MaxConnections,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(_cts.Token);
                var connected = server;
                server = null;
                _ = Task.Run(() => ServeAsync(connected));
            }
            catch (OperationCanceledException)
            {
                server?.Dispose();
                return;
            }
            catch (Exception e)
            {
                server?.Dispose();
                ObsLog.Warn($"pipe: {e.Message}");
                await Task.Delay(200);
            }
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint clientProcessId);

    async Task ServeAsync(NamedPipeServerStream server)
    {
        await using (server)
        {
            try
            {
                using var reader = new StreamReader(server, Encoding.UTF8, leaveOpen: true);
                await using var writer = new StreamWriter(server, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                string? request;
                using (var wait = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token))
                {
                    wait.CancelAfter(_idleTimeout);
                    request = (await reader.ReadLineAsync(wait.Token))?.Trim();
                }
                if (request == "levels")
                {
                    // The meters start from now: drop the loudest peak since anyone last looked (it can be minutes old
                    // and made the Audio page's meters jump to full on opening).
                    _levels();
                    var line = new StringBuilder();
                    while (!_cts.IsCancellationRequested && server.IsConnected)
                    {
                        line.Clear();
                        foreach (var (id, db) in _levels())
                            line.Append(CultureInfo.InvariantCulture, $"{id}:{db:F1}|");
                        if (line.Length > 0)
                            line.Length--;
                        await writer.WriteLineAsync(line);
                        await Task.Delay(LevelInterval, _cts.Token);
                    }
                }
                else if (request == "preview-card" && _previewCard != null)
                {
                    // The shared texture's line 4 times a second: the pictures themselves stay on the card. A client that
                    // went away fails a write, which ends this loop and the feed's drawing.
                    using var feed = _previewCard();
                    while (!_cts.IsCancellationRequested && server.IsConnected)
                    {
                        await writer.WriteLineAsync(feed.Line());
                        await Task.Delay(CardLookInterval, _cts.Token);
                    }
                }
                else if (request == "preview" && _preview != null)
                {
                    // Raw bytes, no text: a picture is 0.9 MB, 30 times a second. A client that went away fails a write,
                    // which ends this loop and the feed's drawing.
                    using var feed = _preview();
                    var head = new byte[PreviewWire.HeadSize];
                    int quiet = 0;
                    while (!_cts.IsCancellationRequested && server.IsConnected)
                    {
                        var frame = feed.Next(out bool none);
                        if (frame != null || none || ++quiet >= PreviewQuietTurns)
                        {
                            quiet = 0;
                            PreviewWire.WriteHead(head, frame?.Width ?? (none ? PreviewWire.None : PreviewWire.Same), frame?.Height ?? 0);
                            await server.WriteAsync(head, _cts.Token);
                            if (frame != null)
                                await server.WriteAsync(frame.Bgra.AsMemory(0, frame.Width * frame.Height * 4), _cts.Token);
                        }
                        await Task.Delay(PreviewInterval, _cts.Token);
                    }
                }
                else if (request != null)
                {
                    if (_onRequest != null && GetNamedPipeClientProcessId(server.SafePipeHandle, out uint client))
                        _onRequest(request, (int)client);
                    await writer.WriteLineAsync(_handle(request));
                }
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException)
            {
                // Client went away or the engine is closing.
            }
        }
    }

    public void Dispose() => _cts.Cancel();
}

/// <summary>Live audio levels from the engine for the settings window's meters (one background reader).</summary>
public sealed class LevelStream : IDisposable
{
    readonly CancellationTokenSource _cts = new();
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, double> _levels = new();

    public LevelStream() : this(connect: true)
    {
    }

    /// <param name="connect">False: no engine, the levels come from <see cref="Push"/> (tests).</param>
    internal LevelStream(bool connect)
    {
        if (connect)
            new Thread(Run) { IsBackground = true, Name = "Kairos levels" }.Start();
    }

    /// <summary>A source's level (a row's id, or "system" and "mic" in the together layout); silent until it sends one.</summary>
    public double Level(string id) => _levels.TryGetValue(id, out double db) ? db : Engine.LevelMeter.Silent;

    /// <summary>One line of the engine's levels: "id:dB" pairs between "|" (an id may hold a colon or a space: the last colon splits).</summary>
    public static List<(string Id, double Db)> Parse(string line)
    {
        var levels = new List<(string, double)>();
        foreach (string pair in line.Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            int colon = pair.LastIndexOf(':');
            if (colon > 0 && double.TryParse(pair.AsSpan(colon + 1), System.Globalization.CultureInfo.InvariantCulture, out double db))
                levels.Add((pair[..colon], db));
        }
        return levels;
    }

    /// <summary>A level changed (raised on the reading thread; the same level again raises nothing).</summary>
    public event Action? Changed;

    internal void Push(IReadOnlyList<(string Id, double Db)> levels)
    {
        bool changed = false;
        foreach (var (id, db) in levels)
            if (!_levels.TryGetValue(id, out double old) || old != db)
            {
                _levels[id] = db;
                changed = true;
            }
        if (changed)
        {
            Interlocked.MemoryBarrier(); // the new level is seen before a meter's "resting" is read
            Changed?.Invoke();
        }
    }

    void Run()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", Ipc.PipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
                client.Connect(1000);
                using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                using var reader = new StreamReader(client, Encoding.UTF8, leaveOpen: true);
                writer.WriteLine("levels");
                while (!_cts.IsCancellationRequested && reader.ReadLine() is { } line)
                    Push(Parse(line));
            }
            catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
            {
            }
            Push(_levels.Keys.Select(id => (id, Engine.LevelMeter.Silent)).ToList());
            _cts.Token.WaitHandle.WaitOne(1000);
        }
    }

    public void Dispose() => _cts.Cancel();
}

/// <summary>
/// The Status page's live preview on the pipe: an 8-byte head (width and height, little-endian) and, for a picture,
/// its BGRA bytes. Width <see cref="None"/>: no picture now (nothing records, the picture is let go); <see cref="Same"/>:
/// nothing new (written now and then so a client that went away fails a write). Never stored or logged.
/// </summary>
public static class PreviewWire
{
    /// <summary>The preview's box: the canvas fitted in it.</summary>
    public const int MaxWidth = 640, MaxHeight = 360;
    public const int HeadSize = 8, None = 0, Same = -1;
    /// <summary>The shared texture's line when the card will not share it (<see cref="ICardPreviewFeed"/>).</summary>
    public const string RefusedLine = "refused";

    /// <summary>The canvas's shape fitted in a box, 640 x 360 unless said (a tall 1080 x 1920 canvas: 202 x 360).</summary>
    public static (int Width, int Height) Size(int canvasWidth, int canvasHeight, int maxWidth = MaxWidth, int maxHeight = MaxHeight)
    {
        if (canvasWidth <= 0 || canvasHeight <= 0)
            return (0, 0);
        double scale = Math.Min((double)maxWidth / canvasWidth, (double)maxHeight / canvasHeight);
        return (Math.Clamp((int)Math.Round(canvasWidth * scale), 1, maxWidth), Math.Clamp((int)Math.Round(canvasHeight * scale), 1, maxHeight));
    }

    /// <summary>"width height handle" read back; null for "" (no picture now) or a broken line.</summary>
    public static (int Width, int Height, uint Handle)? ParseCard(string line)
    {
        var parts = line.Split(' ');
        return parts.Length == 3 && int.TryParse(parts[0], CultureInfo.InvariantCulture, out int w) && int.TryParse(parts[1], CultureInfo.InvariantCulture, out int h)
            && uint.TryParse(parts[2], CultureInfo.InvariantCulture, out uint handle) && w > 0 && h > 0 && handle != 0 ? (w, h, handle) : null;
    }

    public static void WriteHead(Span<byte> head, int width, int height)
    {
        BinaryPrimitives.WriteInt32LittleEndian(head, width);
        BinaryPrimitives.WriteInt32LittleEndian(head[4..], height);
    }

    /// <summary>A head read back: a picture's size, or <see cref="None"/> / <see cref="Same"/> as its width; null when it is broken.</summary>
    public static (int Width, int Height)? ReadHead(ReadOnlySpan<byte> head)
    {
        int width = BinaryPrimitives.ReadInt32LittleEndian(head), height = BinaryPrimitives.ReadInt32LittleEndian(head[4..]);
        if (width is None or Same)
            return (width, 0);
        return width > 0 && height > 0 && width <= MaxWidth && height <= MaxHeight ? (width, height) : null;
    }
}

/// <summary>One Status page's live preview, the engine's side: what to send each turn.</summary>
public interface IPreviewFeed : IDisposable
{
    /// <summary>
    /// The newest picture (its bytes stay the feed's until the next call); null with <paramref name="none"/> when there is
    /// no picture now (told once); null alone: nothing new.
    /// </summary>
    ScreenshotFrame? Next(out bool none);
}

/// <summary>
/// The Status page's live picture shared on the card, the engine's side: its line, "width height handle" for the texture
/// to open (<see cref="PreviewWire.ParseCard"/>), "" while there is none, or <see cref="PreviewWire.RefusedLine"/>.
/// </summary>
public interface ICardPreviewFeed : IDisposable
{
    string Line();
}

/// <summary>The shared texture's lines for the Status page (one background reader, opened only while that page is looked at).</summary>
public sealed class CardPreviewStream : IDisposable
{
    readonly CancellationTokenSource _cts = new();

    /// <summary>The texture to open now, or null for none (raised on a pool thread, 4 times a second).</summary>
    public event Action<(int Width, int Height, uint Handle)?>? Changed;

    /// <summary>The card will not share the picture (raised on a pool thread).</summary>
    public event Action? Refused;

    public CardPreviewStream(string? pipeName = null) =>
        _ = Ipc.Follow(pipeName ?? Ipc.PipeName, "preview-card", async (client, stop) =>
        {
            using var reader = new StreamReader(client, Encoding.UTF8, leaveOpen: true);
            while (await reader.ReadLineAsync(stop) is { } line)
            {
                if (line == PreviewWire.RefusedLine)
                    Refused?.Invoke();
                else
                    Changed?.Invoke(PreviewWire.ParseCard(line)); // the same line again changes nothing on the page
            }
        }, () => Changed?.Invoke(null), _cts.Token);

    /// <summary>Ends the stream at once: the engine's drawing ends with the connection.</summary>
    public void Dispose() => _cts.Cancel();
}

/// <summary>The engine's live preview for the Status page (one background reader, opened only while that page is looked at).</summary>
public sealed class PreviewStream : IDisposable
{
    readonly CancellationTokenSource _cts = new();

    /// <summary>A new picture, or null when there is none now (raised on a pool thread; its bytes are read over after the call).</summary>
    public event Action<ScreenshotFrame?>? Changed;

    public PreviewStream(string? pipeName = null) =>
        _ = Ipc.Follow(pipeName ?? Ipc.PipeName, "preview", async (client, stop) =>
        {
            var head = new byte[PreviewWire.HeadSize];
            var picture = new byte[PreviewWire.MaxWidth * PreviewWire.MaxHeight * 4]; // one buffer, read into again each time
            while (true)
            {
                await client.ReadExactlyAsync(head, stop);
                if (PreviewWire.ReadHead(head) is not { } size)
                    return; // broken: connect again
                if (size.Width == PreviewWire.Same)
                    continue;
                if (size.Width == PreviewWire.None)
                {
                    Changed?.Invoke(null);
                    continue;
                }
                await client.ReadExactlyAsync(picture.AsMemory(0, size.Width * size.Height * 4), stop);
                Changed?.Invoke(new ScreenshotFrame(picture, size.Width, size.Height));
            }
        }, () => Changed?.Invoke(null), _cts.Token);

    /// <summary>Ends the stream at once: the engine's loop, and its grabs, end with the connection.</summary>
    public void Dispose() => _cts.Cancel();
}

public static class PipeClient
{
    /// <summary>Sends one command to the running engine. Null if it is not running or did not answer.</summary>
    public static string? Send(string command, int timeoutMs = 3000, string? pipeName = null)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName ?? Ipc.PipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            client.Connect(timeoutMs);
            using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(client, Encoding.UTF8, leaveOpen: true);
            writer.WriteLine(command);
            // "apply" rebuilds the pipeline, so allow it more time than the connect.
            return reader.ReadLineAsync().WaitAsync(TimeSpan.FromMilliseconds(timeoutMs * 5)).GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// <see cref="Send"/> without holding a thread while the engine answers (overlapped pipe I/O): the settings window
    /// asks for the status twice a second, and a thread blocked on each answer cost about 7 ms of CPU every time.
    /// </summary>
    public static async Task<string?> SendAsync(string command, int timeoutMs = 3000, string? pipeName = null)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(timeoutMs * 5));
            await using var client = new NamedPipeClientStream(".", pipeName ?? Ipc.PipeName, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await client.ConnectAsync(timeoutMs, cts.Token).ConfigureAwait(false);
            await using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(client, Encoding.UTF8, leaveOpen: true);
            await writer.WriteLineAsync(command.AsMemory(), cts.Token).ConfigureAwait(false);
            return await reader.ReadLineAsync(cts.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            return null;
        }
    }
}
