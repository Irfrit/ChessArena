namespace ChessArena.Tests;

using ChessArena.Application;

public class EloTests
{
    [Fact]
    public void EqualRatings_DrawUnchanged_WinGainsHalfK()
    {
        var (drawA, drawB) = EloCalculator.Calculate(1500, 1500, scoreA: 0.5, kFactor: 32);
        Assert.Equal(1500, drawA);
        Assert.Equal(1500, drawB);

        var (winA, winB) = EloCalculator.Calculate(1500, 1500, scoreA: 1.0, kFactor: 32);
        Assert.Equal(1516, winA);
        Assert.Equal(1484, winB);
    }

    [Fact]
    public void Upset_GainsMoreThanFavorite_AndIsZeroSum()
    {
        var (underdogNew, favLossNew) = EloCalculator.Calculate(1200, 1600, scoreA: 1.0);
        var (favWinNew, underdogLossNew) = EloCalculator.Calculate(1600, 1200, scoreA: 1.0);

        int underdogGain = underdogNew - 1200;
        int favoriteGain = favWinNew - 1600;

        Assert.True(underdogGain > favoriteGain);
        Assert.Equal(1200 + 1600, underdogNew + favLossNew);
        Assert.Equal(1600 + 1200, favWinNew + underdogLossNew);
    }

    [Fact]
    public void TimeControl_ClassifiesCategoriesCorrectly()
    {
        Assert.Equal(
            TimeControlCategory.Bullet,
            new TimeControl(TimeSpan.FromMinutes(1), TimeSpan.Zero).Category
        );
        Assert.Equal(TimeControlCategory.Blitz, TimeControl.Blitz3Plus2.Category);
        Assert.Equal(
            TimeControlCategory.Rapid,
            new TimeControl(TimeSpan.FromMinutes(10), TimeSpan.Zero).Category
        );
        Assert.Equal(
            TimeControlCategory.Classical,
            new TimeControl(TimeSpan.FromMinutes(30), TimeSpan.Zero).Category
        );
    }
}
