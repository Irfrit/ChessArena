using ChessArena.Domain;

namespace ChessArena.Application;

// Bridges SignalR move submissions into GameSession via a TaskCompletionSource.
public sealed class HumanMoveProvider : IMoveProvider
{
    private readonly object _gate = new();
    private TaskCompletionSource<Move>? _pending;
    private Move? _buffered;

    public bool TrySubmitMove(Move move)
    {
        lock (_gate)
        {
            if (_pending is not null)
            {
                var tcs = _pending;
                _pending = null;
                return tcs.TrySetResult(move);
            }

            // No waiter yet: GameSession may not have reached this player's
            // GetBestMoveAsync call (e.g. a submission that lands in the window
            // between the opponent's move being applied and the loop advancing).
            // Buffer the move so the next GetBestMoveAsync returns it immediately
            // instead of rejecting a submission the hub already validated.
            if (_buffered is null || _buffered.Value == move)
            {
                _buffered = move;
                return true;
            }

            return false; // a move is already queued for the next turn
        }
    }

    public async Task<Move> GetBestMoveAsync(
        Board board,
        ReadOnlyMemory<ulong> positionHistory,
        TimeSpan remainingTime,
        TimeSpan increment,
        CancellationToken ct = default
    )
    {
        TaskCompletionSource<Move> tcs;
        lock (_gate)
        {
            if (_buffered is { } buffered)
            {
                _buffered = null;
                if (ct.IsCancellationRequested)
                    ct.ThrowIfCancellationRequested();
                return buffered;
            }

            tcs = new TaskCompletionSource<Move>(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            _pending = tcs;
        }

        using var reg = ct.Register(() =>
        {
            lock (_gate)
            {
                if (ReferenceEquals(_pending, tcs))
                    _pending = null;
            }
            tcs.TrySetCanceled(ct);
        });

        try
        {
            return await tcs.Task;
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_pending, tcs))
                    _pending = null;
            }
        }
    }

    public void ClearBufferedMove()
    {
        lock (_gate)
        {
            _buffered = null;
        }
    }

    // Clocks stay paused until GameHub.JoinMatch marks this player ready.
    private readonly TaskCompletionSource _ready = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );

    public bool MarkReady() => _ready.TrySetResult();

    public Task WaitReadyAsync(CancellationToken ct) => _ready.Task.WaitAsync(ct);

    public bool IsReady => _ready.Task.IsCompleted;
}
