<script lang="ts">
  import type { AuthSession, MatchHistoryItemDto, TimeControlCategory } from './api';

  interface Props {
    categories: TimeControlCategory[];
    historyMatches: MatchHistoryItemDto[];
    historyLoading: boolean;
    historyScope: 'all' | 'mine';
    historyCategory: TimeControlCategory | '';
    historySearch: string;
    session: AuthSession | null;
    onLoadHistory: () => void;
    onSpectate: (matchId: string) => void;
  }

  let {
    categories,
    historyMatches,
    historyLoading,
    historyScope = $bindable(),
    historyCategory = $bindable(),
    historySearch = $bindable(),
    session,
    onLoadHistory,
    onSpectate,
  }: Props = $props();
</script>

      <section class="panel wide">
        <div class="row-between">
          <h2>Match History</h2>
          <button onclick={() => void onLoadHistory()} disabled={historyLoading}>
            {historyLoading ? 'Loading…' : 'Refresh'}
          </button>
        </div>
        <div class="history-filters">
          <div class="row-actions">
            <button
              class:primary={historyScope === 'all'}
              onclick={() => (historyScope = 'all')}
            >
              All Matches
            </button>
            {#if session}
              <button
                class:primary={historyScope === 'mine'}
                onclick={() => (historyScope = 'mine')}
              >
                My Games ({session.name})
              </button>
            {/if}
          </div>
          <div class="history-filter-row">
            <select bind:value={historyCategory} aria-label="Filter by category">
              <option value="">All categories</option>
              {#each categories as cat}
                <option value={cat}>{cat}</option>
              {/each}
            </select>
            <input
              type="search"
              placeholder="Filter by player name…"
              bind:value={historySearch}
            />
          </div>
        </div>
        {#if historyLoading && historyMatches.length === 0}
          <p class="muted">Loading finished matches…</p>
        {:else if historyMatches.length === 0}
          <p class="muted">No completed matches match these filters yet.</p>
        {:else}
          <div class="stack">
            {#each historyMatches as m}
              <button class="live-card" onclick={() => void onSpectate(m.id)}>
                <div>
                  <strong>{m.whiteName} vs {m.blackName}</strong>
                  <div class="muted">
                    {m.category} · {m.moveCount} plies · {m.isRanked ? 'Ranked' : 'Unrated'}
                  </div>
                </div>
                <span class="pill">{m.outcome}</span>
              </button>
            {/each}
          </div>
        {/if}
      </section>
