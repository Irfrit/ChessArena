namespace ChessArena.Tests;

using ChessArena.Application;
using ChessArena.Domain;

public class ApplicationServicesTests
{
    private sealed class FakeUciBotFactory : IUciBotFactory
    {
        public string? LastImageTag { get; private set; }

        public IMoveProvider Create(string dockerImageTag)
        {
            LastImageTag = dockerImageTag;
            return new BuiltInEnginePlayer(maxDepth: 2);
        }
    }

    [Fact]
    public void MoveProviderFactory_CreatesBuiltInAndDelegatesDockerToInjectedFactory()
    {
        var fakeUci = new FakeUciBotFactory();
        IMoveProviderFactory factory = new MoveProviderFactory(fakeUci);

        IMoveProvider builtIn = factory.Create(
            new PlayerSpec(PlayerKind.BuiltInEngine, MaxDepth: 4)
        );
        Assert.IsType<BuiltInEnginePlayer>(builtIn);

        IMoveProvider bot = factory.Create(
            new PlayerSpec(PlayerKind.DockerBot, DockerImageTag: "bot:v1")
        );
        Assert.NotNull(bot);
        Assert.Equal("bot:v1", fakeUci.LastImageTag);

        Assert.Throws<ArgumentException>(() =>
            factory.Create(new PlayerSpec(PlayerKind.DockerBot, DockerImageTag: "   "))
        );
    }

    [Fact]
    public void MoveProviderFactory_ReusesReleasedBuiltInEngineInstances()
    {
        IMoveProviderFactory factory = new MoveProviderFactory(new FakeUciBotFactory());
        var spec = new PlayerSpec(PlayerKind.BuiltInEngine, MaxDepth: 3);

        var first = (BuiltInEnginePlayer)factory.Create(spec);
        factory.Release(first);
        var second = (BuiltInEnginePlayer)factory.Create(spec);

        Assert.Same(first, second);
    }

    [Fact]
    public async Task MatchQueue_PreservesFifoOrder_AndAppliesBackpressureWhenFull()
    {
        var queue = new MatchQueue(capacity: 1);
        var spec = new PlayerSpec(PlayerKind.BuiltInEngine);
        var job1 = new MatchJob(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            spec,
            spec,
            TimeControl.Blitz3Plus2
        );
        var job2 = new MatchJob(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            spec,
            spec,
            TimeControl.Blitz3Plus2
        );

        await queue.EnqueueAsync(job1);

        // Queue is now full (capacity 1), so enqueuing job2 waits asynchronously until job1 is read
        Task enqueueSecond = queue.EnqueueAsync(job2).AsTask();
        Assert.False(enqueueSecond.IsCompleted);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var received = new List<Guid>();
        await foreach (MatchJob item in queue.ReadAllAsync(cts.Token))
        {
            received.Add(item.MatchId);
            if (received.Count == 2)
                break;
        }

        await enqueueSecond;
        Assert.Equal([job1.MatchId, job2.MatchId], received);
    }

    [Fact]
    public void LeaderboardService_RanksFiltersAndGroupsWithLinq()
    {
        var ratings = new[]
        {
            new PlayerRatingSnapshot(
                Guid.NewGuid(),
                "Inactive",
                false,
                TimeControlCategory.Blitz,
                2500,
                0,
                0,
                0
            ),
            new PlayerRatingSnapshot(
                Guid.NewGuid(),
                "Alice",
                false,
                TimeControlCategory.Blitz,
                1800,
                5,
                1,
                2
            ),
            new PlayerRatingSnapshot(
                Guid.NewGuid(),
                "StockBot",
                true,
                TimeControlCategory.Blitz,
                1800,
                9,
                0,
                1
            ),
            new PlayerRatingSnapshot(
                Guid.NewGuid(),
                "RapidPro",
                false,
                TimeControlCategory.Rapid,
                2100,
                10,
                0,
                0
            ),
        };

        var blitzAll = LeaderboardService.GetTopPlayers(ratings, TimeControlCategory.Blitz);
        Assert.Equal(2, blitzAll.Count); // Inactive excluded (0 games), RapidPro excluded (wrong category)
        Assert.Equal("StockBot", blitzAll[0].Name); // tie-broken by Wins (9 > 5)
        Assert.Equal(1, blitzAll[0].Rank);
        Assert.Equal("Alice", blitzAll[1].Name);
        Assert.Equal(2, blitzAll[1].Rank);

        var botsOnly = LeaderboardService.GetTopPlayers(
            ratings,
            TimeControlCategory.Blitz,
            botsOnly: true
        );
        Assert.Single(botsOnly);
        Assert.Equal("StockBot", botsOnly[0].Name);

        var summaries = LeaderboardService.GetCategorySummaries(ratings);
        Assert.Equal(2, summaries.Count);
        Assert.Equal(TimeControlCategory.Blitz, summaries[0].Category);
        Assert.Equal(2, summaries[0].ActivePlayers);
        Assert.Equal(1800.0, summaries[0].AverageElo);
        Assert.Equal(TimeControlCategory.Rapid, summaries[1].Category);
        Assert.Equal(2100, summaries[1].TopElo);
    }
}
