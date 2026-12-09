namespace ChessArena.Application;

public enum TimeControlCategory : byte
{
    Bullet,
    Blitz,
    Rapid,
    Classical,
}

public readonly record struct TimeControl(TimeSpan InitialTime, TimeSpan Increment)
{
    public TimeControlCategory Category =>
        (InitialTime.TotalSeconds + 40 * Increment.TotalSeconds) switch
        {
            < 180 => TimeControlCategory.Bullet,
            < 600 => TimeControlCategory.Blitz,
            < 1800 => TimeControlCategory.Rapid,
            _ => TimeControlCategory.Classical,
        };

    public static readonly TimeControl Bullet1Plus0 = new(
        TimeSpan.FromMinutes(1),
        TimeSpan.FromSeconds(0)
    );
    public static readonly TimeControl Blitz3Plus2 = new(
        TimeSpan.FromMinutes(3),
        TimeSpan.FromSeconds(2)
    );
    public static readonly TimeControl Rapid10Plus0 = new(
        TimeSpan.FromMinutes(10),
        TimeSpan.FromSeconds(0)
    );
    public static readonly TimeControl Classical30Plus0 = new(
        TimeSpan.FromMinutes(30),
        TimeSpan.FromSeconds(0)
    );
}
