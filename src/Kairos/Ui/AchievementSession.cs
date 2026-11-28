using System.Diagnostics;
using System.Text;
using Kairos.Engine.Trophies;

namespace Kairos.Ui;

/// <summary>An achievement helper as the session drives it (a process; a fake in the tests).</summary>
public interface IHelperProcess : IDisposable
{
    void Send(string line);
}

/// <summary>
/// The settings window's connection to one game's achievements: the helper process (<see cref="AchievementHelper"/>)
/// for the picked game, its lines on the window's thread, and the changes sent to it in order once it is ready. While
/// it runs Steam shows the user playing that game, so it is let go after <see cref="IdleSeconds"/> without a change (the
/// next change connects again) and whenever the window stops it.
/// </summary>
public sealed class AchievementSession : IDisposable
{
    public const int IdleSeconds = 60;
    /// <summary>The error the window hears when the helper ended by itself.</summary>
    public const string Ended = "ended";

    readonly Action<Action> _post;
    readonly Func<uint, Action<string?>, IHelperProcess> _start;
    readonly Func<DateTime> _now;
    IHelperProcess? _helper;
    bool _ready;
    readonly List<string> _waiting = [];
    int _lastId, _generation;
    DateTime _lastChange;

    /// <param name="post">Runs an action on the window's thread.</param>
    /// <param name="start">Tests: starts a helper for a game, its lines (null: it ended) to the given action.</param>
    /// <param name="now">Tests: the clock.</param>
    public AchievementSession(Action<Action> post, Func<uint, Action<string?>, IHelperProcess>? start = null, Func<DateTime>? now = null)
    {
        _post = post;
        _start = start ?? ((app, line) => new HelperProcess(app, line));
        _now = now ?? (() => DateTime.UtcNow);
    }

    /// <summary>The game open (0: none).</summary>
    public uint App { get; private set; }
    public bool Connected => _helper != null;

    /// <summary>Each line of the helper, on the window's thread.</summary>
    public event Action<AchievementLine>? Received;

    /// <summary>Lets go of any other game and connects to <paramref name="app"/>.</summary>
    public void Open(uint app)
    {
        Stop();
        App = app;
        Connect();
    }

    void Connect()
    {
        int generation = ++_generation;
        _ready = false;
        _lastChange = _now();
        _helper = _start(App, text => _post(() => OnLine(generation, text)));
    }

    void OnLine(int generation, string? text)
    {
        if (generation != _generation)
            return; // a helper let go: what it still wrote is not this game's (or is old)
        if (text == null)
        {
            LetGo();
            Received?.Invoke(new AchievementLine { Error = Ended });
            return;
        }
        if (AchievementLine.Parse(text) is not { } line)
            return;
        if (line.Ready != null && !_ready)
        {
            _ready = true;
            foreach (string command in _waiting)
                _helper?.Send(command);
            _waiting.Clear();
        }
        Received?.Invoke(line);
    }

    /// <summary>One achievement (or, <paramref name="api"/> null, every one) on or off; connects again first when let go. The command's id.</summary>
    public int Send(bool on, string? api)
    {
        if (App == 0)
            throw new InvalidOperationException("no game is open");
        string command = new AchievementCommand(++_lastId, on, api).ToJson();
        _lastChange = _now();
        if (_helper == null)
            Connect();
        if (_ready)
            _helper!.Send(command);
        else
            _waiting.Add(command);
        return _lastId;
    }

    /// <summary>The window's timer: a minute without a change lets the helper go (Steam stops showing the game played).</summary>
    public void Tick()
    {
        if (_helper != null && _ready && _waiting.Count == 0 && _now() - _lastChange >= TimeSpan.FromSeconds(IdleSeconds))
            LetGo();
    }

    void LetGo()
    {
        _generation++;
        _helper?.Dispose();
        _helper = null;
        _ready = false;
        _waiting.Clear();
    }

    /// <summary>No game any more (another page, the window closing).</summary>
    public void Stop()
    {
        LetGo();
        App = 0;
    }

    public void Dispose() => Stop();

    /// <summary>
    /// <c>Kairos.exe --achievements &lt;app&gt; &lt;this pid&gt;</c>, hidden and below normal; let go by closing its input
    /// (it then lets go of Steam itself), killed if it is still there a second later.
    /// </summary>
    sealed class HelperProcess : IHelperProcess
    {
        readonly Process _process;

        public HelperProcess(uint app, Action<string?> line)
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!, $"--achievements {app} {Environment.ProcessId}")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = Encoding.UTF8,
            };
            _process = new Process { StartInfo = start };
            _process.OutputDataReceived += (_, e) => line(e.Data);
            _process.Start();
            try
            {
                _process.PriorityClass = ProcessPriorityClass.BelowNormal;
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }
            _process.BeginOutputReadLine();
        }

        public void Send(string line)
        {
            try
            {
                _process.StandardInput.WriteLine(line);
                _process.StandardInput.Flush();
            }
            catch (Exception e) when (e is IOException or InvalidOperationException)
            {
                // it ended: its end line tells the window
            }
        }

        public void Dispose()
        {
            var process = _process;
            Task.Run(() =>
            {
                try
                {
                    process.StandardInput.Close();
                    if (!process.WaitForExit(1000))
                        process.Kill();
                }
                catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                }
                process.Dispose();
            });
        }
    }
}
