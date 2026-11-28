using Kairos.App;

namespace Kairos.Tests;

/// <summary>A replay whose pictures stop: built again, then a new engine, then said to the user and tried again; never left dead in silence.</summary>
public static class PictureRestartTests
{
    static readonly DateTime T0 = new(2026, 11, 21, 12, 0, 0, DateTimeKind.Utc);

    [Test]
    public static void Three_stops_are_rebuilt_then_a_new_engine_then_the_user_is_told()
    {
        var restarts = new PictureRestarts();
        var actions = Enumerable.Range(0, 5).Select(i => restarts.Next(T0.AddSeconds(20 * i))).ToList();
        Assert.Equal("Rebuild,Rebuild,Rebuild,NewEngine,Tell", string.Join(",", actions), "each step once, in this order");
        Assert.True(restarts.Dead, "from the telling on the replay counts as not running");
    }

    [Test]
    public static void Half_an_hour_of_pictures_forgives_earlier_stops()
    {
        PictureRestarts ThreeStops()
        {
            var restarts = new PictureRestarts();
            for (int i = 0; i < 3; i++)
                restarts.Next(T0.AddSeconds(20 * i));
            restarts.Healthy(T0.AddMinutes(2));
            return restarts;
        }
        var soon = ThreeStops();
        soon.Healthy(T0.AddMinutes(20));
        Assert.Equal(PictureAction.NewEngine, soon.Next(T0.AddMinutes(21)), "20 minutes of pictures: the three rebuilds still count");
        var later = ThreeStops();
        later.Healthy(T0.AddMinutes(33));
        Assert.Equal(PictureAction.Rebuild, later.Next(T0.AddDays(7)), "after half an hour of pictures a stop is a first one again");
    }

    [Test]
    public static void A_restarted_engine_that_stops_again_tells_at_once()
    {
        var restarts = new PictureRestarts(spent: true);
        Assert.Equal(PictureAction.Tell, restarts.Next(T0), "the engine before it already rebuilt three times and started this one");
        var healed = new PictureRestarts(spent: true);
        healed.Healthy(T0);
        healed.Healthy(T0.AddMinutes(31));
        Assert.Equal(PictureAction.Rebuild, healed.Next(T0.AddHours(3)), "but one that then ran well starts from the beginning");
    }

    [Test]
    public static void After_telling_it_is_tried_again_every_five_minutes_and_said_once()
    {
        var restarts = new PictureRestarts(spent: true);
        Assert.Equal(PictureAction.Tell, restarts.Next(T0), "said");
        Assert.Equal(PictureAction.None, restarts.Next(T0.AddSeconds(10)), "not built again every tick");
        Assert.Equal(PictureAction.Rebuild, restarts.Next(T0.AddMinutes(5)), "five minutes on: one more try");
        Assert.Equal(PictureAction.None, restarts.Next(T0.AddMinutes(5).AddSeconds(15)), "which did not help: wait again");
        Assert.Equal(PictureAction.Rebuild, restarts.Next(T0.AddMinutes(10)), "and so on: never left for good");
        Assert.True(restarts.Dead, "all the while the replay is said to be off");
    }

    [Test]
    public static void Pictures_that_come_back_clear_the_error_at_once_and_a_new_stop_is_not_said_twice()
    {
        var restarts = new PictureRestarts(spent: true);
        restarts.Next(T0);
        restarts.Healthy(T0.AddMinutes(6));
        Assert.True(!restarts.Dead, "pictures again: the replay runs");
        Assert.True(restarts.Next(T0.AddMinutes(8)) != PictureAction.Tell, "a stop soon after is not a second toast");
        Assert.True(restarts.Dead, "but it is off again");
    }
}
