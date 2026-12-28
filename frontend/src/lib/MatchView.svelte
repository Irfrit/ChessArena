<script lang="ts">
  import type { Color, Key } from 'chessground/types';
  import ChessBoard from './ChessBoard.svelte';
  import EvalBar from './EvalBar.svelte';
  import type { AuthSession, MatchSummaryDto, PositionEvalDto } from './api';

  interface Props {
    boardOrientation: Color;
    activeBlackName: string;
    activeWhiteName: string;
    materialDiff: number;
    topIsTurn: boolean;
    topLow: boolean;
    blackClockDisplay: string;
    whiteClockDisplay: string;
    showEvalBar: boolean;
    evalData: PositionEvalDto | null;
    evalLoading: boolean;
    activeMatchId: string | null;
    myColor: Color | 'none';
    displayedFen: string;
    displayedLastMove: [Key, Key] | undefined;
    turnColor: Color;
    isReviewing: boolean;
    legalDests: Record<string, string[]>;
    inCheck: boolean;
    checkmate: boolean;
    bothReady: boolean;
    handleHumanMove: (uci: string) => void;
    bottomIsTurn: boolean;
    bottomLow: boolean;
    pendingSummary: MatchSummaryDto | null;
    session: AuthSession | null;
    auth: AuthSession | null;
    haveSnapshot: boolean;
    myReadySide: boolean;
    myReadyClicked: boolean;
    handleReady: () => void;
    copyMatchLink: (kind: 'invite' | 'spectate') => void;
    inviteCopied: boolean;
    handleClaimInvite: () => void;
    inviteBusy: boolean;
    statusText: string;
    tcLabel: string;
    moves: string[];
    moveRows: [string, string][];
    opponentIsBot: boolean;
    confirmAction: 'resign' | 'offer' | null;
    handleResign: () => void;
    drawOfferBy: string | null;
    handleAcceptDraw: () => void;
    handleDeclineDraw: () => void;
    handleOfferDraw: () => void;
    takebackBy: string | null;
    handleAcceptTakeback: () => void;
    handleDeclineTakeback: () => void;
    lastMover: string | null;
    handleOfferTakeback: () => void;
    isFinishedMatch: boolean;
    boardFlipped: boolean;
    goHome: () => void;
    eloById: Record<string, number>;
    eloDelta: (id: string | null) => number | null;
    activeWhiteId: string | null;
    activeBlackId: string | null;
    whiteDisplaySecs: number;
    blackDisplaySecs: number;
    isLiveMatch: boolean;
    replayPly: number | null;
    replayFens: string[];
    stepReplay: (ply: number) => void;
  }

  let {
    boardOrientation,
    activeBlackName,
    activeWhiteName,
    materialDiff,
    topIsTurn,
    topLow,
    blackClockDisplay,
    whiteClockDisplay,
    showEvalBar,
    evalData,
    evalLoading,
    activeMatchId,
    myColor,
    displayedFen,
    displayedLastMove,
    turnColor,
    isReviewing,
    legalDests,
    inCheck,
    checkmate,
    bothReady,
    handleHumanMove,
    bottomIsTurn,
    bottomLow,
    pendingSummary,
    session,
    auth,
    myReadyClicked,
    haveSnapshot,
    myReadySide,
    handleReady,
    copyMatchLink,
    inviteCopied,
    handleClaimInvite,
    inviteBusy,
    statusText,
    tcLabel,
    moves,
    moveRows,
    opponentIsBot,
    confirmAction = $bindable(),
    handleResign,
    drawOfferBy,
    handleAcceptDraw,
    handleDeclineDraw,
    handleOfferDraw,
    takebackBy,
    handleAcceptTakeback,
    handleDeclineTakeback,
    lastMover,
    handleOfferTakeback,
    isFinishedMatch,
    boardFlipped = $bindable(),
    goHome,
    eloById,
    eloDelta,
    activeWhiteId,
    activeBlackId,
    whiteDisplaySecs,
    blackDisplaySecs,
    isLiveMatch,
    replayPly,
    replayFens,
    stepReplay,
  }: Props = $props();

  let movesEl = $state<HTMLDivElement | null>(null);

  // Keep the newest move in view in the history table.
  $effect(() => {
    void moves.length;
    if (movesEl) movesEl.scrollTop = movesEl.scrollHeight;
  });
</script>

  <main class="match-layout">
    <section class="board-col">
      <div class="clock-bar">
        <span>{boardOrientation === 'white' ? activeBlackName : activeWhiteName}{#if (boardOrientation === 'white' ? -materialDiff : materialDiff) > 0}<span class="material">+{boardOrientation === 'white' ? -materialDiff : materialDiff}</span>{/if}</span>
        <span class="clock" class:active-turn={topIsTurn} class:low-time={topLow}>{boardOrientation === 'white' ? blackClockDisplay : whiteClockDisplay}</span>
      </div>

      <div class="board-stage">
        {#if showEvalBar}
          <EvalBar {evalData} loading={evalLoading} orientation={boardOrientation} />
        {/if}
        {#key `${activeMatchId}-${myColor}`}
          <ChessBoard
            fen={displayedFen}
            lastMove={displayedLastMove}
            orientation={boardOrientation}
            {turnColor}
            myColor={isReviewing ? 'none' : myColor}
            legalDests={isReviewing ? {} : legalDests}
            inCheck={inCheck}
            checkmate={checkmate}
            ready={bothReady}
            onMove={handleHumanMove}
          />
        {/key}
      </div>

      <div class="clock-bar">
        <span>{boardOrientation === 'white' ? activeWhiteName : activeBlackName}{#if (boardOrientation === 'white' ? materialDiff : -materialDiff) > 0}<span class="material">+{boardOrientation === 'white' ? materialDiff : -materialDiff}</span>{/if}</span>
        <span class="clock" class:active-turn={bottomIsTurn} class:low-time={bottomLow}>{boardOrientation === 'white' ? whiteClockDisplay : blackClockDisplay}</span>
      </div>
    </section>

    <aside class="panel match-panel">
      <h2>Match</h2>
      {#if pendingSummary?.state === 'WaitingForOpponent'}
        <div class="invite-box">
          {#if session?.id === pendingSummary.creatorPlayerId}
            <strong>Waiting for your opponent…</strong>
            <span class="muted">Share the invite link — the game starts when they claim the open seat.</span>
            <input
              readonly
              value={window.location.href}
              onfocus={(e) => e.currentTarget.select()}
              aria-label="Invite link"
            />
            {#if !myReadyClicked}
              <button class="primary" onclick={handleReady}>I'm Ready</button>
            {:else}
              <span class="muted">You're ready — waiting for opponent…</span>
            {/if}
            <button onclick={() => copyMatchLink('invite')}>
              {inviteCopied ? '✓ Copied!' : 'Copy Invite Link'}
            </button>
          {:else}
            <strong>You've been invited to a friendly game</strong>
            <span class="muted">
              {pendingSummary.whiteName} vs {pendingSummary.blackName} · claim the open seat to play
              (unrated{#if !auth}, anonymously as a guest{/if}).
            </span>
            <button class="primary" onclick={handleClaimInvite} disabled={inviteBusy}>
              {inviteBusy ? 'Joining…' : 'Join Match'}
            </button>
          {/if}
        </div>
      {/if}
      {#if haveSnapshot && myColor !== 'none' && !myReadySide && !myReadyClicked}
        <button class="primary" onclick={handleReady}>I'm Ready</button>
      {:else if haveSnapshot && myColor !== 'none' && myReadyClicked && !myReadySide}
        <div class="info-row muted">You're ready — waiting for opponent…</div>
      {/if}
      <div class="info-row">
        <span class="pill">
          {statusText}
          {#if myColor !== 'none'} · You are <strong>{myColor}</strong>{:else if activeMatchId} · Spectating{/if}
        </span>
      </div>
      <div class="info-row muted">
        {tcLabel} · {moves.length} plies · {turnColor} to move
        {#if inCheck}<span class="check-badge">Check!</span>{/if}
      </div>
      {#if statusText.startsWith('Live') && !bothReady}
        <div class="info-row muted">Waiting for opponent to connect… clocks start when both players are in.</div>
      {/if}
      <div class="info-row">
        <span>⚪ {activeWhiteName}{#if materialDiff > 0}<span class="material">+{materialDiff}</span>{/if} — <span
          class="clock-inline"
          class:active-turn={isLiveMatch && turnColor === 'white'}
          class:low-time={isLiveMatch && turnColor === 'white' && whiteDisplaySecs < 10}
        >{whiteClockDisplay}</span>
        <span class="elo">Elo {eloById[activeWhiteId ?? ''] ?? '—'}</span>{#if eloDelta(activeWhiteId) !== null}<span class="elo-delta" class:pos={(eloDelta(activeWhiteId) ?? 0) > 0} class:neg={(eloDelta(activeWhiteId) ?? 0) < 0}>{(eloDelta(activeWhiteId) ?? 0) > 0 ? '+' : ''}{eloDelta(activeWhiteId)}</span>{/if}</span>
      </div>
      <div class="info-row">
        <span>⚫ {activeBlackName}{#if materialDiff < 0}<span class="material">+{-materialDiff}</span>{/if} — <span
          class="clock-inline"
          class:active-turn={isLiveMatch && turnColor === 'black'}
          class:low-time={isLiveMatch && turnColor === 'black' && blackDisplaySecs < 10}
        >{blackClockDisplay}</span>
        <span class="elo">Elo {eloById[activeBlackId ?? ''] ?? '—'}</span>{#if eloDelta(activeBlackId) !== null}<span class="elo-delta" class:pos={(eloDelta(activeBlackId) ?? 0) > 0} class:neg={(eloDelta(activeBlackId) ?? 0) < 0}>{(eloDelta(activeBlackId) ?? 0) > 0 ? '+' : ''}{eloDelta(activeBlackId)}</span>{/if}</span>
      </div>
      {#if myColor !== 'none' && activeMatchId && statusText.startsWith('Live')}
        <div class="row-actions">
          {#if confirmAction === 'resign'}
            <span>Resign this game?</span>
            <button class="danger" onclick={handleResign}>Yes, resign</button>
            <button onclick={() => (confirmAction = null)}>Cancel</button>
          {:else}
            <button onclick={() => (confirmAction = 'resign')}>Resign</button>
          {/if}

          {#if !opponentIsBot}
            {#if drawOfferBy === myColor}
              <span class="pill">Draw offered — waiting…</span>
            {:else if drawOfferBy && drawOfferBy !== myColor}
              <span>Opponent offers a draw</span>
              <button class="primary" onclick={handleAcceptDraw}>Accept Draw</button>
              <button onclick={handleDeclineDraw}>Decline</button>
            {:else if confirmAction === 'offer'}
              <span>Offer a draw?</span>
              <button class="primary" onclick={handleOfferDraw}>Send offer</button>
              <button onclick={() => (confirmAction = null)}>Cancel</button>
            {:else}
              <button
                onclick={() => (confirmAction = 'offer')}
                disabled={turnColor !== myColor}
                title={turnColor !== myColor ? 'Draw offers are made on your turn' : 'Offer a draw'}
              >
                Offer Draw
              </button>
            {/if}

            {#if takebackBy === myColor}
              <span class="pill">Takeback offered — waiting…</span>
            {:else if takebackBy && takebackBy !== myColor}
              <span>Opponent offers a takeback</span>
              <button class="primary" onclick={handleAcceptTakeback}>Accept Takeback</button>
              <button onclick={handleDeclineTakeback}>Decline</button>
            {:else if lastMover === myColor || (turnColor === myColor && moves.length >= 2)}
              <button onclick={handleOfferTakeback} title="Offer to undo the last move(s)">Takeback</button>
            {/if}
          {/if}
        </div>
      {/if}
      <div class="row-actions">
        {#if activeMatchId && pendingSummary?.state !== 'WaitingForOpponent'}
          <button onclick={() => copyMatchLink('spectate')}>
            {inviteCopied ? '✓ Copied!' : 'Copy Spectate Link'}
          </button>
        {/if}
        {#if isFinishedMatch || myColor === 'none'}
          <button onclick={() => (boardFlipped = !boardFlipped)}>Flip Board</button>
        {/if}
        <button onclick={() => void goHome()}>← Home</button>
      </div>

      {#if showEvalBar && evalData}
        <div class="info-row muted">
          Engine (d{evalData.depth}):
          <strong>
            {evalData.mateIn !== null
              ? evalData.mateIn === 0
                ? 'Checkmate'
                : `${evalData.mateIn > 0 ? 'White' : 'Black'} M${Math.abs(evalData.mateIn)}`
              : `${evalData.scoreCp >= 0 ? '+' : ''}${(evalData.scoreCp / 100).toFixed(2)}`}
          </strong>
          {#if evalData.bestMoveSan} · Best: <code>{evalData.bestMoveSan}</code>{/if}
        </div>
      {/if}

      <hr />

      <div class="row-between">
        <h3>Moves</h3>
        {#if isReviewing}
          <div class="replay-controls">
            <button onclick={() => stepReplay(0)} disabled={(replayPly ?? 0) <= 0} title="Start (Home)">|&lt;</button>
            <button onclick={() => stepReplay((replayPly ?? replayFens.length - 1) - 1)} disabled={(replayPly ?? 0) <= 0} title="Previous (←)">&lt;</button>
            <span class="muted">{replayPly ?? moves.length}/{moves.length}</span>
            <button onclick={() => stepReplay((replayPly ?? 0) + 1)} disabled={(replayPly ?? replayFens.length - 1) >= replayFens.length - 1} title="Next (→)">&gt;</button>
            <button onclick={() => stepReplay(replayFens.length - 1)} disabled={(replayPly ?? replayFens.length - 1) >= replayFens.length - 1} title="End (End)">&gt;|</button>
          </div>
        {/if}
      </div>
      <div class="moves-table-wrap" bind:this={movesEl}>
        {#if moveRows.length === 0}
          <p class="muted">No moves yet.</p>
        {:else}
          <table class="moves-table">
            <thead>
              <tr>
                <th>#</th>
                <th>White</th>
                <th>Black</th>
              </tr>
            </thead>
            <tbody>
              {#each moveRows as [whiteMove, blackMove], i}
                <tr class:last={!isReviewing && i === moveRows.length - 1}>
                  <td class="muted">{i + 1}.</td>
                  <td>
                    {#if isReviewing}
                      <button
                        class="move-btn"
                        class:active={replayPly === i * 2 + 1}
                        onclick={() => stepReplay(i * 2 + 1)}
                      >
                        {whiteMove}
                      </button>
                    {:else}
                      {whiteMove}
                    {/if}
                  </td>
                  <td>
                    {#if isReviewing && blackMove}
                      <button
                        class="move-btn"
                        class:active={replayPly === i * 2 + 2}
                        onclick={() => stepReplay(i * 2 + 2)}
                      >
                        {blackMove}
                      </button>
                    {:else}
                      {blackMove}
                    {/if}
                  </td>
                </tr>
              {/each}
            </tbody>
          </table>
        {/if}
      </div>
    </aside>

  </main>
