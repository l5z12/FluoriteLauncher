using Fluorite.Core.Launch;

namespace Fluorite.Core.Tests;

public class OccupancyTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset At(int minutes) => T0.AddMinutes(minutes);

    [Fact]
    public void OneGame_CountsItsWholeTime_AndIsTheLastOut()
    {
        var place = new Occupancy<object>();
        var game = new object();

        Assert.Empty(place.Enter("survival", game, At(0)));
        Assert.Equal((TimeSpan.FromMinutes(30), At(0)), place.Leave("survival", game, At(30)));
    }

    [Theory]
    [InlineData(true)] // The first to start leaves first.
    [InlineData(false)] // The second leaves first.
    public void GamesSideBySide_CountTheirTimeOnce(bool firstLeavesFirst)
    {
        var place = new Occupancy<object>();
        object a = new(), b = new();
        place.Enter("survival", a, At(0));
        Assert.Same(a, Assert.Single(place.Enter("SURVIVAL", b, At(10)))); // One folder, however it's written.

        var (early, late) = firstLeavesFirst ? (a, b) : (b, a);
        var first = place.Leave("survival", early, At(40));
        var last = place.Leave("survival", late, At(60));

        Assert.Equal(TimeSpan.FromMinutes(40), first.Used);
        Assert.Null(first.FirstStart); // A game is still running: no backup yet.
        Assert.Equal(TimeSpan.FromMinutes(20), last.Used);
        Assert.Equal(At(0), last.FirstStart); // Back up what both saved.
        Assert.Equal(TimeSpan.FromMinutes(60), first.Used + last.Used); // An hour of play, not 40 + 60 minutes.
    }

    [Fact]
    public void AfterEveryGameLeft_TheNextStartsAfresh()
    {
        var place = new Occupancy<object>();
        object a = new(), b = new();
        place.Enter("survival", a, At(0));
        place.Leave("survival", a, At(10));

        Assert.Empty(place.Enter("survival", b, At(50)));
        Assert.Equal((TimeSpan.FromMinutes(5), At(50)), place.Leave("survival", b, At(55)));
    }

    [Fact]
    public void AGameThatNeverStarted_ChangesNothing()
    {
        var place = new Occupancy<object>();
        object a = new(), stranger = new();
        place.Enter("survival", a, At(0));

        Assert.Equal((TimeSpan.Zero, (DateTimeOffset?)null), place.Leave("survival", stranger, At(5)));
        Assert.Equal((TimeSpan.Zero, (DateTimeOffset?)null), place.Leave("creative", a, At(5)));
        Assert.Equal((TimeSpan.FromMinutes(10), At(0)), place.Leave("survival", a, At(10)));
    }
}
