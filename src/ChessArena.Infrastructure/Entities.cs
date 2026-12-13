using ChessArena.Application;
using ChessArena.Domain;

namespace ChessArena.Infrastructure;

public enum MatchLifecycleState : byte
{
    Queued,
    InProgress,
    Completed,
    Aborted,
    WaitingForOpponent,
}

public sealed class PlayerEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public bool Isbot { get; set; }
    public string? DockerImageTag { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<PlayerRatingEntity> Rating { get; set; } = [];

    public string? PasswordHash { get; set; }
    public Guid? OwnerPlayerId { get; set; }

    public string? Description { get; set; }
}

public sealed class PlayerRatingEntity
{
    public Guid Id { get; set; }
    public Guid PlayerId { get; set; }
    public TimeControlCategory Category { get; set; }
    public int Elo { get; set; } = 1200;
    public int Wins { get; set; } = 0;
    public int Draws { get; set; } = 0;
    public int Losses { get; set; } = 0;
    public PlayerEntity Player { get; set; } = null!;
}

public sealed class MatchEntity
{
    public Guid Id { get; set; }
    public Guid WhitePlayerId { get; set; }
    public Guid BlackPlayerId { get; set; }
    public TimeControlCategory Category { get; set; }
    public int InitialSecond { get; set; }
    public int IncrementSeconds { get; set; }
    public MatchLifecycleState State { get; set; }
    public GameStatus Outcome { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }
    public List<MoveEntity> Moves { get; set; } = [];

    public bool IsRanked { get; set; } = true;
    public Guid? CreatorPlayerId { get; set; }
}

public sealed class MoveEntity
{
    public long Id { get; set; }
    public Guid MatchId { get; set; }
    public int Ply { get; set; }
    public ushort RawMove { get; set; }
    public MatchEntity Match { get; set; } = null!;
}
