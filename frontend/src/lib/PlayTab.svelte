<script lang="ts">
  import type { AuthSession, LiveMatchSnapshot, PlayerDto } from './api';

  interface TimePreset {
    label: string;
    initial: number;
    inc: number;
  }

  interface Props {
    myActiveMatch: LiveMatchSnapshot | null;
    onResume: (matchId: string) => void;
    timePresets: TimePreset[];
    presetIndex: number;
    mmSearching: boolean;
    mmElapsed: number;
    onCancelMatchmaking: () => void;
    onFindMatch: () => void;
    auth: AuthSession | null;
    guest: AuthSession | null;
    onLeaveGuest: () => void;
    onPlayAsGuest: () => void;
    players: PlayerDto[];
    botOpponentId: string;
    playAs: 'white' | 'black';
    botDepth: number;
    onStartVsBot: () => void;
    friendlyPresetIndex: number;
    friendlyColor: 'white' | 'black' | 'random';
    inviteBusy: boolean;
    onCreateInvite: () => void;
  }

  let {
    myActiveMatch,
    onResume,
    timePresets,
    presetIndex = $bindable(),
    mmSearching,
    mmElapsed,
    onCancelMatchmaking,
    onFindMatch,
    auth,
    guest,
    onLeaveGuest,
    onPlayAsGuest,
    players,
    botOpponentId = $bindable(),
    playAs = $bindable(),
    botDepth = $bindable(),
    onStartVsBot,
    friendlyPresetIndex = $bindable(),
    friendlyColor = $bindable(),
    inviteBusy,
    onCreateInvite,
  }: Props = $props();
</script>

      {#if myActiveMatch}
        <section class="panel wide resume-banner">
          <strong>Game in progress</strong>
          <span class="muted">
            {myActiveMatch.whiteName} vs {myActiveMatch.blackName} · {myActiveMatch.category} ·
            {myActiveMatch.moves.length} plies — your clock is running.
          </span>
          <button class="primary" onclick={() => void onResume(myActiveMatch!.matchId)}>
            Resume Game
          </button>
        </section>
      {/if}

      <section class="panel wide mm-card">
        <h2>Quick Match — Ranked</h2>
        <p class="muted">
          Paired by time control and rating — the Elo window widens while you wait. Accounts only;
          guests play unrated via Invite Link below.
        </p>
        <div class="tabs">
          {#each timePresets as preset, idx}
            <button class:active={presetIndex === idx} onclick={() => (presetIndex = idx)}>
              {preset.label}
            </button>
          {/each}
        </div>
        {#if mmSearching}
          <div class="searching-row">
            <span class="spinner" aria-hidden="true"></span>
            <span>Searching for opponent… {mmElapsed}s</span>
            <button onclick={onCancelMatchmaking}>Cancel</button>
          </div>
        {:else}
          <button class="primary big-play" onclick={onFindMatch}>▶ Find Match</button>
        {/if}
      </section>

      <section class="panel wide">
        <h2>Play vs Bot</h2>
        <p class="muted">
          You against a bot — rated only if you're logged in (guest games are unrated).
          Humans meet via Quick Match (ranked) above or an Invite Link below;
          there's deliberately no "pick any player" launcher.
        </p>
        {#if !auth}
          {#if guest}
            <div class="info-row">
              <span class="pill">👤 {guest.name} (guest — unrated games)</span>
              <button onclick={onLeaveGuest}>Leave guest</button>
            </div>
          {:else}
            <div class="field">
              <button onclick={onPlayAsGuest}>Play as Guest (unrated)</button>
              <span class="muted">No account needed. You get a temporary guest identity for this browser.</span>
            </div>
          {/if}
        {/if}
        <div class="field">
          <label for="bot-opponent">Opponent bot</label>
          <select id="bot-opponent" bind:value={botOpponentId}>
            {#each players.filter((p) => p.isbot) as p}
              <option value={p.id}>{p.name} 🤖</option>
            {/each}
          </select>
        </div>

        <div class="field">
          <label for="play-as">You play</label>
          <select id="play-as" bind:value={playAs}>
            <option value="white">White</option>
            <option value="black">Black</option>
          </select>
          <label class="inline">
            Bot depth <input type="number" min="1" max="6" bind:value={botDepth} />
          </label>
        </div>

        <div class="field">
          <label for="tc">Time Control</label>
          <select id="tc" bind:value={presetIndex}>
            {#each timePresets as preset, idx}
              <option value={idx}>{preset.label}</option>
            {/each}
          </select>
        </div>

        <button class="primary" onclick={onStartVsBot}>Start Match vs Bot</button>
        {#if players.filter((p) => p.isbot).length === 0}
          <p class="muted">
            No bots yet — the Built-in Engine appears after the API's first start, or register your own in the Bots tab.
          </p>
        {/if}

        <hr />

        <h2>Friendly Match (Invite Link)</h2>
        <p class="muted">
          Unranked 1v1 in two browsers. You get a link; whoever opens it claims the other colour —
          as their account, or anonymously as a guest.
        </p>
        <div class="field">
          <label for="friendly-tc">Time Control</label>
          <select id="friendly-tc" bind:value={friendlyPresetIndex} disabled={inviteBusy}>
            {#each timePresets as preset, idx}
              <option value={idx}>{preset.label}</option>
            {/each}
          </select>
        </div>
        <div class="field">
          <label for="friendly-color">Play as</label>
          <select id="friendly-color" bind:value={friendlyColor} disabled={inviteBusy}>
            <option value="white">White</option>
            <option value="black">Black</option>
            <option value="random">Random</option>
          </select>
        </div>
        <button class="primary" onclick={onCreateInvite} disabled={inviteBusy}>
          {inviteBusy ? 'Creating…' : 'Create Invite Link'}
        </button>
      </section>
