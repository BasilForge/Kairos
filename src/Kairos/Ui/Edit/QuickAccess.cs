using System.IO;
using System.Runtime.InteropServices;

namespace Kairos.Ui.Edit;

/// <summary>
/// Windows' own Quick access (the folders pinned in Explorer, then the ones used most) and its Recent files, read through the
/// Shell on a thread of its own, for the picker's side list and Home.
/// </summary>
public static class QuickAccess
{
    public sealed record Folder(string Name, string Path, bool Pinned);

    public sealed record Lists(IReadOnlyList<Folder> Folders, IReadOnlyList<string> Recent)
    {
        public static readonly Lists None = new([], []);
    }

    const string QuickAccessView = "shell:::{679f85cb-0220-4080-b29b-5540cc05aab6}";
    const int RecentMost = 20;

    /// <summary>
    /// Both lists (Recent: the newest files <paramref name="wanted"/> keeps, newest first, 20 at most), or none when the Shell
    /// fails or has not answered within <paramref name="wait"/>.
    /// </summary>
    public static async Task<Lists> ReadAsync(Func<string, bool> wanted, TimeSpan wait)
    {
        var read = new TaskCompletionSource<Lists>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                read.TrySetResult(Read(wanted));
            }
            catch (Exception)
            {
                // Whatever the Shell throws (COM, a missing property, a link it cannot read), the picker shows Windows' known folders.
                read.TrySetResult(Lists.None);
            }
        }) { IsBackground = true, Name = "Kairos quick access" };
        thread.SetApartmentState(ApartmentState.STA); // the Shell's objects live in a single-threaded apartment
        thread.Start();
        return await Task.WhenAny(read.Task, Task.Delay(wait)).ConfigureAwait(false) == read.Task ? read.Task.Result : Lists.None;
    }

    static Lists Read(Func<string, bool> wanted)
    {
        if (Type.GetTypeFromProgID("Shell.Application") is not { } type || Activator.CreateInstance(type) is not { } created)
            return Lists.None;
        dynamic shell = created;
        try
        {
            var folders = new List<Folder>();
            object? view = shell.NameSpace(QuickAccessView);
            if (view != null)
            {
                dynamic items = ((dynamic)view).Items();
                for (int i = 0, count = items.Count; i < count; i++)
                {
                    try
                    {
                        dynamic item = items.Item(i);
                        string path = item.Path;
                        bool isFolder = item.IsFolder;
                        object pinned = item.ExtendedProperty("System.Home.IsPinned");
                        // A place of the Shell's own (a library, the Recycle Bin) has no folder to list.
                        if (isFolder && Path.IsPathFullyQualified(path))
                            folders.Add(new Folder((string)item.Name, path, pinned is true));
                    }
                    catch (Exception e) when (Unreadable(e))
                    {
                        // One place the Shell cannot describe: the others still show.
                    }
                }
            }
            var recent = new List<string>();
            string recentFolder = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
            object? links = recentFolder.Length > 0 && Directory.Exists(recentFolder) ? shell.NameSpace(recentFolder) : null;
            if (links != null)
                foreach (var link in new DirectoryInfo(recentFolder).EnumerateFiles("*.lnk").OrderByDescending(f => f.LastWriteTimeUtc))
                {
                    if (recent.Count == RecentMost)
                        break;
                    // A link is named after its file ("clip.mp4.lnk"): only those the picker could add are opened.
                    if (!wanted(Path.GetFileNameWithoutExtension(link.Name)))
                        continue;
                    try
                    {
                        object? found = ((dynamic)links).ParseName(link.Name);
                        string? target = found == null ? null : (string?)((dynamic)found).GetLink?.Path;
                        if (target is { Length: > 0 } && wanted(target) && File.Exists(target))
                            recent.Add(target);
                    }
                    catch (Exception e) when (Unreadable(e))
                    {
                        // A broken link: the next one.
                    }
                }
            return new Lists(folders, recent);
        }
        finally
        {
            Marshal.FinalReleaseComObject(created);
        }
    }

    /// <summary>What the Shell throws for one item it cannot read through its scripting objects.</summary>
    static bool Unreadable(Exception e) => e is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidCastException
        or NotImplementedException or UnauthorizedAccessException or IOException or ArgumentException;
}
