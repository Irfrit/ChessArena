using ChessArena.Domain;
using ChessArena.Infrastructure;
using Microsoft.AspNetCore.SignalR;

namespace ChessArena.Api;

// SignalR rooms keyed by matchId: supports live spectating and authenticated human move submission.
public sealed class GameHub(ActiveMatchRegistry registry, AuthService auth) : Hub
{
    // Budget for a submission that arrives just before the turn flips to the submitter.
    private static readonly TimeSpan TurnWaitTimeout = TimeSpan.FromSeconds(2);

    public async Task JoinMatch(Guid matchId, string? token = null)
    {
        await Groups.AddToGroupAsync(Context.ConnectionId, matchId.ToString());

        // The worker registers the match asynchronously after dequeuing the job, so a
        // fast joiner may arrive before registration. Wait briefly for it — the client's
        // invoke() simply completes when this handler returns, snapshot included.
        // Snapshots come from the cache built on the game thread — hub threads never
        // read the live board (that was the corruption race).
        try
        {
            ActiveMatch? active = null;
            for (int i = 0; i < 100; i++)
            {
                if (registry.TryGet(matchId, out active) && active?.GetCachedSnapshot() is not null)
                    break;
                await Task.Delay(50, Context.ConnectionAborted);
            }

            if (active?.GetCachedSnapshot() is { } snapshot)
                await Clients.Caller.SendAsync("MatchState", snapshot);

            if (!string.IsNullOrWhiteSpace(token) && active is not null)
            {
                try
                {
                    var user = auth.ValidateToken(token);
                    if (user is not null)
                    {
                        if (user.Value.PlayerId == active.WhitePlayerId)
                            active.WhiteHuman?.MarkReady();
                        else if (user.Value.PlayerId == active.BlackPlayerId)
                            active.BlackHuman?.MarkReady();
                    }
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or FormatException)
                {
                    // Spectator or invalid token: not a player-ready signal.
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Client disconnected/rejoined while waiting — nothing to send.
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
