using System.Collections.Concurrent;
using ChessArena.Domain;

namespace ChessArena.Application;

public enum PlayerKind : byte
{
    BuiltInEngine,
    DockerBot,
    Human,
}

public sealed record PlayerSpec(PlayerKind Kind, string? DockerImageTag = null, int MaxDepth = 6);

// Application defines the interface, Infrastructure implements it with Docker (Dependency Inversion).
public interface IUciBotFactory
{
    public IMoveProvider Create(string dockerImageTag);
}

public interface IMoveProviderFactory
{
    public IMoveProvider Create(PlayerSpec player);
    public void Release(IMoveProvider provider);
}

public sealed class MoveProviderFactory(IUciBotFactory uciBotFactory) : IMoveProviderFactory
{
    private const int MaxPooledEngines = 8;
    private readonly ConcurrentBag<BuiltInEnginePlayer> _enginePool = [];

    public IMoveProvider Create(PlayerSpec spec)
    {
        switch (spec.Kind)
        {
            case PlayerKind.BuiltInEngine:
                if (_enginePool.TryTake(out BuiltInEnginePlayer? pooled))
                {
                    pooled.Configure(spec.MaxDepth);
                    return pooled;
                }
                return new BuiltInEnginePlayer(spec.MaxDepth);
            case PlayerKind.DockerBot:
                if (string.IsNullOrWhiteSpace(spec.DockerImageTag))
                {
                    throw new ArgumentException("DockerImageTag is required.", nameof(spec));
                }
                return uciBotFactory.Create(spec.DockerImageTag);
            case PlayerKind.Human:
                // throw new NotSupportedException("Human provide is not wired yet");
                return new HumanMoveProvider();
            default:
                throw new ArgumentOutOfRangeException(nameof(spec.Kind));
        }
    }

    public void Release(IMoveProvider provider)
    {
        if (provider is not BuiltInEnginePlayer engine || _enginePool.Count >= MaxPooledEngines)
            return;

        engine.ResetTranspositionTable();
        _enginePool.Add(engine);
    }
}
