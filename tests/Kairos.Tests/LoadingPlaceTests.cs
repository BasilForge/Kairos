using Kairos.App;

namespace Kairos.Tests;

/// <summary>The window's place the engine draws its loading screen at: kept as the window closed, nothing from a damaged file.</summary>
public static class LoadingPlaceTests
{
    [Test]
    public static void The_place_survives_a_round_trip_and_a_damaged_file_gives_none()
    {
        string path = Path.Combine(Path.GetTempPath(), "kairos-loading-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var place = new LoadingPlace(120, 80, 1650, 1050, 1.5, true);
            place.Save(path);
            Assert.Equal(place, LoadingPlace.Load(path), "the same place, scale and side");
            File.WriteAllText(path, "{ broken");
            Assert.Equal(null, LoadingPlace.Load(path), "damaged: no loading screen");
            new LoadingPlace(0, 0, 0, 700, 1, false).Save(path);
            Assert.Equal(null, LoadingPlace.Load(path), "no width: none");
            Assert.Equal(null, LoadingPlace.Load(path + ".missing"), "never closed yet: none");
        }
        finally
        {
            File.Delete(path);
        }
    }
}
