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

// In-memory ranked queue that pairs players on the same time control by Elo.
public sealed class MatchmakingService(TimeProvider? timeProvider = null)
{
    private static readonly TimeSpan EntryTtl = TimeSpan.FromMinutes(10);

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly object _lock = new();
    private readonly List<MatchmakingEntry> _queue = [];
    private readonly Dictionary<Guid, (Guid MatchId, DateTimeOffset ExpiresAt)> _results = [];
    private readonly Dictionary<Guid, (Guid PlayerId, DateTimeOffset ExpiresAt)> _owners = [];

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
            foreach (var ticket in _queue)
            {
                if (ticket.PlayerId != entry.PlayerId)
                    continue;
                _owners.Remove(ticket.QueueId);
                _results.Remove(ticket.QueueId);
            }
            _queue.RemoveAll(e => e.PlayerId == entry.PlayerId); // re-queue replaces your ticket
            _owners[entry.QueueId] = (entry.PlayerId, entry.EnqueuedAt + EntryTtl);

            MatchmakingEntry? best = null;
            foreach (var candidate in _queue)
            {
                if (
                    candidate.InitialSeconds != entry.InitialSeconds
                    || candidate.IncrementSeconds != entry.IncrementSeconds
                )
                    continue;
                // Widens the Elo window by 5 points per second waited so players eventually get paired.
                int waitedSeconds = (int)
                    (_time.GetUtcNow() - candidate.EnqueuedAt).TotalSeconds;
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
            Prune();
            var expiresAt = _time.GetUtcNow() + EntryTtl;
            if (_owners.TryGetValue(waitingQueueId, out var owner))
                _owners[waitingQueueId] = (owner.PlayerId, expiresAt);
            _results[waitingQueueId] = (matchId, expiresAt);
        }
    }

    public bool TryGetResult(Guid queueId, out Guid? matchId)
    {
        lock (_lock)
        {
            Prune();
            if (_results.TryGetValue(queueId, out var result))
            {
                matchId = result.MatchId;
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
            _owners.Remove(queueId);
            _queue.RemoveAll(e => e.QueueId == queueId);
            _results.Remove(queueId);
        }
    }

    // Callers must already hold _lock.
    private void Prune()
    {
        var now = _time.GetUtcNow();
        _queue.RemoveAll(e => e.EnqueuedAt < now - EntryTtl);
        RemoveExpired(_owners, now);
        RemoveExpired(_results, now);
    }

    private static void RemoveExpired<T>(
        Dictionary<Guid, (T Value, DateTimeOffset ExpiresAt)> entries,
        DateTimeOffset now
    )
    {
        List<Guid>? expired = null;
        foreach (var (id, entry) in entries)
        {
            if (entry.ExpiresAt <= now)
                (expired ??= []).Add(id);
        }
        if (expired is null)
            return;
        foreach (Guid id in expired)
            entries.Remove(id);
    }

    public bool TryGetOwner(Guid queueId, out Guid playerId)
    {
        lock (_lock)
        {
            Prune();
            if (_owners.TryGetValue(queueId, out var owner))
            {
                playerId = owner.PlayerId;
                return true;
            }
            playerId = Guid.Empty;
            return false;
        }
    }
}
