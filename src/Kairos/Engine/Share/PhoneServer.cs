using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Kairos.Engine.Share;

/// <summary>What the address choice needs to know about a network adapter.</summary>
public sealed record NetworkFacts(string Name, bool Up, IPAddress? Address, bool HasGateway);

/// <summary>What the phone did with the files (<see cref="PhoneServer.Seen"/>).</summary>
public enum PhoneStep { Opened, Saving, Saved }

/// <summary>A file for the phone (a video, or a .png/.jpg picture) and the name it is saved under, without its extension.</summary>
public sealed record PhoneFile(string Path, string Name);

/// <summary>
/// Hands clips and pictures to a phone on the same network: a page with each one and its save button (and Save all for
/// several), at an address with a long random token, for as long as its card is open and at most <c>life</c> (a download under
/// way finishes). Only those files can be reached, each by its number, only by the first device that opens it, and only until
/// every one has been saved once. Nothing about it (the address, the token, the device) is ever logged.
/// </summary>
public sealed class PhoneServer : IDisposable
{
    readonly TcpListener _listener;
    readonly PhoneFile[] _files;
    readonly long[] _sizes, _at;
    readonly int[] _saved;
    readonly string _token, _title, _saveWord, _saveAllWord;
    readonly CancellationTokenSource _stop = new();
    readonly SemaphoreSlim _room = new(8);
    readonly object _deviceLock = new();
    IPAddress? _device;
    int _turnedAway, _savedCount;

    /// <summary>What the phone opens.</summary>
    public string Url { get; }

    /// <summary>How many of the files the phone has saved whole.</summary>
    public int SavedCount => Volatile.Read(ref _savedCount);

    /// <summary>
    /// What the phone did: opened the page, is saving (with the share of all the files sent, at each whole percent, and once
    /// more as each one is saved), saved every file whole (the code then takes no one else). Raised on pool threads.
    /// </summary>
    public event Action<PhoneStep, double>? Seen;

    PhoneServer(IPAddress address, IReadOnlyList<PhoneFile> files, string title, string saveWord, string saveAllWord, TimeSpan life)
    {
        _files = [.. files];
        _sizes = [.. _files.Select(f => SizeOf(f.Path))];
        _at = new long[_files.Length];
        _saved = new int[_files.Length];
        _title = title;
        _saveWord = saveWord;
        _saveAllWord = saveAllWord;
        _token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        _listener = new TcpListener(address, 0); // TcpListener needs no administrator, unlike HttpListener
        _listener.Start();
        Url = $"http://{address}:{((IPEndPoint)_listener.LocalEndpoint).Port}/{_token}";
        _ = AcceptAll();
        Task.Delay(life, _stop.Token).ContinueWith(_ => _listener.Stop(), TaskContinuationOptions.OnlyOnRanToCompletion);
    }

    /// <summary>Starts it on this PC's address on the home network; null when it has none.</summary>
    public static PhoneServer? Start(IReadOnlyList<PhoneFile> files, string title, string saveWord, string saveAllWord, TimeSpan life)
    {
        var address = PickAddress(Adapters());
        return address == null ? null : StartOn(address, files, title, saveWord, saveAllWord, life);
    }

    internal static PhoneServer StartOn(IPAddress address, IReadOnlyList<PhoneFile> files, string title, string saveWord, string saveAllWord, TimeSpan life) =>
        new(address, files, title, saveWord, saveAllWord, life);

    static long SizeOf(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return 0; // gone: the phone gets a 404 for it
        }
    }

    static bool IsPicture(string path) => Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg";

    /// <summary>File <paramref name="i"/>'s name in the address: its number and its kind ("0.mp4", "1.png", "2.jpg").</summary>
    string Part(int i) => i + Path.GetExtension(_files[i].Path).ToLowerInvariant() switch { ".png" => ".png", ".jpg" or ".jpeg" => ".jpg", _ => ".mp4" };

    static string TypeOf(string part) => Path.GetExtension(part) switch { ".png" => "image/png", ".jpg" => "image/jpeg", _ => "video/mp4" };

    static IEnumerable<NetworkFacts> Adapters() => NetworkInterface.GetAllNetworkInterfaces().SelectMany(n =>
    {
        var properties = n.GetIPProperties();
        bool up = n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback;
        bool gateway = properties.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
        return properties.UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
            .Select(a => new NetworkFacts(n.Name + " " + n.Description, up, a.Address, gateway));
    });

    static readonly string[] NotHome = ["hyper-v", "vethernet", "docker", "wsl", "vmware", "virtualbox", "virtual", "vpn", "tap", "tun", "wireguard", "tailscale", "zerotier", "hamachi", "npcap", "bluetooth", "loopback"];

    /// <summary>The real Wi-Fi or Ethernet address: a private one on an adapter that is up and not virtual, one with a way out first.</summary>
    internal static IPAddress? PickAddress(IEnumerable<NetworkFacts> adapters) => adapters
        .Where(a => a.Up && a.Address != null && IsPrivate(a.Address) && !NotHome.Any(w => a.Name.Contains(w, StringComparison.OrdinalIgnoreCase)))
        .OrderByDescending(a => a.HasGateway)
        .Select(a => a.Address)
        .FirstOrDefault();

    static bool IsPrivate(IPAddress address)
    {
        byte[] b = address.GetAddressBytes();
        return b.Length == 4 && (b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and < 32) || (b[0] == 192 && b[1] == 168));
    }

    /// <summary>A Range header as the bytes to send; null when there is none or it cannot be met.</summary>
    internal static (long From, long To)? ParseRange(string? header, long size)
    {
        if (header == null || !header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) || header.Contains(','))
            return null;
        var parts = header[6..].Trim().Split('-');
        if (parts.Length != 2 || size <= 0)
            return null;
        if (parts[0].Length == 0)
            return long.TryParse(parts[1], out long last) && last > 0 ? (Math.Max(0, size - last), size - 1) : null;
        if (!long.TryParse(parts[0], out long from) || from < 0 || from >= size)
            return null;
        if (parts[1].Length == 0)
            return (from, size - 1);
        return long.TryParse(parts[1], out long to) && to >= from ? (from, Math.Min(to, size - 1)) : null;
    }

    async Task AcceptAll()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                if (!await _room.WaitAsync(0))
                {
                    client.Dispose(); // busy: a phone asks again
                    continue;
                }
                _ = Task.Run(async () =>
                {
                    try
                    {
                        using (client)
                            await Serve(client.GetStream(), (client.Client.RemoteEndPoint as IPEndPoint)?.Address);
                    }
                    catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
                    {
                        // The phone went away.
                    }
                    finally
                    {
                        _room.Release();
                    }
                });
            }
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
        {
            // Closed, or its time is up.
        }
    }

    /// <summary>The first device that opens the code is the one it is for; any other is turned away (true: this one may in).</summary>
    internal bool Admit(IPAddress remote)
    {
        lock (_deviceLock)
        {
            _device ??= remote;
            return _device.Equals(remote);
        }
    }

    static bool EndsBlank(StringBuilder s) => s.Length >= 4 && s[^4] == '\r' && s[^3] == '\n' && s[^2] == '\r' && s[^1] == '\n';

    async Task Serve(NetworkStream stream, IPAddress? remote)
    {
        using var reading = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        reading.CancelAfter(TimeSpan.FromSeconds(10));
        var head = new StringBuilder();
        var one = new byte[1];
        while (head.Length < 8192 && !EndsBlank(head))
        {
            if (await stream.ReadAsync(one, reading.Token) == 0)
                return;
            head.Append((char)one[0]);
        }
        var lines = head.ToString().Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length < 2 || first[0] is not ("GET" or "HEAD"))
        {
            await Plain(stream, "405 Method Not Allowed");
            return;
        }
        string path = first[1], query = "";
        int mark = path.IndexOf('?');
        if (mark >= 0)
            (path, query) = (path[..mark], path[(mark + 1)..]);
        string folder = "/" + _token + "/";
        bool page = path == "/" + _token;
        string asked = path.StartsWith(folder, StringComparison.Ordinal) ? path[folder.Length..] : "";
        int file = Enumerable.Range(0, _files.Length).FirstOrDefault(i => asked == Part(i), -1);
        if ((page || file >= 0) && (remote == null || !Admit(remote)))
        {
            if (Interlocked.Exchange(ref _turnedAway, 1) == 0)
                ObsLog.Info("phone: another device was turned away");
            (page, file) = (false, -1);
        }
        if (page)
            await Page(stream, first[0] == "HEAD");
        else if (file >= 0)
            await Send(stream, file, first[0] == "HEAD", lines.FirstOrDefault(l => l.StartsWith("Range:", StringComparison.OrdinalIgnoreCase))?[6..].Trim(), query == "save=1");
        else
            await Plain(stream, "404 Not Found");
    }

    /// <summary>Said by the page and the clip: the address goes nowhere else, and the browser takes each as what it says it is.</summary>
    const string PrivacyHeaders = "Referrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\n";

    static async Task Plain(NetworkStream stream, string status) =>
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));

    /// <summary>
    /// One file: it, its name and its save button. Several: Save all, then the files as tiles (a video plays in its tile),
    /// each with its own save; Save all presses each in turn, a moment apart (a phone takes one download at a time).
    /// </summary>
    async Task Page(NetworkStream stream, bool headOnly)
    {
        string title = WebUtility.HtmlEncode(_title), save = WebUtility.HtmlEncode(_saveWord), all = WebUtility.HtmlEncode(_saveAllWord);
        bool many = _files.Length > 1;
        // #t=0.1: an iPhone shows a video's first picture in its tile only when told where to start
        string Media(int i) => IsPicture(_files[i].Path) ? $"<img src=\"/{_token}/{Part(i)}\" alt=\"\">"
            : $"<video src=\"/{_token}/{Part(i)}{(many ? "#t=0.1" : "")}\" controls playsinline preload=\"metadata\"></video>";
        string Save(int i) => $"<a class=\"s\" href=\"/{_token}/{Part(i)}?save=1\" download>{save}</a>";
        string content = many
            ? $$$"""
              <h1>{{{title}}}</h1><a id="all" href="#">{{{all}}}</a><div class="g">{{{string.Concat(Enumerable.Range(0, _files.Length).Select(i => $"<figure>{Media(i)}{Save(i)}</figure>"))}}}</div>
              <script>var l=document.querySelectorAll('a.s');l.forEach(function(a){a.addEventListener('click',function(){a.className='s d'})});
              document.getElementById('all').onclick=function(e){e.preventDefault();var i=0;(function n(){if(i<l.length){l[i++].click();setTimeout(n,1500)}})()};</script>
              """
            : $"{Media(0)}<h1>{title}</h1>{Save(0)}";
        byte[] body = Encoding.UTF8.GetBytes($$"""
            <!doctype html><html dir="auto"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <title>{{title}}</title><style>body{margin:0;background:#1a1514;color:#f3ecea;font:16px system-ui;text-align:center}
            video,img{display:block;width:100%;max-height:75vh;object-fit:contain;background:#000}h1{font-size:16px;font-weight:600;margin:14px 16px}
            a{display:inline-block;margin:6px;padding:12px 28px;border-radius:10px;background:#f48ba4;color:#221c1b;text-decoration:none;font-weight:600}
            #all{padding:14px 40px;margin:0 0 16px}.g{display:grid;grid-template-columns:repeat(auto-fill,minmax(150px,1fr));gap:12px;padding:0 12px 24px}
            figure{margin:0;background:#2a2321;border-radius:12px;overflow:hidden}.g video,.g img{aspect-ratio:16/9;object-fit:cover;max-height:none}
            .g a{display:block;margin:8px;padding:10px}a.d{opacity:.5}</style></head>
            <body>{{content}}</body></html>
            """);
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\n{PrivacyHeaders}Connection: close\r\n\r\n"));
        if (headOnly)
            return;
        await stream.WriteAsync(body);
        Seen?.Invoke(PhoneStep.Opened, 0);
    }

    /// <summary>The share of all the files the phone's saves have reached.</summary>
    double SavedShare()
    {
        long total = _sizes.Sum();
        return total <= 0 ? 1 : Math.Min(1, (double)_at.Sum() / total);
    }

    async Task Send(NetworkStream stream, int index, bool headOnly, string? rangeHeader, bool save)
    {
        using var file = new FileStream(_files[index].Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, useAsync: true);
        long size = _sizes[index] = file.Length;
        var range = ParseRange(rangeHeader, size);
        if (rangeHeader != null && range == null)
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */{size}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
            return;
        }
        var (from, to) = range ?? (0, size - 1);
        long length = to - from + 1;
        string part = Part(index), kind = Path.GetExtension(part);
        string disposition = save ? $"Content-Disposition: attachment; filename=\"kairos-{part}\"; filename*=UTF-8''{Uri.EscapeDataString(_files[index].Name)}{kind}\r\n" : "";
        string status = range == null ? "200 OK" : "206 Partial Content";
        string contentRange = range == null ? "" : $"Content-Range: bytes {from}-{to}/{size}\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: {TypeOf(part)}\r\nAccept-Ranges: bytes\r\n{contentRange}{disposition}Content-Length: {length}\r\nCache-Control: no-store\r\n{PrivacyHeaders}Connection: close\r\n\r\n"));
        if (headOnly || length <= 0)
            return;
        file.Position = from;
        var buffer = new byte[1 << 16];
        long left = length;
        int percent = -1;
        while (left > 0)
        {
            int read = await file.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), _stop.Token);
            if (read == 0)
                return;
            await stream.WriteAsync(buffer.AsMemory(0, read), _stop.Token);
            left -= read;
            if (!save)
                continue;
            _at[index] = to + 1 - left;
            double share = SavedShare();
            if ((int)(share * 100) != percent)
            {
                percent = (int)(share * 100);
                Seen?.Invoke(PhoneStep.Saving, share);
            }
        }
        if (!save || from != 0 || to != size - 1)
            return;
        // Every file saved once, from its first byte to its last: the code has done its job and takes no one else.
        if (Interlocked.Exchange(ref _saved[index], 1) == 0 && Interlocked.Increment(ref _savedCount) == _files.Length)
        {
            _listener.Stop();
            Seen?.Invoke(PhoneStep.Saved, 1);
        }
        else
            Seen?.Invoke(PhoneStep.Saving, SavedShare()); // "saved 2 of 5"
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
    }
}
