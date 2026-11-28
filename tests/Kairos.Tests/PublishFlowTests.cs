using Kairos.Engine.Share;

namespace Kairos.Tests;

public static class PublishFlowTests
{
    static readonly TimeSpan S = TimeSpan.FromSeconds(1);

    static PublishRecipe Recipe(params RecipeStep[] steps) =>
        new(SharePlatform.X, "https://example.com/", steps, [], "null");

    [Test]
    public static void Steps_run_in_order_and_the_last_one_means_posted()
    {
        var flow = new PublishFlow(Recipe(
            new RecipeStep("box", StepKind.WaitFor, "true", TimeSpan.FromSeconds(30)),
            new RecipeStep("post", StepKind.Click, "x", TimeSpan.FromSeconds(30)),
            new RecipeStep("sent", StepKind.Done, "true", TimeSpan.FromSeconds(30))), "hi");
        Assert.Equal("box", flow.Current!.Name, "first");
        flow.StepResult(false, 1 * S);
        Assert.Equal("box", flow.Current!.Name, "still waiting");
        flow.StepResult(true, 2 * S);
        Assert.Equal("post", flow.Current!.Name, "next");
        flow.StepResult(true, 3 * S);
        flow.StepResult(true, 4 * S);
        Assert.Equal(PublishState.Posted, flow.State, "posted");
    }

    [Test]
    public static void A_step_that_never_happens_hands_over_to_the_user_unless_it_is_optional()
    {
        var flow = new PublishFlow(Recipe(
            new RecipeStep("crop", StepKind.Click, "x", TimeSpan.FromSeconds(10), Optional: true),
            new RecipeStep("post", StepKind.Click, "x", TimeSpan.FromSeconds(10))), "hi");
        flow.StepResult(false, 0 * S);
        flow.StepResult(false, 11 * S);
        Assert.Equal("post", flow.Current!.Name, "optional step skipped after its time");
        flow.StepResult(false, 12 * S);
        Assert.Equal(PublishState.Running, flow.State, "the next step gets its own time");
        flow.StepResult(false, 23 * S);
        Assert.Equal(PublishState.NeedsUser, flow.State, "hand over");
        Assert.Equal("post", flow.FailedStep, "which step");
    }

    [Test]
    public static void Signing_in_pauses_the_clock_and_starts_over_afterwards()
    {
        var flow = new PublishFlow(Recipe(
            new RecipeStep("box", StepKind.WaitFor, "true", TimeSpan.FromSeconds(10)),
            new RecipeStep("post", StepKind.Click, "x", TimeSpan.FromSeconds(10))), "hi");
        flow.StepResult(true, 1 * S);
        Assert.Equal("post", flow.Current!.Name, "moved on");
        flow.LoginSeen(true);
        Assert.Equal(PublishState.NeedsLogin, flow.State, "login");
        Assert.Equal("share.pub.login", flow.StatusKey, "asks to sign in");
        flow.StepResult(false, TimeSpan.FromMinutes(5));
        Assert.Equal(PublishState.NeedsLogin, flow.State, "no timeout while signing in");
        flow.LoginSeen(false);
        Assert.Equal(PublishState.Running, flow.State, "back to work");
        Assert.True(flow.TakeRestart(), "the page is loaded again");
        Assert.True(!flow.TakeRestart(), "only once");
        Assert.Equal("box", flow.Current!.Name, "from the first step");
        flow.StepResult(false, TimeSpan.FromMinutes(5) + 5 * S);
        Assert.Equal(PublishState.Running, flow.State, "fresh time for the step");
    }

    [Test]
    public static void A_verification_pauses_the_step_and_carries_on_without_starting_over()
    {
        var flow = new PublishFlow(Recipe(
            new RecipeStep("box", StepKind.WaitFor, "true", TimeSpan.FromSeconds(10)),
            new RecipeStep("uploaded", StepKind.WaitFor, "x", TimeSpan.FromMinutes(15))), "hi");
        flow.StepResult(true, 1 * S);
        flow.StepResult(false, 2 * S);
        flow.CheckSeen(true);
        Assert.Equal((PublishState.NeedsCheck, "share.pub.check"), (flow.State, flow.StatusKey), "the window comes up with the reason");
        flow.StepResult(false, TimeSpan.FromMinutes(20));
        Assert.Equal(PublishState.NeedsCheck, flow.State, "no time runs out while the user does the check");
        flow.LoginSeen(false);
        Assert.Equal(PublishState.NeedsCheck, flow.State, "a check is not a sign-in");
        flow.CheckSeen(false);
        Assert.Equal((PublishState.Running, "uploaded", false), (flow.State, flow.Current!.Name, flow.TakeRestart()),
            "the same step goes on: nothing is loaded again, an upload going on is kept");
        flow.StepResult(false, TimeSpan.FromMinutes(21));
        flow.StepResult(false, TimeSpan.FromMinutes(35));
        Assert.Equal(PublishState.Running, flow.State, "its time starts afresh after the check");
        flow.StepResult(false, TimeSpan.FromMinutes(37));
        Assert.Equal(PublishState.NeedsUser, flow.State, "and still ends");

        var signingIn = new PublishFlow(Recipe(new RecipeStep("box", StepKind.WaitFor, "x", TimeSpan.FromSeconds(10))), "hi");
        signingIn.LoginSeen(true);
        signingIn.CheckSeen(true);
        Assert.Equal(PublishState.NeedsLogin, signingIn.State, "a check on the sign-in page is part of signing in");
    }

    [Test]
    public static void Caption_steps_are_skipped_when_there_is_no_caption()
    {
        var flow = new PublishFlow(Recipe(
            new RecipeStep("caption", StepKind.Type, "x", TimeSpan.FromSeconds(10)),
            new RecipeStep("post", StepKind.Click, "x", TimeSpan.FromSeconds(10))), "");
        Assert.Equal("post", flow.Current!.Name, "nothing to type");
    }

    [Test]
    public static void Each_site_starts_where_its_post_box_is_and_ends_on_a_sign_of_success()
    {
        var x = PublishRecipe.For(SharePlatform.X, "#EldenRing #gaming");
        Assert.Equal("https://x.com/intent/post?text=%23EldenRing%20%23gaming", x.StartUrl, "X composer with caption");
        Assert.True(x.Steps.Any(s => s.Kind == StepKind.Attach && s.Js.Contains("[role=dialog] input[data-testid=fileInput]")), "X attaches in the dialog, not the timeline box");
        Assert.True(!x.Steps.Any(s => s.Kind == StepKind.Click), "Kairos never presses X's Post");
        Assert.True(x.Steps[^1] is { Kind: StepKind.Done, Reveal: true } last && last.Js.Contains("/status/"), "X ends on its own 'Your post was sent' with the window up");

        var t = PublishRecipe.For(SharePlatform.TikTok, "x");
        Assert.True(t.Steps.Any(s => s.Kind == StepKind.Click && s.Js.Contains("post_video_button")), "TikTok post button");
        Assert.True(t.Interrupts.Any(i => i.Contains("Got it")), "TikTok tips are dismissed");

        var i = PublishRecipe.For(SharePlatform.Instagram, "x");
        Assert.True(i.Steps.Any(s => s.Js.Contains("Select crop")), "Instagram keeps the original size");
        Assert.Equal(StepKind.Done, i.Steps[^1].Kind, "ends on success");
        Assert.True(i.Steps[^1].Js.Contains("has been shared"), "Instagram success text");
    }

    [Test]
    public static void X_leaves_the_post_to_the_user()
    {
        var recipe = PublishRecipe.For(SharePlatform.X, "#gaming");
        var flow = new PublishFlow(recipe, "#gaming");
        flow.StepResult(true, 1 * S);
        flow.StepResult(true, 2 * S);
        Assert.True(flow.Current is { Name: "sent", Reveal: true }, "after the file, the window comes up for the user");
        Assert.Equal("share.pub.pressPost", flow.StatusKey, "the panel says to press Post");
        flow.StepResult(false, 3 * S);
        flow.StepResult(false, TimeSpan.FromMinutes(20));
        Assert.Equal(PublishState.Running, flow.State, "the user has time to write and post");
        flow.StepResult(false, TimeSpan.FromMinutes(31));
        Assert.Equal((PublishState.NeedsUser, "sent"), (flow.State, flow.FailedStep), "after half an hour the window stays theirs");
        Assert.True(!recipe.Steps.Any(s => s.Reveal && s.Name != "sent"), "only the last step");
        Assert.True(!PublishRecipe.For(SharePlatform.TikTok, "x").Steps.Any(s => s.Reveal) && !PublishRecipe.For(SharePlatform.Instagram, "x").Steps.Any(s => s.Reveal),
            "TikTok and Instagram post by themselves");
    }

    [Test]
    public static void Pictures_use_each_sites_photo_upload()
    {
        var x = PublishRecipe.For(SharePlatform.X, "x", picture: true);
        Assert.True(x.Steps.Any(s => s.Kind == StepKind.Attach && s.Js.Contains("[role=dialog] input[data-testid=fileInput]")), "X takes the picture in the dialog's box");
        Assert.True(x.Steps[^1].Reveal && !x.Steps.Any(s => s.Kind == StepKind.Click), "the user posts it, as a video");

        var t = PublishRecipe.For(SharePlatform.TikTok, "x", picture: true);
        Assert.True(t.StartUrl.EndsWith("/tiktokstudio/upload?tab=photo", StringComparison.Ordinal), "TikTok's Photos tab (seen 2026-10-15)");
        Assert.True(t.Steps.Any(s => s.Kind == StepKind.Attach && s.Js.Contains("accept*=image")), "its picture box");
        Assert.True(!t.Steps.Any(s => s.Js.Contains("accept*=video")), "not the video box");
        Assert.True(t.Steps.Any(s => s.Kind == StepKind.Click && s.Js.Contains("post_video_button")), "TikTok post button");

        var i = PublishRecipe.For(SharePlatform.Instagram, "x", picture: true);
        Assert.True(i.Steps.Any(s => s.Kind == StepKind.Attach), "Instagram takes pictures in the same box");
    }
}
