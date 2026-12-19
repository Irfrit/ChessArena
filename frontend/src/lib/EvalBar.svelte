<script lang="ts">
  import type { PositionEvalDto } from './api';

  interface Props {
    evalData: PositionEvalDto | null;
    loading?: boolean;
    orientation?: 'white' | 'black';
  }

  let { evalData, loading = false, orientation = 'white' }: Props = $props();

  // Lichess win-chance sigmoid maps centipawns into a smooth 3%..97% bar height.
  let whitePct = $derived.by(() => {
    if (!evalData) return 50;
    if (evalData.mateIn !== null) {
      if (evalData.mateIn === 0) return evalData.scoreCp >= 0 ? 100 : 0;
      return evalData.mateIn > 0 ? 100 : 0;
    }
    const winChance = 50 + 50 * (2 / (1 + Math.exp(-0.00368208 * evalData.scoreCp)) - 1);
    return Math.max(3, Math.min(97, winChance));
  });

  let whiteAdvantage = $derived(
    evalData ? (evalData.mateIn !== null ? evalData.scoreCp >= 0 : evalData.scoreCp >= 0) : true
  );

  let label = $derived.by(() => {
    if (!evalData) return loading ? '…' : '0.0';
    if (evalData.mateIn !== null) {
      if (evalData.mateIn === 0) return '#';
      return `M${Math.abs(evalData.mateIn)}`;
    }
    const pawns = Math.abs(evalData.scoreCp) / 100;
    if (pawns >= 10) return pawns.toFixed(0);
    return pawns.toFixed(1);
  });

  let tooltip = $derived.by(() => {
    if (!evalData) return loading ? 'Evaluating…' : 'Engine evaluation';
    const score =
      evalData.mateIn !== null
        ? evalData.mateIn === 0
          ? 'Checkmate'
          : `${evalData.mateIn > 0 ? 'White' : 'Black'} mates in ${Math.abs(evalData.mateIn)}`
        : `${evalData.scoreCp >= 0 ? '+' : ''}${(evalData.scoreCp / 100).toFixed(2)}`;
    const best = evalData.bestMoveSan ? ` · Best: ${evalData.bestMoveSan}` : '';
    return `${score} (depth ${evalData.depth}${best})`;
  });

  // White sits at the bottom when orientation === 'white', and at the top when flipped.
  let labelAtBottom = $derived(
    orientation === 'white' ? whiteAdvantage : !whiteAdvantage
  );
</script>

<div
  class="eval-bar"
  class:flipped={orientation === 'black'}
  class:loading
  title={tooltip}
  aria-label={tooltip}
>
  <div class="white-fill" style:height="{whitePct}%"></div>
  <span
    class="eval-label"
    class:bottom={labelAtBottom}
    class:top={!labelAtBottom}
    class:on-white={whiteAdvantage}
    class:on-black={!whiteAdvantage}
  >
    {label}
  </span>
</div>

<style>
  .eval-bar {
    position: relative;
    width: 28px;
    height: min(640px, 76vw);
    border-radius: 6px;
    overflow: hidden;
    background: #2b2926;
    border: 1px solid #3d3a35;
    display: flex;
    flex-direction: column;
    justify-content: flex-end;
    flex-shrink: 0;
    user-select: none;
  }

  .eval-bar.flipped {
    justify-content: flex-start;
  }

  .white-fill {
    width: 100%;
    background: #f0eee9;
    transition: height 260ms ease-out;
  }

  .eval-bar.loading {
    opacity: 0.85;
  }

  .eval-label {
    position: absolute;
    left: 0;
    right: 0;
    text-align: center;
    font-size: 0.68rem;
    font-weight: 700;
    font-variant-numeric: tabular-nums;
    line-height: 1;
    padding: 4px 1px;
    pointer-events: none;
  }

  .eval-label.bottom {
    bottom: 2px;
  }

  .eval-label.top {
    top: 2px;
  }

  .eval-label.on-white {
    color: #1e1c1a;
  }

  .eval-label.on-black {
    color: #f0eee9;
  }
</style>
