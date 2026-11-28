using System.ComponentModel;
using System.Windows.Input;
using Kairos.App;
using Kairos.Engine.Share;

namespace Kairos.Ui;

/// <summary>The site accounts in Kairos's own browser profile: what is signed in, signing in, signing out.</summary>
public interface IAccountsHost
{
    /// <summary>The Edge WebView2 runtime is on this PC (always on Windows 11).</summary>
    bool Available { get; }
    Task<IReadOnlyDictionary<SharePlatform, bool>> SignedIn();
    /// <summary>Shows the site's sign-in page; true once signed in, false when the window was closed first.</summary>
    Task<bool> SignIn(SharePlatform platform);
    Task SignOut(SharePlatform platform);
    Task SignOutAll();
    /// <summary>What the last check found (null before the first one): shown at once while the page checks again.</summary>
    IReadOnlyDictionary<SharePlatform, bool>? LastKnown();
    void Remember(IReadOnlyDictionary<SharePlatform, bool> state);
    /// <summary>The site asked to sign in again during a post (this session) though its sign-in is still kept.</summary>
    bool AskedToSignInAgain(SharePlatform platform) => false;
}

/// <summary>One site on the Connections page.</summary>
public sealed class AccountRow(SharePlatform platform, ICommand action) : INotifyPropertyChanged
{
    bool? _connected;
    bool _busy;
    bool _expired;

    public SharePlatform Platform { get; } = platform;
    public string Name => ShareViewModel.PlatformName(Platform);
    public string Logo => $"pack://application:,,,/Kairos;component/Ui/Assets/{Platform.ToString().ToLowerInvariant()}.png";
    public ICommand ActionCommand { get; } = action;

    /// <summary>Null while not known yet.</summary>
    public bool? Connected
    {
        get => _connected;
        set { _connected = value; Changed(); }
    }

    public bool IsBusy
    {
        get => _busy;
        set { _busy = value; Changed(); }
    }

    /// <summary>Its sign-in is kept, but the site asked to sign in again during a post: it is offered again.</summary>
    public bool Expired
    {
        get => _expired;
        set { _expired = value; Changed(); }
    }

    public bool IsConnected => _connected == true && !_expired;
    /// <summary>Known to be signed out, or asked to sign in again (while not known yet, neither sign in nor sign out is offered).</summary>
    public bool ShowSignIn => _connected == false || _expired;
    public string StatusText => _busy ? Text.Get("accounts.working") : _expired ? Text.Get("accounts.signInAgain")
        : _connected switch { true => Text.Get("accounts.connected"), false => Text.Get("accounts.notConnected"), null => Text.Get("accounts.checking") };
    public string ActionText => Text.Get(IsConnected ? "accounts.signOut" : "accounts.signIn");

    public event PropertyChangedEventHandler? PropertyChanged;
    void Changed() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}

/// <summary>The Connections page: X, TikTok and Instagram, each connected or not, with sign in / sign out.</summary>
public sealed class ConnectionsViewModel : INotifyPropertyChanged
{
    readonly IAccountsHost _host;
    bool _busy;

    public ConnectionsViewModel(IAccountsHost host)
    {
        _host = host;
        Accounts = SiteAccounts.Sites.Select(p => new AccountRow(p, new RelayCommand(_ => _ = Toggle(p), _ => CanAct(p)))).ToList();
        // A kept sign-in the site asked to renew is still one to remove.
        SignOutAllCommand = new RelayCommand(_ => _ = SignOutAll(), _ => !_busy && Accounts.Any(a => a.Connected == true));
        // Checking takes about half a second (it starts Kairos's browser): meanwhile show what the last check found.
        if (_host.Available && _host.LastKnown() is { } known)
            Show(known);
    }

    public IReadOnlyList<AccountRow> Accounts { get; }
    public ICommand SignOutAllCommand { get; }
    public bool Available => _host.Available;
    public string UnavailableText => Text.Get("accounts.unavailable");

    public event PropertyChangedEventHandler? PropertyChanged;

    AccountRow Row(SharePlatform p) => Accounts.Single(a => a.Platform == p);

    bool CanAct(SharePlatform p) => !_busy && Row(p).Connected != null;

    /// <summary>Reads each site's sign-in from the profile.</summary>
    public async Task Refresh()
    {
        if (!_host.Available)
            return;
        IReadOnlyDictionary<SharePlatform, bool> state;
        try
        {
            state = await _host.SignedIn();
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException or IOException)
        {
            Engine.ObsLog.Warn("accounts: " + e.Message);
            return; // the rows keep what they showed
        }
        Show(state);
        _host.Remember(state);
        Settled();
    }

    /// <summary>Each row as <paramref name="state"/> has it; a kept sign-in the site asked to renew is offered again.</summary>
    void Show(IReadOnlyDictionary<SharePlatform, bool> state)
    {
        foreach (var row in Accounts)
        {
            row.Connected = state.TryGetValue(row.Platform, out bool on) && on;
            row.Expired = on && _host.AskedToSignInAgain(row.Platform);
        }
    }

    async Task Toggle(SharePlatform p)
    {
        var row = Row(p);
        _busy = true;
        row.IsBusy = true;
        Settled();
        try
        {
            if (row.IsConnected)
                await _host.SignOut(p);
            else
                await _host.SignIn(p);
        }
        finally
        {
            row.IsBusy = false;
            _busy = false;
        }
        await Refresh();
    }

    async Task SignOutAll()
    {
        _busy = true;
        foreach (var row in Accounts)
            row.IsBusy = row.Connected == true;
        Settled();
        try
        {
            await _host.SignOutAll();
        }
        finally
        {
            foreach (var row in Accounts)
                row.IsBusy = false;
            _busy = false;
        }
        await Refresh();
    }

    /// <summary>Buttons re-check whether they can act (after work that did not come from a click).</summary>
    void Settled()
    {
        CommandManager.InvalidateRequerySuggested();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
}
