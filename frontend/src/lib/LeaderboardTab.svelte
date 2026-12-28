<script lang="ts">
  import type { LeaderboardEntryDto, TimeControlCategory } from './api';

  interface Props {
    categories: TimeControlCategory[];
    selectedCategory: TimeControlCategory;
    botsOnly: boolean;
    leaderboard: LeaderboardEntryDto[];
    onRefresh: () => void;
  }

  let {
    categories,
    selectedCategory = $bindable(),
    botsOnly = $bindable(),
    leaderboard,
    onRefresh,
  }: Props = $props();
</script>

      <section class="panel wide">
        <div class="row-between">
          <h2>Leaderboard</h2>
          <button onclick={() => void onRefresh()}>Refresh</button>
        </div>
        <div class="tabs">
          {#each categories as cat}
            <button class:active={selectedCategory === cat} onclick={() => (selectedCategory = cat)}>
              {cat}
            </button>
          {/each}
        </div>
        <label class="inline">
          <input type="checkbox" bind:checked={botsOnly} />
          Bots only
        </label>

        <table>
          <thead>
            <tr>
              <th>#</th>
              <th>Player</th>
              <th>Elo</th>
              <th>Win%</th>
            </tr>
          </thead>
          <tbody>
            {#if leaderboard.length === 0}
              <tr><td colspan="4" class="muted">No completed {selectedCategory} games yet.</td></tr>
            {:else}
              {#each leaderboard as row}
                <tr>
                  <td>{row.rank}</td>
                  <td>{row.name}{row.isBot ? ' 🤖' : ''}</td>
                  <td><strong>{row.elo}</strong></td>
                  <td>{Math.round(row.winRate * 100)}%</td>
                </tr>
              {/each}
            {/if}
          </tbody>
        </table>
      </section>
