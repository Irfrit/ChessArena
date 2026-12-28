<script lang="ts">
  import type { AuthSession } from './api';

  interface Props {
    hubStatus: 'connecting' | 'connected' | 'error';
    soundOn: boolean;
    auth: AuthSession | null;
    guest: AuthSession | null;
    authMode: 'login' | 'register';
    authName: string;
    authPass: string;
    onHome: () => void;
    onToggleSound: () => void;
    onShowBotModal: () => void;
    onLogout: () => void;
    onLeaveGuest: () => void;
    onAuthSubmit: (e: SubmitEvent) => void;
  }

  let {
    hubStatus,
    soundOn,
    auth,
    guest,
    authMode = $bindable(),
    authName = $bindable(),
    authPass = $bindable(),
    onHome,
    onToggleSound,
    onShowBotModal,
    onLogout,
    onLeaveGuest,
    onAuthSubmit,
  }: Props = $props();
</script>

<header class="topbar">
  <button class="brand" onclick={() => void onHome()} title="Go to home">
    <h1>ChessArena</h1>
    {#if hubStatus !== 'connected'}
      <span class="badge">{hubStatus === 'connecting' ? 'Reconnecting…' : 'Offline'}</span>
    {/if}
  </button>
  <div class="auth-bar">
    <button onclick={onToggleSound} title="Toggle move sounds">{soundOn ? '🔊' : '🔇'}</button>
    {#if auth}
      <span class="user-pill">Signed in as <strong>{auth.name}</strong></span>
      <button onclick={onShowBotModal}>Register Bot</button>
      <button onclick={onLogout}>Logout</button>
    {:else if guest}
      <span class="user-pill">Guest <strong>{guest.name}</strong> (unrated)</span>
      <button onclick={onShowBotModal}>Register Bot</button>
      <button onclick={onLeaveGuest}>Leave guest</button>
    {:else}
      <form onsubmit={onAuthSubmit} class="auth-form">
        <input placeholder="Username" bind:value={authName} required />
        <input type="password" placeholder="Password" bind:value={authPass} required minlength="4" />
        <button type="submit" class="primary">{authMode === 'login' ? 'Login' : 'Register'}</button>
        <button type="button" onclick={() => (authMode = authMode === 'login' ? 'register' : 'login')}>
          {authMode === 'login' ? 'Need account?' : 'Have account?'}
        </button>
      </form>
      <button onclick={onShowBotModal}>Register Bot</button>
    {/if}
  </div>
</header>
