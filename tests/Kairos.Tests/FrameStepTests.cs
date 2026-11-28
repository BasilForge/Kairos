using Kairos.Ui.Edit;

namespace Kairos.Tests;

public static class FrameStepTests
{
    [Test]
    public static void One_step_is_one_picture_of_the_clip()
    {
        Assert.True(Math.Abs(EditorViewModel.FrameStep(60) - 1 / 60.0) < 1e-9, "60 fps");
        Assert.True(Math.Abs(EditorViewModel.FrameStep(29.97) - 1 / 29.97) < 1e-9, "29.97 fps");
        Assert.True(Math.Abs(EditorViewModel.FrameStep(0) - 1 / 60.0) < 1e-9, "unknown rate");
    }
}
