namespace ChessArena.Tests;

using ChessArena.Application;
using ChessArena.Domain;
using Xunit;

public class HumanMoveProviderTests
{
    private static Move E2E4 =>
        new((int)Square.E2, (int)Square.E4, MoveFlags.DoublePawnPush);

    [Fact]
    public async Task DuplicateSubmitSameMove_IsIdempotent_AndConsumedOnce()
    {
        var provider = new HumanMoveProvider();

        // First submit arrives before the session is waiting (buffered).
        Assert.True(provider.TrySubmitMove(E2E4));
        // A retry of the very same move (double-click / resync race) must not be rejected.
        Assert.True(provider.TrySubmitMove(E2E4));

        var got = await provider.GetBestMoveAsync(
            Board.FromFen(),
            ReadOnlyMemory<ulong>.Empty,
            TimeSpan.FromMinutes(1),
            TimeSpan.Zero
        );
        Assert.Equal(E2E4, got);
    }

    [Fact]
    public void SubmitDifferentMoveWhileBuffered_IsRejected()
    {
        var provider = new HumanMoveProvider();
        var other = new Move((int)Square.D2, (int)Square.D4, MoveFlags.DoublePawnPush);

        Assert.True(provider.TrySubmitMove(E2E4));
        Assert.False(provider.TrySubmitMove(other));
    }
}
