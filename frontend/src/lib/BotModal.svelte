<script lang="ts">
  import type { BotLanguage } from './api';

  interface Props {
    botBusy: boolean;
    botMode: 'builtin' | 'docker' | 'paste';
    botName: string;
    botDescription: string;
    botDockerTag: string;
    botSource: string;
    botLanguage: BotLanguage;
    onClose: () => void;
    onSubmit: (e: SubmitEvent) => void;
  }

  let {
    botBusy,
    botMode = $bindable(),
    botName = $bindable(),
    botDescription = $bindable(),
    botDockerTag = $bindable(),
    botSource = $bindable(),
    botLanguage = $bindable(),
    onClose,
    onSubmit,
  }: Props = $props();
</script>

  <div
    class="modal-backdrop"
    role="presentation"
    onclick={(e) => {
      if (e.target === e.currentTarget && !botBusy) onClose();
    }}
    onkeydown={(e) => {
      if (e.key === 'Escape' && !botBusy) onClose();
    }}
  >
    <form class="modal panel" onsubmit={onSubmit}>
      <div class="row-between">
        <h2>Register Your Bot</h2>
        <button type="button" disabled={botBusy} onclick={() => (onClose())}>✕</button>
      </div>

      <label class="inline">
        <input type="radio" bind:group={botMode} value="builtin" disabled={botBusy} />
        Built-in C# engine
      </label>
      <label class="inline">
        <input type="radio" bind:group={botMode} value="docker" disabled={botBusy} />
        Existing Docker image tag
      </label>
      <label class="inline">
        <input type="radio" bind:group={botMode} value="paste" disabled={botBusy} />
        Paste UCI source code — built into a Docker image for you
      </label>

      <input placeholder="Bot name (e.g. StockBot)" bind:value={botName} required disabled={botBusy} />
      <input
        placeholder="Description (shown in the Bots tab)"
        bind:value={botDescription}
        disabled={botBusy}
      />

      {#if botMode === 'docker'}
        <input
          placeholder="Docker image tag (e.g. my-bot:latest)"
          bind:value={botDockerTag}
          required
          disabled={botBusy}
        />
      {:else if botMode === 'paste'}
        <label for="bot-lang">Language</label>
        <select id="bot-lang" bind:value={botLanguage} disabled={botBusy}>
          <option value="python">Python (single .py file)</option>
          <option value="cpp">C++ (single .cpp file)</option>
          <option value="csharp">C# (single Program.cs)</option>
          <option value="javascript">JavaScript (single .js file)</option>
          <option value="go">Go (single .go file)</option>
        </select>
        <textarea
          class="code-input"
          placeholder="Paste your single-file UCI engine source here (must speak UCI: uci/isready/position/go)…"
          bind:value={botSource}
          rows="12"
          spellcheck="false"
          disabled={botBusy}
        ></textarea>
        <p class="muted">
          We build it into a locked-down Docker image (no network at runtime) and register it as a
          public bot. The build can take a minute on first use while the base image downloads.
        </p>
      {/if}

      <button type="submit" class="primary" disabled={botBusy}>
        {botBusy ? 'Building Docker image… (first build may pull a base image)' : 'Add Public Bot'}
      </button>
    </form>
  </div>
