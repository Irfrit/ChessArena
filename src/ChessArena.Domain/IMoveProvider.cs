namespace ChessArena.Domain;

// Strategy pattern: implemented by BuiltInEnginePlayer, UciDockerBotPlayer, and HumanMoveProvider.
public interface IMoveProvider
{
    Task<Move> GetBestMoveAsync(
        Board board,
        ReadOnlyMemory<ulong> positionHistory,
        TimeSpan remainingTime,
        TimeSpan increment,
        CancellationToken ct = default
    );
}
