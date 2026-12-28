using ChessArena.Domain;
using ChessArena.Infrastructure;
using Microsoft.AspNetCore.SignalR;

namespace ChessArena.Api;

// SignalR rooms keyed by matchId: supports live spectating and authenticated human move submission.
public sealed class GameHub(
    ActiveMatchRegistry registry,
    AuthService auth,
    IHubContext<GameHub> hubContext,
    ILogger<GameHub> logger
) : Hub
{
    // Budget for a submission that arrives just before the turn flips to the submitter.
    private static readonly TimeSpan TurnWaitTimeout = TimeSpan.FromSeconds(2);

    public async Task JoinMatch(Guid matchId, string? token = null)
    {
        await Groups.AddToGroupAsync(Context.ConnectionId, matchId.ToString());

        Guid? playerId = null;
        if (!string.IsNullOrWhiteSpace(token))
        {
            try
            {
                playerId = auth.ValidateToken(token)?.PlayerId;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or FormatException)
            {
                // Spectator or invalid token: not a player-ready signal.
            }
        }

        // Snapshots come from the cache built on the game thread — hub threads never
        // read the live board (that was the corruption race).
        if (registry.TryGet(matchId, out var active) && active?.GetCachedSnapshot() is not null)
        {
            if (playerId is Guid pid)
                MarkReady(active!, pid);
            if (active!.GetLiveSnapshot() is { } snapshot)
                await Clients.Caller.SendAsync("MatchState", snapshot);
            return;
        }

        // The worker may still be queued behind other games. Do not hold the hub
        // invocation open or give up after a fixed poll budget: deliver the snapshot
        // and ready signal as soon as the match is registered.
        string connectionId = Context.ConnectionId;
        CancellationToken aborted = Context.ConnectionAborted;
        _ = DeliverWhenRegisteredAsync(matchId, connectionId, playerId, aborted);
    }

    private async Task DeliverWhenRegisteredAsync(
        Guid matchId,
        string connectionId,
        Guid? playerId,
        CancellationToken ct
    )
    {
        try
        {
            ActiveMatch active = await registry.WaitForMatchAsync(matchId, ct);
            if (playerId is Guid pid)
                MarkReady(active, pid);
            if (active.GetLiveSnapshot() is { } snapshot)
                await hubContext.Clients.Client(connectionId).SendAsync("MatchState", snapshot, ct);
        }
        catch (OperationCanceledException)
        {
            // Client disconnected/rejoined while waiting — nothing to send.
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Deferred JoinMatch failed for {MatchId}.", matchId);
        }
    }

    private static void MarkReady(ActiveMatch active, Guid playerId)
    {
        bool newlyReady = false;
        if (playerId == active.WhitePlayerId)
            newlyReady = active.WhiteHuman?.MarkReady() ?? false;
        else if (playerId == active.BlackPlayerId)
            newlyReady = active.BlackHuman?.MarkReady() ?? false;

        if (newlyReady)
        {
            lock (active.Session.BoardLock)
                active.RefreshSnapshot();
        }
    }

    public Task LeaveMatch(Guid matchId) =>
        Groups.RemoveFromGroupAsync(Context.ConnectionId, matchId.ToString());

    public async Task<bool> SubmitMove(Guid matchId, string uci, string token)
    {
        if (!TryResolvePlayer(matchId, token, out var active, out var myColor) || active is null)
            return false;

        // SubmitMove's ack returns as soon as the provider's TCS completes, which is
        // before GameSession applies the move and flips SideToMove. A fast opponent
        // submission can therefore arrive while the board still shows the previous
        // side to move. Await the turn-flip event (instead of polling) so the UCI is
        // parsed against the post-move board, not the stale one.
        using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(
            Context.ConnectionAborted
        );
        waitCts.CancelAfter(TurnWaitTimeout);
        try
        {
            await active.Session.WaitForTurnAsync(myColor, waitCts.Token);
        }
        catch (OperationCanceledException)
        {
            return false; // turn never reached this player within the budget (or disconnect)
        }

        var human = myColor == Color.White ? active.WhiteHuman : active.BlackHuman;
        if (human is null)
            return false;

        Move? parsed;
        lock (active.Session.BoardLock)
        {
            if (
                active.Session.Status != GameStatus.InProgress
                || active.Session.Board.SideToMove != myColor
            )
                return false;
            parsed = UciProtocol.ParseUci(uci, active.Session.Board);
        }
        if (parsed is null)
            return false;

        return human.TrySubmitMove(parsed.Value);
    }

    private bool TryResolvePlayer(
        Guid matchId,
        string token,
        out ActiveMatch? active,
        out Color color
    )
    {
        active = null;
        color = default;
        try
        {
            var user = auth.ValidateToken(token);
            if (user is null || !registry.TryGet(matchId, out active) || active is null)
                return false;
            bool isWhite = user.Value.PlayerId == active.WhitePlayerId;
            bool isBlack = user.Value.PlayerId == active.BlackPlayerId;
            if (!isWhite && !isBlack)
                return false;
            color = isWhite ? Color.White : Color.Black;
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or FormatException)
        {
            return false;
        }
    }

    public Task<bool> Resign(Guid matchId, string token) =>
        Task.FromResult(
            TryResolvePlayer(matchId, token, out var active, out var color)
                && active!.Session.TryResign(color)
        );

    public async Task<bool> OfferDraw(Guid matchId, string token)
    {
        if (!TryResolvePlayer(matchId, token, out var active, out var color))
            return false;
        // Bots cannot respond to draw offers.
        if ((color == Color.White ? active!.BlackHuman : active!.WhiteHuman) is null)
            return false;
        bool ok = active!.Session.TryOfferDraw(color);
        if (ok)
            await Clients
                .Group(matchId.ToString())
                .SendAsync("DrawOffered", new OfferEventPayload(matchId, color.ToString()));
        return ok;
    }

    public Task<bool> AcceptDraw(Guid matchId, string token) =>
        Task.FromResult(
            TryResolvePlayer(matchId, token, out var active, out var color)
                && active!.Session.TryAcceptDraw(color)
        );

    public async Task<bool> DeclineDraw(Guid matchId, string token)
    {
        if (!TryResolvePlayer(matchId, token, out var active, out var color))
            return false;
        bool ok = active!.Session.TryDeclineDraw(color);
        if (ok)
            await Clients
                .Group(matchId.ToString())
                .SendAsync("DrawOfferDeclined", new OfferEventPayload(matchId, color.ToString()));
        return ok;
    }

    public async Task<bool> OfferTakeback(Guid matchId, string token)
    {
        if (!TryResolvePlayer(matchId, token, out var active, out var color))
            return false;
        // Bots cannot respond to takeback offers.
        if ((color == Color.White ? active!.BlackHuman : active!.WhiteHuman) is null)
            return false;
        bool ok = active!.Session.TryOfferTakeback(color);
        if (ok)
            await Clients
                .Group(matchId.ToString())
                .SendAsync("TakebackOffered", new OfferEventPayload(matchId, color.ToString()));
        return ok;
    }

    public Task<bool> AcceptTakeback(Guid matchId, string token) =>
        Task.FromResult(
            TryResolvePlayer(matchId, token, out var active, out var color)
                && active!.Session.TryAcceptTakeback(color)
        );

    public async Task<bool> DeclineTakeback(Guid matchId, string token)
    {
        if (!TryResolvePlayer(matchId, token, out var active, out var color))
            return false;
        bool ok = active!.Session.TryDeclineTakeback(color);
        if (ok)
            await Clients
                .Group(matchId.ToString())
                .SendAsync("TakebackDeclined", new OfferEventPayload(matchId, color.ToString()));
        return ok;
    }
}
