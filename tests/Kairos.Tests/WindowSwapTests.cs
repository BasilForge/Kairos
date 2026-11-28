using System.Reflection;
using System.Windows;
using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>Another language makes a new window on the same settings: the old one, closed, lets go of them.</summary>
public static class WindowSwapTests
{
    static Delegate[] Handlers(object owner, string name)
    {
        for (var t = owner.GetType(); t != null; t = t.BaseType)
            if (t.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic) is { } field)
                return (field.GetValue(owner) as Delegate)?.GetInvocationList() ?? [];
        throw new Exception("no event " + name);
    }

    [Test]
    public static void A_window_that_gave_way_to_another_language_no_longer_answers_the_settings()
    {
        TestKit.OnSta(() =>
        {
            if (Application.Current == null)
            {
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.Resources.MergedDictionaries.Add((ResourceDictionary)Application.LoadComponent(new Uri("/Kairos;component/Ui/Theme.xaml", UriKind.Relative)));
            }
            var vm = new SettingsViewModel();
            var window = new MainWindow(vm);
            string[] events = ["PropertyChanged", "ShareRequested", "PictureRequested", "VideoRequested", "NavigateRequested"];
            bool Mine(Delegate d) => d.Target == window || d.Target?.GetType().DeclaringType == typeof(MainWindow);
            var heard = events.Where(e => Handlers(vm, e).Any(Mine)).ToList();
            Assert.Equal(events.Length, heard.Count, "the window listens to the settings: " + string.Join(", ", heard));
            window.CloseForSwap();
            var left = events.Where(e => Handlers(vm, e).Any(Mine)).ToList();
            Assert.True(left.Count == 0, "closed, it still listens to: " + string.Join(", ", left));
        });
    }
}
