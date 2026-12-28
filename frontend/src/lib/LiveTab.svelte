<script lang="ts">
  import type { LiveMatchSnapshot } from './api';

  interface Props {
    liveMatches: LiveMatchSnapshot[];
    onRefresh: () => void;
    onSpectate: (matchId: string) => void;
  }

  let { liveMatches, onRefresh, onSpectate }: Props = $props();
</script>

      <section class="panel wide">
        <div class="row-between">
          <h2>Live Matches</h2>
          <button onclick={() => void onRefresh()}>Refresh</button>
        </div>
        {#if liveMatches.length === 0}
          <p class="muted">No active matches right now.</p>
        {:else}
          <div class="stack">
            {#each liveMatches as m}
              <button class="live-card" onclick={() => void onSpectate(m.matchId)}>
                <strong>{m.whiteName} vs {m.blackName}</strong>
                <span class="muted">{m.category} · {m.moves.length} plies</span>
              </button>
            {/each}
          </div>
        {/if}
      </section>
