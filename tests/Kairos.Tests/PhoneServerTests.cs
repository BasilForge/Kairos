using System.Net;
using System.Net.Http;
using Kairos.Engine.Share;

namespace Kairos.Tests;

public static class PhoneServerTests
{
    static NetworkFacts Nic(string name, string ip, bool up = true, bool gateway = false) => new(name, up, IPAddress.Parse(ip), gateway);

    /// <summary>One clip on this PC's own address, its page titled after it.</summary>
    static PhoneServer One(string clip, string title, string save, TimeSpan life) => PhoneServer.StartOn(IPAddress.Loopback, [new(clip, title)], title, save, "", life);

    [Test]
    public static void A_picture_and_many_files_reach_the_phone_each_by_its_number() => Many().GetAwaiter().GetResult();

    static async Task Many()
    {
        string dir = Path.Combine(Path.GetTempPath(), "kairos-phone", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string clip = Path.Combine(dir, "game.mp4"), shot = Path.Combine(dir, "shot.PNG"), photo = Path.Combine(dir, "photo.jpeg");
        File.WriteAllBytes(clip, new byte[200_000]);
        File.WriteAllBytes(shot, new byte[1000]);
        File.WriteAllBytes(photo, new byte[500]);
        try
        {
            using var http = new HttpClient();
            using (var single = PhoneServer.StartOn(IPAddress.Loopback, [new(shot, "Shot")], "Shot", "Save", "", TimeSpan.FromMinutes(1)))
            {
                var page = await http.GetStringAsync(single.Url);
                Assert.True(page.Contains("<img") && !page.Contains("<video") && page.Contains("/0.png?save=1"), "a picture's page shows the picture: " + page);
                var picture = await http.GetAsync(single.Url + "/0.png");
                Assert.Equal("image/png", picture.Content.Headers.ContentType?.MediaType, "sent as a picture");
            }
            using var server = PhoneServer.StartOn(IPAddress.Loopback, [new(clip, "Game"), new(shot, "Shot"), new(photo, "Photo")], "3 files", "Save", "Save all (3)", TimeSpan.FromMinutes(1));
            var saved = new TaskCompletionSource();
            server.Seen += (step, _) =>
            {
                if (step == PhoneStep.Saved)
                    saved.TrySetResult();
            };
            var all = await http.GetStringAsync(server.Url);
            Assert.True(all.Contains("Save all (3)") && all.Contains("<video") && all.Contains("<img") && all.Contains("/0.mp4?save=1") && all.Contains("/1.png?save=1")
                && all.Contains("/2.jpg?save=1"), "one page: save all, then every file with its own save: " + all);
            Assert.Equal("video/mp4", (await http.GetAsync(server.Url + "/0.mp4")).Content.Headers.ContentType?.MediaType, "the clip");
            Assert.Equal("image/jpeg", (await http.GetAsync(server.Url + "/2.jpg")).Content.Headers.ContentType?.MediaType, "the photo");
            Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(server.Url + "/3.png")).StatusCode, "no file past the last");
            Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(server.Url + "/1.mp4")).StatusCode, "a file only by its own name");
            Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(server.Url + "/-1.mp4")).StatusCode, "no number before the first");
            Assert.True((await http.GetAsync(server.Url + "/0.mp4?save=1")).Content.Headers.ContentDisposition?.FileNameStar == "Game.mp4", "saved under its own name");
            await http.GetByteArrayAsync(server.Url + "/1.png?save=1");
            Assert.True(server.SavedCount == 2 && (await http.GetAsync(server.Url)).StatusCode == HttpStatusCode.OK, "two of three saved: still open");
            await http.GetByteArrayAsync(server.Url + "/2.jpg?save=1");
            Assert.True(await Task.WhenAny(saved.Task, Task.Delay(3000)) == saved.Task && server.SavedCount == 3, "all saved");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void The_home_address_is_chosen_past_virtual_adapters()
    {
        var chosen = PhoneServer.PickAddress(
        [
            Nic("Loopback Pseudo-Interface", "127.0.0.1"),
            Nic("vEthernet (Default Switch) Hyper-V Virtual Ethernet", "172.20.0.1"),
            Nic("Docker", "192.168.65.1"),
            Nic("Tailscale VPN", "10.5.0.2", gateway: true),
            Nic("Ethernet down", "192.168.1.5", up: false, gateway: true),
            Nic("Ethernet no way out", "192.168.56.1"),
            Nic("Wi-Fi Intel", "192.168.1.20", gateway: true),
        ]);
        Assert.Equal("192.168.1.20", chosen?.ToString(), "the real Wi-Fi");
        Assert.True(PhoneServer.PickAddress([Nic("Docker", "192.168.65.1")]) == null, "none: says so");
        Assert.True(PhoneServer.PickAddress([Nic("Wi-Fi", "8.8.8.8", gateway: true)]) == null, "a public address is not the home network");
    }

    [Test]
    public static void Ranges_are_read_as_phones_send_them()
    {
        Assert.Equal((0L, 99L), PhoneServer.ParseRange("bytes=0-", 100), "from the start");
        Assert.Equal((10L, 19L), PhoneServer.ParseRange("bytes=10-19", 100), "a piece");
        Assert.Equal((90L, 99L), PhoneServer.ParseRange("bytes=90-500", 100), "past the end: to the end");
        Assert.Equal((95L, 99L), PhoneServer.ParseRange("bytes=-5", 100), "the last bytes");
        Assert.True(PhoneServer.ParseRange("bytes=200-", 100) == null, "beyond the file");
        Assert.True(PhoneServer.ParseRange("bytes=5-1", 100) == null, "backwards");
        Assert.True(PhoneServer.ParseRange("words=1-2", 100) == null, "junk");
        Assert.True(PhoneServer.ParseRange(null, 100) == null, "none");
    }

    [Test]
    public static void Only_the_clip_can_be_reached_with_the_token() => ReachOnlyTheClip().GetAwaiter().GetResult();

    static async Task ReachOnlyTheClip()
    {
        string dir = Path.Combine(Path.GetTempPath(), "kairos-phone", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string clip = Path.Combine(dir, "لقطة clip.mp4"), secret = Path.Combine(dir, "secret.txt");
        File.WriteAllBytes(clip, Enumerable.Range(0, 1000).Select(i => (byte)i).ToArray());
        File.WriteAllText(secret, "private");
        try
        {
            using var server = One(clip, "لقطة <b>", "حفظ", TimeSpan.FromMinutes(1));
            using var http = new HttpClient();
            var uri = new Uri(server.Url);
            string token = uri.AbsolutePath.Trim('/');
            Assert.Equal(32, token.Length, "128 bits");
            string root = $"http://{uri.Authority}";
            var pageResponse = await http.GetAsync(server.Url);
            var page = await pageResponse.Content.ReadAsStringAsync();
            Assert.True(page.Contains("<video") && page.Contains("حفظ") && page.Contains("لقطة &lt;b&gt;") && !page.Contains("<b>"), "the page, its title safe");
            AssertPrivate(pageResponse, "the page");
            Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(root + "/")).StatusCode, "no token");
            Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(root + "/" + new string('0', 32))).StatusCode, "a wrong token");
            Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(root + "/" + new string('0', 32) + "/0.mp4")).StatusCode, "a wrong token on the clip");
            Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"{server.Url}/../secret.txt")).StatusCode, "no other file");
            Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"{server.Url}/secret.txt")).StatusCode, "no other file by name");
            var whole = await http.GetByteArrayAsync(server.Url + "/0.mp4");
            Assert.Equal(1000, whole.Length, "the whole clip");
            var ask = new HttpRequestMessage(HttpMethod.Get, server.Url + "/0.mp4");
            ask.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(100, 199);
            var part = await http.SendAsync(ask);
            Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode, "a range");
            var bytes = await part.Content.ReadAsByteArrayAsync();
            Assert.True(bytes.Length == 100 && bytes[0] == 100, "the range asked for");
            Assert.Equal("bytes", part.Headers.AcceptRanges.Single(), "says it takes ranges (the iPhone asks)");
            AssertPrivate(part, "the clip");
            var save = await http.GetAsync(server.Url + "/0.mp4?save=1");
            Assert.True(save.Content.Headers.ContentDisposition?.DispositionType == "attachment", "the save button saves");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    static void AssertPrivate(HttpResponseMessage response, string what)
    {
        Assert.True(response.Headers.TryGetValues("Referrer-Policy", out var referrer) && referrer.Single() == "no-referrer", what + ": its address goes to no other site");
        Assert.True(response.Headers.TryGetValues("X-Content-Type-Options", out var sniff) && sniff.Single() == "nosniff", what + ": taken as what it says it is");
    }

    [Test]
    public static void Only_the_first_device_gets_in()
    {
        string clip = Path.Combine(Path.GetTempPath(), "kairos-phone", Guid.NewGuid().ToString("N") + ".mp4");
        using var server = One(clip, "c", "s", TimeSpan.FromMinutes(1));
        var phone = IPAddress.Parse("192.168.1.30");
        Assert.True(server.Admit(phone), "the first device that opens the code");
        Assert.True(server.Admit(IPAddress.Parse("192.168.1.30")), "the same phone again (the player asks many times)");
        Assert.True(!server.Admit(IPAddress.Parse("192.168.1.31")), "another device on the network is turned away");
        Assert.True(server.Admit(phone), "and the first one still gets in");
    }

    [Test]
    public static void A_whole_save_closes_the_code_but_watching_and_a_part_do_not() => SavedOnce().GetAwaiter().GetResult();

    static async Task SavedOnce()
    {
        string dir = Path.Combine(Path.GetTempPath(), "kairos-phone", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string clip = Path.Combine(dir, "c.mp4");
        File.WriteAllBytes(clip, new byte[300_000]);
        try
        {
            using var server = One(clip, "c", "s", TimeSpan.FromMinutes(1));
            using var http = new HttpClient();
            Assert.Equal(300_000, (await http.GetByteArrayAsync(server.Url + "/0.mp4")).Length, "watched whole");
            var rest = new HttpRequestMessage(HttpMethod.Get, server.Url + "/0.mp4?save=1");
            rest.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(1000, null);
            Assert.Equal(299_000, (await (await http.SendAsync(rest)).Content.ReadAsByteArrayAsync()).Length, "a save that starts part way");
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(server.Url)).StatusCode, "still open: nothing was saved whole");
            Assert.Equal(300_000, (await http.GetByteArrayAsync(server.Url + "/0.mp4?save=1")).Length, "saved whole");
            bool closed = false;
            for (int i = 0; i < 40 && !closed; i++)
            {
                try
                {
                    await http.GetAsync(server.Url);
                    await Task.Delay(50);
                }
                catch (HttpRequestException)
                {
                    closed = true;
                }
            }
            Assert.True(closed, "saved once: the code takes no one else");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void The_page_and_a_save_are_reported_and_a_saved_clip_closes_the_code() => Reported().GetAwaiter().GetResult();

    static async Task Reported()
    {
        string dir = Path.Combine(Path.GetTempPath(), "kairos-phone", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string clip = Path.Combine(dir, "c.mp4");
        File.WriteAllBytes(clip, new byte[1_000_000]);
        try
        {
            using var server = One(clip, "c", "s", TimeSpan.FromMinutes(1));
            var seen = new List<(PhoneStep Step, double Share)>();
            var saved = new TaskCompletionSource();
            server.Seen += (step, share) =>
            {
                lock (seen)
                    seen.Add((step, share));
                if (step == PhoneStep.Saved)
                    saved.TrySetResult();
            };
            using var http = new HttpClient();
            await http.GetStringAsync(server.Url);
            await Until(() => Count(seen) == 1);
            Assert.Equal(PhoneStep.Opened, seen.Single().Step, "the page opened");
            await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, server.Url));
            await http.GetByteArrayAsync(server.Url + "/0.mp4");
            await Task.Delay(100);
            Assert.Equal(1, Count(seen), "a look at the page's head and watching the clip are not a save");
            await http.GetByteArrayAsync(server.Url + "/0.mp4?save=1");
            Assert.True(await Task.WhenAny(saved.Task, Task.Delay(3000)) == saved.Task, "saved");
            List<(PhoneStep Step, double Share)> steps;
            lock (seen)
                steps = [.. seen.Skip(1)];
            Assert.True(steps.Count >= 3 && steps[..^1].All(s => s.Step == PhoneStep.Saving), "saving first: " + string.Join(",", steps));
            Assert.True(steps[..^1].Select(s => s.Share).SequenceEqual(steps[..^1].Select(s => s.Share).Order()) && steps[^2].Share == 1, "the share sent grows to all of it");
            Assert.True(steps.Count <= 103, "once per whole percent, not per piece: " + steps.Count);
            Assert.Equal(PhoneStep.Saved, steps[^1].Step, "then saved");
            bool refused = false;
            try
            {
                await http.GetAsync(server.Url);
            }
            catch (HttpRequestException)
            {
                refused = true;
            }
            Assert.True(refused, "saved: the code takes no one else");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    static int Count(List<(PhoneStep, double)> seen)
    {
        lock (seen)
            return seen.Count;
    }

    static async Task Until(Func<bool> done)
    {
        for (int i = 0; i < 60 && !done(); i++)
            await Task.Delay(50);
    }

    [Test]
    public static void Its_time_up_new_requests_stop_and_a_running_download_finishes() => TimeUp().GetAwaiter().GetResult();

    static async Task TimeUp()
    {
        string dir = Path.Combine(Path.GetTempPath(), "kairos-phone", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string clip = Path.Combine(dir, "c.mp4");
        File.WriteAllBytes(clip, new byte[64 * 1024 * 1024]);
        try
        {
            using var server = One(clip, "c", "s", TimeSpan.FromMilliseconds(600));
            using var http = new HttpClient();
            using var running = await http.GetAsync(server.Url + "/0.mp4", HttpCompletionOption.ResponseHeadersRead);
            await Task.Delay(1000);
            bool refused = false;
            try
            {
                await http.GetAsync(server.Url);
            }
            catch (HttpRequestException)
            {
                refused = true;
            }
            Assert.True(refused, "a new request is refused");
            var all = await running.Content.ReadAsByteArrayAsync();
            Assert.Equal(64 * 1024 * 1024, all.Length, "the running one finished");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
