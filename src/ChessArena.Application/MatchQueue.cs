namespace ChessArena.Application;

using System.Threading.Channels;

public sealed record MatchJob(
    Guid MatchId,
    Guid WhitePlayerId,
    Guid BlackPlayerId,
    PlayerSpec White,
    PlayerSpec Black,
    TimeControl TimeControl
);

public interface IMatchQueue
{
    ValueTask EnqueueAsync(MatchJob job, CancellationToken ct = default);
    IAsyncEnumerable<MatchJob> ReadAllAsync(CancellationToken ct = default);
}

public sealed class MatchQueue : IMatchQueue
{
    private readonly Channel<MatchJob> _channel;

    public MatchQueue(int capacity = 256)
    {
        _channel = Channel.CreateBounded<MatchJob>(
            new BoundedChannelOptions(capacity) { FullMode = BoundedChannelFullMode.Wait }
        );
    }

    public ValueTask EnqueueAsync(MatchJob job, CancellationToken ct = default) =>
        _channel.Writer.WriteAsync(job, ct);

    public IAsyncEnumerable<MatchJob> ReadAllAsync(CancellationToken ct = default) =>
        _channel.Reader.ReadAllAsync(ct);
}
