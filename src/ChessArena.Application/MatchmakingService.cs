namespace ChessArena.Application;

public sealed record MatchmakingEntry(
    Guid QueueId,
    Guid PlayerId,
    string Name,
    int InitialSeconds,
    int IncrementSeconds,
    DateTimeOffset EnqueuedAt,
    int Elo = 1200
);

public sealed record MatchmakingPairing(MatchmakingEntry Waiting, MatchmakingEntry NewArrival);

public sealed class MatchmakingService
{
    private static readonly TimeSpan EntryTtl = TimeSpan.FromMinutes(10);

    private readonly object _lock = new();
    private readonly List<MatchmakingEntry> _queue = [];
    private readonly Dictionary<Guid, Guid> _results = []; // queueId -> matchId

    public int WaitingCount
    {
        get
        {
            lock (_lock)
            {
                Prune();
                return _queue.Count;
            }
        }
    }

    public MatchmakingPairing? Enqueue(MatchmakingEntry entry)
    {
        lock (_lock)
        {
            Prune();
            _queue.RemoveAll(e => e.PlayerId == entry.PlayerId); // re-queue replaces your ticket

            MatchmakingEntry? best = null;
            foreach (var candidate in _queue)
            {
                if (
                    candidate.InitialSeconds != entry.InitialSeconds
                    || candidate.IncrementSeconds != entry.IncrementSeconds
                )
                    continue;
                // Lichess-style only pair witihng the elo window that widens the logner they've waited
                int waitedSeconds = (int)
                    (DateTimeOffset.UtcNow - candidate.EnqueuedAt).TotalSeconds;
                int EloWindow = 100 + waitedSeconds * 5;
                if (Math.Abs(candidate.Elo - entry.Elo) > EloWindow)
                    continue;
                if (
                    best is null
                    || Math.Abs(candidate.Elo - entry.Elo) < Math.Abs(best.Elo - entry.Elo)
                )
                    best = candidate;
            }

            if (best is null)
            {
                _queue.Add(entry);
                return null;
            }

            _queue.Remove(best);
            return new MatchmakingPairing(best, entry);
        }
    }

    public void RecordResult(Guid waitingQueueId, Guid matchId)
    {
        lock (_lock)
        {
            _results[waitingQueueId] = matchId;
        }
    }

    public bool TryGetResult(Guid queueId, out Guid? matchId)
    {
        lock (_lock)
        {
            if (_results.TryGetValue(queueId, out Guid id))
            {
                matchId = id;
                return true;
            }
            matchId = null;
            return false;
        }
    }

    public bool IsWaiting(Guid queueId)
    {
        lock (_lock)
        {
            Prune();
            return _queue.Any(e => e.QueueId == queueId);
        }
    }

    public void Cancel(Guid queueId)
    {
        lock (_lock)
        {
            _queue.RemoveAll(e => e.QueueId == queueId);
            _results.Remove(queueId);
        }
    }

    // Callers must already hold _lock.
    private void Prune()
    {
        var cutoff = DateTimeOffset.UtcNow - EntryTtl;
        _queue.RemoveAll(e => e.EnqueuedAt < cutoff);
    }
}
