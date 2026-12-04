using Kairos.App;
using Kairos.Engine;

namespace Kairos.Tests;

/// <summary>The installed Kairos (Velopack's folder): what is inside it, which processes are its own, where clips may go.</summary>
public static class InstallPathsTests
{
    [Test]
    public static void A_folder_inside_the_install_is_inside()
    {
        const string root = @"C:\U\AppData\Local\Kairos";
        Assert.True(InstallPaths.IsInside(root, @"C:\U\AppData\Local\Kairos\clips"), "a folder in it");
        Assert.True(InstallPaths.IsInside(root, @"c:\u\appdata\local\KAIROS\"), "the folder itself, any case, trailing slash");
        Assert.True(!InstallPaths.IsInside(root, @"C:\U\AppData\Local\KairosOther\clips"), "a folder that only starts the same");
        Assert.True(!InstallPaths.IsInside(root, @"D:\Clips"), "elsewhere");
    }

    /// <summary>
    /// A downloaded update never goes in because some Kairos started (the settings window, auto captions, a Start menu
    /// click): Velopack would stop the engine in the middle of a recording. The engine alone decides when it goes in.
    /// </summary>
    [Test]
    public static void Starting_Kairos_never_puts_a_downloaded_update_in()
    {
        var hooks = InstallPaths.VelopackHooks();
        var autoApply = typeof(Velopack.VelopackApp).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .Single(f => f.FieldType == typeof(bool) && f.Name.Contains("autoApply", StringComparison.OrdinalIgnoreCase));
        Assert.True(!(bool)autoApply.GetValue(hooks)!, "Velopack's apply-on-start is off");
    }

    /// <summary>The folder Setup replaces whole and an uninstall removes whole is always Kairos's own (a script check: Inno runs it).</summary>
    [Test]
    public static void The_wizard_installs_only_into_a_folder_of_Kairos_own()
    {
        string script = File.ReadAllText(Path.Combine(TestKit.Repo, "installer", "Kairos.iss"));
        string Body(string name)
        {
            int start = script.IndexOf(name, StringComparison.Ordinal);
            return start < 0 ? "" : script[start..script.IndexOf("\nend;", start, StringComparison.Ordinal)];
        }
        Assert.True(Body("function IsKairosInstall(").Contains(@"'current\Kairos.exe'", StringComparison.Ordinal),
            "another Velopack app's folder is not Kairos's (Setup would replace it whole)");
        string next = Body("function NextButtonClick(");
        Assert.True(next.Contains("AddBackslash(Dir) + '{#PackId}'", StringComparison.Ordinal), "a general folder (D:\\Games) gets a Kairos folder in it: an uninstall takes only that");
        Assert.True(next.Contains("IsKairosInstall(DefaultDir(''))", StringComparison.Ordinal), "over an install its folder stays: a move left the old copy running and unlisted");
        Assert.True(Body("procedure KeepInstallFolder(").Contains("DirEdit.Enabled := False", StringComparison.Ordinal), "and the page shows it fixed");
    }

    /// <summary>
    /// The wizard run again over the usual install (%LocalAppData%\Kairos, also Kairos's data folder) moves Kairos's own data
    /// aside while Velopack's Setup replaces the folder whole, and back after: the names the uninstall knows as Kairos's own.
    /// </summary>
    [Test]
    public static void The_wizard_keeps_Kairos_own_data_aside_while_Setup_replaces_the_folder()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "Kairos.sln")))
            root = root.Parent;
        string script = File.ReadAllText(Path.Combine(root!.FullName, "installer", "Kairos.iss"));
        string kept = System.Text.RegularExpressions.Regex.Match(script, @"Names := '([^']*),';").Groups[1].Value;
        var own = InstallPaths.LocalLeftovers(@"D:\Kairos", @"C:\Users\Sam\AppData\Local\Kairos").Select(Path.GetFileName);
        Assert.Equal(string.Join(",", own), kept, "the wizard's list is InstallPaths.LocalNames");
        int aside = script.IndexOf("MoveData(ChosenDir(), Aside)", StringComparison.Ordinal), setup = script.IndexOf("-win-Setup.exe'),", StringComparison.Ordinal),
            back = script.LastIndexOf("MoveData(Aside, ChosenDir())", StringComparison.Ordinal);
        Assert.True(aside > 0 && aside < setup && setup < back, "aside before Setup runs, back after");
        Assert.True(script.Contains("if not MoveData(ChosenDir(), Aside) then", StringComparison.Ordinal) && script.IndexOf("Abort;", aside, StringComparison.Ordinal) < setup,
            "something that could not be moved aside: back, and Setup never runs (it would delete it)");
        Assert.True(script.Contains(@"'{localappdata}\Kairos-kept-data-') + GetDateTimeString(", StringComparison.Ordinal), "a folder of its own each run: nothing moved onto an interrupted run's");
    }

    /// <summary>
    /// Installed elsewhere (Velopack's --installto), Kairos's local data stays behind its folder: the uninstall takes it,
    /// named one by one (the clips, their lists and the settings stay).
    /// </summary>
    [Test]
    public static void A_custom_install_folder_takes_its_local_data_on_uninstall()
    {
        const string local = @"C:\Users\Sam\AppData\Local\Kairos";
        var names = InstallPaths.LocalLeftovers(@"D:\Kairos", local).Select(Path.GetFileName).ToList();
        Assert.Equal("WebView,captions,Share,EditTemp,Replay,Drafts,steam-shots,jit,share-links.json,signed-in.txt", string.Join(",", names), "each of Kairos's own");
        Assert.True(InstallPaths.LocalLeftovers(@"D:\Kairos", local).All(p => p.StartsWith(local + @"\", StringComparison.Ordinal)), "only inside the local folder");
        Assert.Equal(0, InstallPaths.LocalLeftovers(local, local).Count, "the usual install: Velopack removes it all");
        Assert.Equal(10, InstallPaths.LocalLeftovers(local + @"\app", local).Count, "installed inside it: Velopack takes only that folder, the data beside it goes by name");
        Assert.Equal(0, InstallPaths.LocalLeftovers(@"C:\Users\Sam\AppData\Local", local).Count, "an install around it: the same");
        Assert.True(!names.Contains("clips.txt") && !names.Contains("kept.txt") && !names.Contains("marks.txt"), "the clip lists stay, like the clips");
    }

    /// <summary>
    /// A test install (its own package id, the same %LocalAppData%\Kairos and %AppData%\Kairos) is removed without the
    /// real Kairos's sign-ins, drafts, rings and voice phrases going with it.
    /// </summary>
    [Test]
    public static void Only_Kairos_own_uninstall_takes_the_shared_data()
    {
        Assert.True(InstallPaths.TakesSharedData("Kairos"), "Kairos's own uninstall");
        Assert.True(!InstallPaths.TakesSharedData("KairosTest"), "a test package");
        Assert.True(!InstallPaths.TakesSharedData("kairos"), "another id, whatever its case");
    }

    [Test]
    public static void Uninstall_stops_only_this_installs_processes()
    {
        var running = new (int Id, string? Path)[]
        {
            (1, @"C:\L\Kairos\current\Kairos.exe"), (2, @"D:\Kairos\bin\64bit\Kairos.exe"), (3, null), (9, @"C:\L\Kairos\current\Kairos.exe"),
        };
        Assert.Equal("1", string.Join(",", InstallPaths.OwnProcesses(@"C:\L\Kairos", running, self: 9)), "this install's, not itself, not another copy");
    }

    /// <summary>An uninstall removes the start-with-Windows entry only when it starts this install (not another copy's).</summary>
    [Test]
    public static void Uninstall_removes_only_its_own_autostart()
    {
        Assert.True(Autostart.PointsInto("\"C:\\L\\Kairos\\Kairos.exe\" --background", @"C:\L\Kairos"), "this install's stub");
        Assert.True(!Autostart.PointsInto("\"D:\\Kairos\\bin\\64bit\\Kairos.exe\" --background", @"C:\L\Kairos"), "another copy");
        Assert.True(!Autostart.PointsInto(null, @"C:\L\Kairos"), "none");
    }

    /// <summary>The installed program runs from current\ beside Velopack's Update.exe; anything else is not installed.</summary>
    [Test]
    public static void The_install_root_is_found_from_where_kairos_runs()
    {
        string root = Path.Combine(Path.GetTempPath(), "kairos-tests", "root-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "current"));
            string exe = Path.Combine(root, "current", "Kairos.exe");
            Assert.Equal(null, InstallPaths.RootFor(exe), "no Update.exe: not installed");
            File.WriteAllBytes(Path.Combine(root, "Update.exe"), []);
            Assert.Equal(root, InstallPaths.RootFor(exe), "installed");
            Assert.Equal(Path.Combine(root, "Kairos.exe"), InstallPaths.StubFor(root), "Start menu and autostart point at the stub");
            Assert.Equal(null, InstallPaths.RootFor(Path.Combine(root, "Kairos.exe")), "the stub itself is not the program");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Uninstalling removes the whole install folder, so clips must never be kept inside it.</summary>
    [Test]
    public static void Clips_are_never_kept_inside_the_install()
    {
        string root = Path.Combine(Path.GetTempPath(), "kairos-tests", "install-" + Guid.NewGuid().ToString("N"));
        string elsewhere = Path.Combine(Path.GetTempPath(), "kairos-tests", "clips-" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.True(!ClipOrganizer.Usable(Path.Combine(root, "clips"), root, out _), "inside the install: refused");
            Assert.True(ClipOrganizer.Usable(elsewhere, root, out _), "elsewhere: kept");
            Assert.True(ClipOrganizer.Usable(elsewhere, installRoot: null, out _), "a development build has no install");
        }
        finally
        {
            foreach (string dir in new[] { root, elsewhere })
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
        }
    }
}
