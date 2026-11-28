using Kairos.App;
using Kairos.Engine.Share;

namespace Kairos.Tests;

public static class UserErrorsTests
{
    /// <summary>Every failure becomes one translated line with what mends it; the exception's English never reaches the window.</summary>
    [Test]
    public static void Each_failure_gets_its_own_translated_line() => LanguageTests.WithLanguage("ar", () =>
    {
        string[] roots = [@"C:\Users\Sam\Videos"];
        string Key(Exception e, string? folder = null) => UserErrors.Key(e, "error.generic", "test", folder, roots);

        Assert.Equal("share.err.encoder", Key(new ShareException("No H.264 encoder could be started.", "share.err.encoder")), "a share's own key");
        Assert.Equal("error.generic", Key(new ShareException("Reading the clip failed")), "a share with no cause of its own: the caller's line");
        Assert.Equal("error.blocked", Key(new UnauthorizedAccessException("Access to the path is denied."), @"C:\Users\Sam\Videos\Kairos"),
            "a denial in a folder security apps guard");
        Assert.Equal("error.generic", Key(new UnauthorizedAccessException("Access to the path is denied."), @"D:\Clips"), "a denial elsewhere: no guess");
        Assert.Equal("error.diskFull", Key(new IOException("There is not enough space on the disk.", unchecked((int)0x80070070))), "a full disk");
        Assert.Equal("share.err.gone", Key(new FileNotFoundException("Could not find file.")), "a file that is gone");
        Assert.Equal("share.err.offline", Key(new System.Net.Http.HttpRequestException("No such host is known.")), "a site out of reach");
        Assert.Equal("error.generic", Key(new InvalidOperationException("Sequence contains no elements")), "anything else: the fallback");

        string line = UserErrors.Line(new InvalidOperationException("Sequence contains no elements"), "error.generic", "test");
        Assert.Equal(Text.Get("error.generic"), line, "the translated line");
        Assert.True(!line.Contains("Sequence") && line != "error.generic", line);
    });
}
