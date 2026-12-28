<script lang="ts">
  import { onMount } from 'svelte';
  import { Chessground } from 'chessground';
  import type { Api } from 'chessground/api';
  import type { Color, Dests, Key } from 'chessground/types';
  import 'chessground/assets/chessground.base.css';
  import 'chessground/assets/chessground.brown.css';
  import 'chessground/assets/chessground.cburnett.css';

  let {
    fen,
    lastMove = undefined,
    orientation = 'white',
    turnColor = 'white',
    myColor = 'none',
    legalDests = {},
    inCheck = false,
    checkmate = false,
    ready = true,
    onMove,
  }: {
    fen: string;
    lastMove?: [Key, Key];
    orientation?: Color;
    turnColor?: Color;
    myColor?: Color | 'none';
    legalDests?: Record<string, string[]>;
    inCheck?: boolean;
    checkmate?: boolean;
    ready?: boolean;
    onMove?: (uci: string) => void;
  } = $props();

  let container: HTMLDivElement;
  let cg: Api | null = null;

  function toDestsMap(raw: Record<string, string[]>): Dests {
    const map: Dests = new Map();
    for (const [from, tos] of Object.entries(raw)) {
      map.set(from as Key, tos as Key[]);
    }
    return map;
  }

  // Lichess-like glide: longer moves take a bit longer to slide across the board.
  function animDurationForMove(mv?: [Key, Key]): number {
    if (!mv) return 150;
    const df = Math.abs(mv[0][0].charCodeAt(0) - mv[1][0].charCodeAt(0));
    const dr = Math.abs(Number(mv[0][1]) - Number(mv[1][1]));
    return Math.min(340, 150 + Math.max(df, dr) * 35);
  }

  let promoMove = $state<[Key, Key] | null>(null);

  function handleUserMove(orig: Key, dest: Key) {
    if (!onMove) return;
    const piece = cg?.state.pieces.get(dest);
    const isPromo = piece?.role === 'pawn' && (dest[1] === '8' || dest[1] === '1');
    if (isPromo) {
      // Pause for promotion choice: revert to the pre-move position (fen prop
      // has not updated yet) and let the player pick Q/R/B/N.
      promoMove = [orig, dest];
      cg?.set({ fen });
      cg?.selectSquare(null);
      return;
    }
    onMove(`${orig}${dest}`);
  }

  function promoStyle(): string {
    const dest = promoMove![1];
    const file = dest.charCodeAt(0) - 97;
    const rank = Number(dest[1]) - 1;
    const col = orientation === 'white' ? file : 7 - file;
    const rowFromTop = orientation === 'white' ? 7 - rank : rank;
    const extendDown = rowFromTop < 4;
    const left = `${(col + 0.5) * 12.5}%`;
    const top = extendDown ? `${rowFromTop * 12.5}%` : `${(rowFromTop + 1) * 12.5}%`;
    const transform = extendDown ? 'translate(-50%, 0)' : 'translate(-50%, -100%)';
    return `left:${left};top:${top};transform:${transform}`;
  }

  function choosePromotion(suffix: string) {
    if (!promoMove || !onMove) return;
    const [from, to] = promoMove;
    promoMove = null;
    onMove(`${from}${to}${suffix}`);
  }

  onMount(() => {
    cg = Chessground(container, {
      fen,
      orientation,
      turnColor,
      check: inCheck ? turnColor : false,
      highlight: { lastMove: true, check: true },
      coordinates: true,
      animation: { enabled: true, duration: 150 },
      movable: {
        free: false,
        color: myColor === 'none' ? undefined : myColor,
        dests: toDestsMap(legalDests),
        events: { after: handleUserMove },
      },
      premovable: { enabled: true, showDests: true },
    });
    return () => cg?.destroy();
  });

  $effect(() => {
    const canMove = ready && myColor !== 'none' && myColor === turnColor;
    cg?.set({
      fen,
      lastMove,
      orientation,
      turnColor,
      check: inCheck ? turnColor : false,
      highlight: { lastMove: true, check: true },
      animation: { enabled: true, duration: animDurationForMove(lastMove) },
      viewOnly: myColor === 'none',
      movable: {
        free: false,
        // Players always keep their movable colour (grab/pointer cursor affordance, and
        // premove selection during the opponent's turn); destinations are only offered
        // on their turn (chessground enforces the turn itself).
        color: myColor === 'none' ? undefined : myColor,
        dests: canMove ? toDestsMap(legalDests) : new Map(),
        events: { after: handleUserMove },
      },
      premovable: { enabled: true, showDests: true },
    });
    // Execute a queued premove when the turn comes back to us (fires movable 'after').
    if (canMove) cg?.playPremove();
  });
</script>

<div class="board-wrap" class:checkmate>
  <div bind:this={container} class="board"></div>
  {#if promoMove}
    <div
      class="promo-backdrop"
      role="presentation"
      onclick={(e) => {
        if (e.target === e.currentTarget) promoMove = null;
      }}
    >
      <div class="promo-picker" style={promoStyle()}>
        {#each [['q', 'queen'], ['r', 'rook'], ['b', 'bishop'], ['n', 'knight']] as [suffix, role]}
          <button class="promo-btn" onclick={() => choosePromotion(suffix)} aria-label={`Promote to ${role}`}>
            <span class="piece {role} {turnColor}"></span>
          </button>
        {/each}
      </div>
    </div>
  {/if}
</div>

<style>
  .board-wrap {
    position: relative;
    width: 100%;
    max-width: 520px;
    aspect-ratio: 1 / 1;
    border-radius: 6px;
    overflow: hidden;
    box-shadow: 0 12px 32px rgba(0, 0, 0, 0.45);
  }
  .promo-backdrop {
    position: absolute;
    inset: 0;
    background: rgba(0, 0, 0, 0.35);
    z-index: 20;
  }
  .promo-picker {
    position: absolute;
    display: flex;
    flex-direction: column;
    gap: 4px;
  }
  .promo-btn {
    width: 56px;
    height: 56px;
    padding: 4px;
    background: var(--panel);
    border: 2px solid var(--border);
    border-radius: 8px;
    cursor: pointer;
  }
  .promo-btn:hover {
    border-color: var(--accent);
    background: var(--panel-alt);
  }
  .promo-btn .piece {
    position: relative;
    width: 100%;
    height: 100%;
    display: block;
    pointer-events: none;
  }
  .board {
    width: 100%;
    height: 100%;
  }
  /* Lifted-piece shadow while dragging (Lichess-style depth cue). */
  .board-wrap :global(cg-board piece.dragging) {
    filter: drop-shadow(0 10px 14px rgba(0, 0, 0, 0.45));
    cursor: grabbing;
  }
  /* Captured pieces fade out instead of vanishing instantly. */
  .board-wrap :global(cg-board piece.fading) {
    opacity: 0;
    transition: opacity 180ms ease-out;
  }
  /* Strong red outline around a king in check (chessground marks its square with .check). */
  .board-wrap :global(cg-board square.check) {
    box-shadow:
      inset 0 0 0 4px rgba(220, 38, 38, 0.95),
      inset 0 0 28px rgba(220, 38, 38, 0.6);
  }
  /* Bold crimson outline and tint around the checkmated king when the game ends. */
  .board-wrap.checkmate :global(cg-board square.check) {
    background: rgba(220, 38, 38, 0.35);
    box-shadow:
      inset 0 0 0 5px #ef4444,
      inset 0 0 26px rgba(220, 38, 38, 0.8);
  }
</style>
