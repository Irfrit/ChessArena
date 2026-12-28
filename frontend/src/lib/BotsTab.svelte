<script lang="ts">
  import type { PlayerDto } from './api';

  interface Props {
    players: PlayerDto[];
    onShowBotModal: () => void;
  }

  let { players, onShowBotModal }: Props = $props();
</script>

      <section class="panel wide">
        <div class="row-between">
          <h2>Bots</h2>
          <button class="primary" onclick={onShowBotModal}>Register Bot</button>
        </div>
        {#if players.filter((p) => p.isbot).length === 0}
          <p class="muted">No bots registered yet.</p>
        {:else}
          <div class="stack">
            {#each players.filter((p) => p.isbot) as p}
              <div class="bot-row">
                <div>
                  <strong>{p.name} 🤖</strong>
                  {#if p.description}<div class="muted">{p.description}</div>{/if}
                </div>
                <span class="muted">
                  {p.dockerImageTag ? `Docker: ${p.dockerImageTag}` : 'Built-in C# engine'}
                </span>
              </div>
            {/each}
          </div>
        {/if}
      </section>
