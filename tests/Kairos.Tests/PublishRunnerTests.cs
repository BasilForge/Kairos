using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>Publishing for real in a hidden WebView2 on local pages shaped like each site (no network, nothing on screen).</summary>
public static class PublishRunnerTests
{
    [Test]
    public static void Streamable_gives_the_new_link_only_once_uploaded() => Run("streamable", "");

    static void Run(string mode, string caption)
    {
        string video = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share", "clip-h264.mp4");
        string data = Path.Combine(Path.GetTempPath(), "kairos-tests", "webview-" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.Equal(null, PublishRunner.SelfTest(mode, video, caption, data), mode);
        }
        finally
        {
            try { Directory.Delete(data, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Kairos fills X's composer and never presses Post: the user does, once the video is in.</summary>
    [Test]
    public static void X_fills_the_composer_and_the_user_posts() =>
        Run("x", "#EldenRing #gaming");

    /// <summary>With real (trusted) clicks only: the mock refuses a scripted one.</summary>
    [Test]
    public static void TikTok_closes_its_tip_replaces_the_file_name_and_confirms_post_now() =>
        Run("tiktok", "تجربة من Kairos #gaming");

    /// <summary>With real clicks, and the dialog's buttons found without their words (the mock speaks German).</summary>
    [Test]
    public static void Instagram_opens_create_keeps_the_original_size_writes_the_caption_and_shares() =>
        Run("instagram", "#EldenRing #gaming");

    /// <summary>Kairos gives Studio the file and the title and never presses Publish; the link before publishing does not count.</summary>
    [Test]
    public static void YouTube_fills_the_title_and_the_user_publishes() =>
        Run("youtube", "#EldenRing #gaming #Shorts");

    [Test]
    public static void An_X_premium_account_is_recognised_from_its_page() =>
        Run("xpremium", "#gaming");

    [Test]
    public static void A_sign_in_page_asks_the_user_then_the_post_continues_by_itself() =>
        Run("login", "#gaming");

    [Test]
    public static void When_a_step_never_happens_the_window_is_handed_to_the_user() =>
        Run("stuck", "#gaming");

    /// <summary>TikTok asks to check it is a person after the upload: the window comes up, and once the check is passed the post goes on (no new start).</summary>
    [Test]
    public static void A_verification_shows_the_window_and_the_post_carries_on() =>
        Run("check", "#gaming");

    [Test]
    public static void The_site_browser_opens_no_developer_tools_downloads_or_permissions() =>
        Run("locked", "#gaming");
}
