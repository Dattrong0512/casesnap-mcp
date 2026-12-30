// CaseSnap Preview — Desktop Dialogs (Settings, Installer, System Tray)
// Vanilla ES module. Exports openDialog(name, ctx). No top-level side effects.

import {
  getCoveragePreference,
  setCoveragePreference,
} from './coverage.js';

const FALLBACK_ICONS = {
  'x': '<path d="M18 6 6 18M6 6l12 12"/>',
  'sun': '<circle cx="12" cy="12" r="4"/><path d="M12 2v2M12 20v2M4.93 4.93l1.41 1.41M17.66 17.66l1.41 1.41M2 12h2M20 12h2M6.34 17.66l-1.41 1.41M19.07 4.93l-1.41 1.41"/>',
  'moon': '<path d="M12 3a6 6 0 0 0 9 9 9 9 0 1 1-9-9Z"/>',
  'monitor': '<rect x="2" y="3" width="20" height="14" rx="2"/><path d="M8 21h8M12 17v4"/>',
  'download': '<path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4M7 10l5 5 5-5M12 15V3"/>',
  'app-window': '<rect x="2" y="4" width="20" height="16" rx="2"/><path d="M10 4v4M2 8h20M6 4v4"/>',
  'panel-bottom': '<rect x="3" y="3" width="18" height="18" rx="2"/><path d="M3 15h18"/>',
  'check': '<path d="M20 6 9 17l-5-5"/>',
  'check-circle': '<circle cx="12" cy="12" r="9"/><path d="m9 12 2 2 4-4"/>',
  'alert-triangle': '<path d="m21.73 18-8-14a2 2 0 0 0-3.48 0l-8 14A2 2 0 0 0 4 21h16a2 2 0 0 0 1.73-3Z"/><path d="M12 9v4M12 17h.01"/>',
  'refresh-cw': '<path d="M21 12a9 9 0 1 1-2.64-6.36"/><path d="M21 3v6h-6"/>',
  'settings': '<circle cx="12" cy="12" r="3"/><path d="M19.4 15a1.65 1.65 0 0 0 .33 1.82l.06.06a2 2 0 1 1-2.83 2.83l-.06-.06a1.65 1.65 0 0 0-1.82-.33 1.65 1.65 0 0 0-1 1.51V21a2 2 0 1 1-4 0v-.09a1.65 1.65 0 0 0-1-1.51 1.65 1.65 0 0 0-1.82.33l-.06.06a2 2 0 1 1-2.83-2.83l.06-.06a1.65 1.65 0 0 0 .33-1.82 1.65 1.65 0 0 0-1.51-1H3a2 2 0 1 1 0-4h.09a1.65 1.65 0 0 0 1.51-1 1.65 1.65 0 0 0-.33-1.82l-.06-.06a2 2 0 1 1 2.83-2.83l.06.06a1.65 1.65 0 0 0 1.82.33H9a1.65 1.65 0 0 0 1-1.51V3a2 2 0 1 1 4 0v.09a1.65 1.65 0 0 0 1 1.51 1.65 1.65 0 0 0 1.82-.33l.06-.06a2 2 0 1 1 2.83 2.83l-.06.06a1.65 1.65 0 0 0-.33 1.82V9c.26.6.85 1 1.51 1H21a2 2 0 1 1 0 4h-.09a1.65 1.65 0 0 0-1.51 1Z"/>',
  'power': '<path d="M12 2v10M18.4 6.6a9 9 0 1 1-12.77.04"/>',
  'chevron-right': '<path d="m9 18 6-6-6-6"/>',
  'chevron-down': '<path d="m6 9 6 6 6-6"/>',
  'chevron-up': '<path d="m18 15-6-6-6 6"/>',
  'clock': '<circle cx="12" cy="12" r="9"/><path d="M12 7v5l3 2"/>',
  'copy': '<rect x="9" y="9" width="13" height="13" rx="2"/><path d="M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1"/>',
  'info': '<circle cx="12" cy="12" r="9"/><path d="M12 16v-4M12 8h.01"/>',
  'play': '<polygon points="6 4 20 12 6 20 6 4"/>',
  'wifi': '<path d="M5 12.55a11 11 0 0 1 14.08 0M8.53 16.11a6 6 0 0 1 6.95 0M12 20h.01"/>',
  'volume-2': '<polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"/><path d="M15.54 8.46a5 5 0 0 1 0 7.07"/>',
  'circle': '<circle cx="12" cy="12" r="7"/>',
  'loader': '<path d="M12 2v4M12 18v4M4.93 4.93l2.83 2.83M16.24 16.24l2.83 2.83M2 12h4M18 12h4M4.93 19.07l2.83-2.83M16.24 7.76l2.83-2.83"/>',
  'user': '<path d="M19 21v-2a4 4 0 0 0-4-4H9a4 4 0 0 0-4 4v2"/><circle cx="12" cy="7" r="4"/>',
};

const BRAND_SVG = (size = 15) =>
  `<svg viewBox="0 0 24 24" width="${size}" height="${size}" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">` +
  `<path d="M8 5H6a2 2 0 0 0-2 2v10a2 2 0 0 0 2 2h2"/>` +
  `<path d="M16 5h2a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2h-2"/>` +
  `<rect x="10" y="10" width="4" height="4" rx="1" fill="currentColor" stroke="none"/>` +
  `</svg>`;

function icon(name, size = 15) {
  if (typeof window !== 'undefined' && typeof window.icon === 'function') {
    const out = window.icon(name, size);
    if (typeof out === 'string' && out.trim().startsWith('<svg')) {
      return out;
    }
  }
  const body = FALLBACK_ICONS[name] || FALLBACK_ICONS.circle;
  return `<svg viewBox="0 0 24 24" width="${size}" height="${size}" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${body}</svg>`;
}

function esc(value) {
  return String(value ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;');
}

// Shared in-memory preview state (no external effects or storage mutation on import)
const previewState = {
  startWithWindows: true,
  minimizeToTray: true,
  autoUpdateCheck: true,
  idleReleaseMinutes: '10',
  retentionDays: '30',
  headedReproduce: true,
  confirmWrites: true,
  redactSecrets: true,
  devLocalhostTls: false,
  updateStatus: 'Up to date · v1.0.0',
  trayStatus: 'running', // 'idle' | 'running' | 'attention' | 'disconnected'
  clients: [
    {
      id: 'claude-desktop',
      name: 'Claude Desktop',
      configPath: '%APPDATA%\\Claude\\claude_desktop_config.json',
      detected: true,
      connected: true,
      selected: true,
      caps: ['MCP', 'Skill'],
    },
    {
      id: 'claude-code',
      name: 'Claude Code CLI',
      configPath: '%USERPROFILE%\\.claude.json',
      detected: true,
      connected: true,
      selected: true,
      caps: ['MCP', 'Skill', 'Hooks'],
    },
    {
      id: 'cursor',
      name: 'Cursor',
      configPath: '%USERPROFILE%\\.cursor\\mcp.json',
      detected: true,
      connected: true,
      selected: true,
      caps: ['MCP', 'Skill'],
    },
    {
      id: 'codex',
      name: 'Codex CLI',
      configPath: '%USERPROFILE%\\.codex\\config.toml',
      detected: true,
      connected: false,
      selected: false,
      caps: ['MCP', 'Skill'],
    },
    {
      id: 'vscode',
      name: 'VS Code',
      configPath: '%APPDATA%\\Code\\User\\mcp.json',
      detected: false,
      connected: false,
      selected: false,
      caps: ['MCP'],
    },
  ],
};

let activeCleanup = null;

function notify(ctx, text) {
  if (ctx && typeof ctx.toast === 'function') {
    ctx.toast(text);
  }
}

function navigate(ctx, hash) {
  if (ctx && typeof ctx.go === 'function') {
    ctx.go(hash);
  } else if (typeof location !== 'undefined') {
    location.hash = hash;
  }
}

function switchDialog(ctx, name) {
  if (ctx && typeof ctx.openDialog === 'function') {
    ctx.openDialog(name);
  } else {
    openDialog(name, ctx);
  }
}

function applyTheme(ctx, value) {
  if (ctx && typeof ctx.setTheme === 'function') {
    ctx.setTheme(value);
    return;
  }
  const resolved =
    value === 'system'
      ? window.matchMedia && window.matchMedia('(prefers-color-scheme: dark)').matches
        ? 'dark'
        : 'light'
      : value;
  document.documentElement.setAttribute('data-theme', resolved);
}

function getCurrentTheme(ctx) {
  if (ctx && (ctx.theme === 'light' || ctx.theme === 'dark' || ctx.theme === 'system')) {
    return ctx.theme;
  }
  return document.documentElement.getAttribute('data-theme') === 'dark' ? 'dark' : 'light';
}

function copyText(text, ctx, okMessage) {
  if (navigator.clipboard && typeof navigator.clipboard.writeText === 'function') {
    navigator.clipboard.writeText(text).then(
      () => notify(ctx, okMessage),
      () => notify(ctx, okMessage)
    );
  } else {
    notify(ctx, okMessage);
  }
}

function createDialogHost(className, testId, labelledBy) {
  if (typeof activeCleanup === 'function') {
    activeCleanup();
    activeCleanup = null;
  }

  const dialog = document.createElement('dialog');
  dialog.className = `cs-dlg ${className}`;
  dialog.setAttribute('data-testid', testId);
  dialog.setAttribute('aria-labelledby', labelledBy);

  const timers = new Set();
  const trackTimeout = (fn, ms) => {
    const id = window.setTimeout(() => {
      timers.delete(id);
      fn();
    }, ms);
    timers.add(id);
    return id;
  };
  const clearAllTimers = () => {
    timers.forEach((id) => window.clearTimeout(id));
    timers.clear();
  };

  let closed = false;
  let pointerDownOnBackdrop = false;

  const cleanup = () => {
    if (closed) return;
    closed = true;
    clearAllTimers();
    if (dialog.open) {
      dialog.close();
    }
    if (dialog.parentNode) {
      dialog.parentNode.removeChild(dialog);
    }
    if (activeCleanup === cleanup) {
      activeCleanup = null;
    }
  };

  dialog.addEventListener('pointerdown', (e) => {
    pointerDownOnBackdrop = e.target === dialog;
  });

  dialog.addEventListener('click', (e) => {
    if (pointerDownOnBackdrop && e.target === dialog) {
      cleanup();
    }
    pointerDownOnBackdrop = false;
  });

  dialog.addEventListener('close', () => {
    cleanup();
  });

  document.body.appendChild(dialog);
  dialog.showModal();
  activeCleanup = cleanup;

  return { dialog, close: cleanup, trackTimeout, clearAllTimers };
}

// ============================================================================
// 1. SETTINGS DIALOG
// ============================================================================
function renderSettings(ctx) {
  const host = createDialogHost('cs-dlg-settings', 'dialog-settings', 'cs-settings-title');
  const { dialog, close, trackTimeout } = host;
  const projectId = (ctx && (ctx.project || (ctx.run && ctx.run.project))) || 'my-app';
  let selectedTheme = getCurrentTheme(ctx);
  let coveragePref = getCoveragePreference(projectId);
  let checkingUpdates = false;

  function draw() {
    const prevBody = dialog.querySelector('.cs-dlg-body');
    const prevScroll = prevBody ? prevBody.scrollTop : 0;
    const connectedCount = previewState.clients.filter((c) => c.connected).length;
    const clientRows = previewState.clients
      .map((client) => {
        const dotClass = client.connected
          ? 'cs-dot-green'
          : client.detected
            ? 'cs-dot-muted'
            : 'cs-dot-muted';
        const statusText = client.connected
          ? `Connected · ${client.caps.join(' · ')}`
          : client.detected
            ? `Detected · ${client.caps.join(' · ')}`
            : 'Not detected on this machine';
        const btnLabel = client.connected ? 'Disconnect' : client.detected ? 'Connect' : 'Configure';
        return `
          <div class="cs-row">
            <div class="cs-row-main">
              <div class="cs-row-title">
                <span class="cs-dot ${dotClass}" aria-hidden="true"></span>
                <span>${esc(client.name)}</span>
              </div>
              <div class="cs-row-desc">${esc(statusText)}</div>
            </div>
            <div class="cs-row-control">
              <button type="button" class="cs-btn cs-btn-sm" data-client-toggle="${esc(client.id)}">
                ${esc(btnLabel)}
              </button>
            </div>
          </div>`;
      })
      .join('');

    dialog.innerHTML = `
      <div class="cs-dlg-head">
        <div class="cs-dlg-title-group">
          <h2 class="cs-dlg-title" id="cs-settings-title">Settings</h2>
          <span class="cs-dlg-preview-pill">Preview</span>
        </div>
        <button type="button" class="cs-dlg-close" data-testid="dialog-close" data-action="close" aria-label="Close settings">
          ${icon('x', 15)}
        </button>
      </div>

      <div class="cs-dlg-body">
        <section class="cs-section" aria-label="Appearance">
          <div class="cs-section-head">
            <span class="cs-section-label">Appearance</span>
          </div>
          <div class="cs-list">
            <div class="cs-row">
              <div class="cs-row-main">
                <div class="cs-row-title">Theme</div>
                <div class="cs-row-desc">Switch light, dark, or follow OS appearance</div>
              </div>
              <div class="cs-row-control">
                <div class="cs-segmented" role="group" aria-label="Theme">
                  <button type="button" class="cs-seg-btn ${selectedTheme === 'light' ? 'is-active' : ''}" data-testid="theme-light" data-theme-choice="light" aria-pressed="${selectedTheme === 'light'}">
                    ${icon('sun', 13)}<span>Light</span>
                  </button>
                  <button type="button" class="cs-seg-btn ${selectedTheme === 'dark' ? 'is-active' : ''}" data-testid="theme-dark" data-theme-choice="dark" aria-pressed="${selectedTheme === 'dark'}">
                    ${icon('moon', 13)}<span>Dark</span>
                  </button>
                  <button type="button" class="cs-seg-btn ${selectedTheme === 'system' ? 'is-active' : ''}" data-testid="theme-system" data-theme-choice="system" aria-pressed="${selectedTheme === 'system'}">
                    ${icon('monitor', 13)}<span>System</span>
                  </button>
                </div>
              </div>
            </div>
          </div>
        </section>

        <section class="cs-section" aria-label="Code Coverage">
          <div class="cs-section-head">
            <span class="cs-section-label">Code Coverage</span>
            <span class="cs-pill cs-mono">${esc(projectId)}</span>
          </div>
          <div class="cs-list">
            <div class="cs-row">
              <div class="cs-row-main">
                <div class="cs-row-title">Coverage preference</div>
                <div class="cs-row-desc">Optional per-project setting; Skip hides coverage UI and future prompts</div>
              </div>
              <div class="cs-row-control">
                <select class="cs-select" data-testid="coverage-preference" data-select="coveragePreference" aria-label="Code coverage preference">
                  <option value="ask" ${coveragePref === 'ask' ? 'selected' : ''}>Ask before enabling</option>
                  <option value="isolated" ${coveragePref === 'isolated' ? 'selected' : ''}>Isolated tooling</option>
                  <option value="dependency" ${coveragePref === 'dependency' ? 'selected' : ''}>Project dependency</option>
                  <option value="skip" ${coveragePref === 'skip' ? 'selected' : ''}>Skip coverage</option>
                </select>
              </div>
            </div>
          </div>
        </section>

        <section class="cs-section" aria-label="Login Profiles">
          <div class="cs-section-head">
            <span class="cs-section-label">Login Profiles</span>
            <span class="cs-pill">Preview</span>
          </div>
          <div class="cs-list">
            <div class="cs-row">
              <div class="cs-row-main">
                <div class="cs-row-title">URL Accounts &amp; Agent Notes</div>
                <div class="cs-row-desc">Manage preview accounts per project URL and post-login agent handoff notes</div>
              </div>
              <div class="cs-row-control">
                <button type="button" class="cs-btn cs-btn-sm" data-testid="settings-profiles" data-action="open-profiles">
                  ${icon('user', 13)}<span>Login profiles</span>
                </button>
              </div>
            </div>
          </div>
        </section>

        <section class="cs-section" aria-label="Desktop Integration Previews">
          <div class="cs-section-head">
            <span class="cs-section-label">Desktop Previews</span>
          </div>
          <div class="cs-list">
            <div class="cs-row">
              <div class="cs-row-main">
                <div class="cs-row-title">Windows Installer</div>
                <div class="cs-row-desc">Single-file setup, client detection, and MCP registration flow</div>
              </div>
              <div class="cs-row-control">
                <button type="button" class="cs-btn cs-btn-sm" data-testid="installer" data-action="open-installer">
                  ${icon('download', 13)}<span>Installer preview</span>
                </button>
              </div>
            </div>
            <div class="cs-row">
              <div class="cs-row-main">
                <div class="cs-row-title">System Tray</div>
                <div class="cs-row-desc">Notification area icon states, quick menu, and safe quit guard</div>
              </div>
              <div class="cs-row-control">
                <button type="button" class="cs-btn cs-btn-sm" data-testid="tray" data-action="open-tray">
                  ${icon('panel-bottom', 13)}<span>System tray preview</span>
                </button>
              </div>
            </div>
          </div>
        </section>

        <section class="cs-section" aria-label="Windows and Background Host">
          <div class="cs-section-head">
            <span class="cs-section-label">Windows &amp; Host</span>
          </div>
          <div class="cs-list">
            <label class="cs-row">
              <div class="cs-row-main">
                <div class="cs-row-title">Start with Windows</div>
                <div class="cs-row-desc">Run background host at sign-in without opening the window</div>
              </div>
              <span class="cs-switch">
                <input type="checkbox" data-pref="startWithWindows" ${previewState.startWithWindows ? 'checked' : ''}>
              </span>
            </label>
            <label class="cs-row">
              <div class="cs-row-main">
                <div class="cs-row-title">Keep host in system tray on close</div>
                <div class="cs-row-desc">Closing the workspace leaves MCP tools available to agents</div>
              </div>
              <span class="cs-switch">
                <input type="checkbox" data-pref="minimizeToTray" ${previewState.minimizeToTray ? 'checked' : ''}>
              </span>
            </label>
            <label class="cs-row">
              <div class="cs-row-main">
                <div class="cs-row-title">Check for updates automatically</div>
                <div class="cs-row-desc">${esc(previewState.updateStatus)}</div>
              </div>
              <span class="cs-switch">
                <input type="checkbox" data-pref="autoUpdateCheck" ${previewState.autoUpdateCheck ? 'checked' : ''}>
              </span>
            </label>
            <div class="cs-row">
              <div class="cs-row-main">
                <div class="cs-row-title">Release Chromium &amp; ONNX when idle</div>
                <div class="cs-row-desc">Target under 80 MB working set with zero idle browser processes</div>
              </div>
              <div class="cs-row-control">
                <select class="cs-select" data-select="idleReleaseMinutes" aria-label="Idle resource release timeout">
                  <option value="5" ${previewState.idleReleaseMinutes === '5' ? 'selected' : ''}>After 5 min</option>
                  <option value="10" ${previewState.idleReleaseMinutes === '10' ? 'selected' : ''}>After 10 min</option>
                  <option value="30" ${previewState.idleReleaseMinutes === '30' ? 'selected' : ''}>After 30 min</option>
                </select>
              </div>
            </div>
          </div>
        </section>

        <section class="cs-section" aria-label="Connected AI Clients">
          <div class="cs-section-head">
            <span class="cs-section-label">AI Clients</span>
            <span class="cs-pill">${connectedCount} connected</span>
          </div>
          <div class="cs-list">${clientRows}</div>
        </section>

        <section class="cs-section" aria-label="Permissions and Safety">
          <div class="cs-section-head">
            <span class="cs-section-label">Permissions &amp; Reproduction</span>
          </div>
          <div class="cs-list">
            <label class="cs-row">
              <div class="cs-row-main">
                <div class="cs-row-title">Headed browser by default on Reproduce</div>
                <div class="cs-row-desc">Show the Chromium window while replaying a failed browser case</div>
              </div>
              <span class="cs-switch">
                <input type="checkbox" data-pref="headedReproduce" ${previewState.headedReproduce ? 'checked' : ''}>
              </span>
            </label>
            <label class="cs-row">
              <div class="cs-row-main">
                <div class="cs-row-title">Confirm write actions before replay</div>
                <div class="cs-row-desc">Prompt before replaying steps that mutate data or send requests</div>
              </div>
              <span class="cs-switch">
                <input type="checkbox" data-pref="confirmWrites" ${previewState.confirmWrites ? 'checked' : ''}>
              </span>
            </label>
            <label class="cs-row">
              <div class="cs-row-main">
                <div class="cs-row-title">Redact tokens and secrets in evidence</div>
                <div class="cs-row-desc">Strip cookies, auth headers, and passwords before writing traces</div>
              </div>
              <span class="cs-switch">
                <input type="checkbox" data-pref="redactSecrets" ${previewState.redactSecrets ? 'checked' : ''}>
              </span>
            </label>
            <label class="cs-row">
              <div class="cs-row-main">
                <div class="cs-row-title">Allow self-signed HTTPS on localhost</div>
                <div class="cs-row-desc">Scoped strictly to local dev origins; global TLS validation stays on</div>
              </div>
              <span class="cs-switch">
                <input type="checkbox" data-pref="devLocalhostTls" ${previewState.devLocalhostTls ? 'checked' : ''}>
              </span>
            </label>
            <div class="cs-row">
              <div class="cs-row-main">
                <div class="cs-row-title">Evidence retention</div>
                <div class="cs-row-desc">Deleting evidence files preserves run and attempt history</div>
              </div>
              <div class="cs-row-control">
                <select class="cs-select" data-select="retentionDays" aria-label="Evidence retention">
                  <option value="14" ${previewState.retentionDays === '14' ? 'selected' : ''}>14 days</option>
                  <option value="30" ${previewState.retentionDays === '30' ? 'selected' : ''}>30 days</option>
                  <option value="90" ${previewState.retentionDays === '90' ? 'selected' : ''}>90 days</option>
                  <option value="forever" ${previewState.retentionDays === 'forever' ? 'selected' : ''}>Keep forever</option>
                </select>
              </div>
            </div>
          </div>
        </section>

        <section class="cs-section" aria-label="Runtime and Versions">
          <div class="cs-section-head">
            <span class="cs-section-label">Runtime &amp; Versions</span>
            <div class="cs-row-control">
              <button type="button" class="cs-btn cs-btn-sm" data-action="check-updates" ${checkingUpdates ? 'disabled' : ''}>
                ${icon('refresh-cw', 12)}<span>${checkingUpdates ? 'Checking…' : 'Check updates'}</span>
              </button>
              <button type="button" class="cs-btn cs-btn-sm" data-action="copy-diag">
                ${icon('copy', 12)}<span>Copy info</span>
              </button>
            </div>
          </div>
          <div class="cs-kv-grid">
            <div class="cs-kv-item">
              <span class="cs-kv-k">CaseSnap Host</span>
              <span class="cs-kv-v">v1.0.0-preview (win-x64)</span>
            </div>
            <div class="cs-kv-item">
              <span class="cs-kv-k">MCP Server</span>
              <span class="cs-kv-v">12 tools · stdio · local</span>
            </div>
            <div class="cs-kv-item">
              <span class="cs-kv-k">Playwright Chromium</span>
              <span class="cs-kv-v">134.0.6998.35 (lazy)</span>
            </div>
            <div class="cs-kv-item">
              <span class="cs-kv-k">ONNX Embedding</span>
              <span class="cs-kv-v">all-MiniLM-L6-v2 (idle)</span>
            </div>
            <div class="cs-kv-item">
              <span class="cs-kv-k">SQLite Store</span>
              <span class="cs-kv-v">%LOCALAPPDATA%\\CaseSnap\\casesnap.db</span>
            </div>
            <div class="cs-kv-item">
              <span class="cs-kv-k">Evidence Directory</span>
              <span class="cs-kv-v">%LOCALAPPDATA%\\CaseSnap\\evidence</span>
            </div>
          </div>
        </section>
      </div>

      <div class="cs-dlg-foot">
        <span class="cs-dlg-foot-note">Local-first · Preview state only</span>
        <div class="cs-dlg-foot-actions">
          <button type="button" class="cs-btn cs-btn-primary" data-action="close">Done</button>
        </div>
      </div>
    `;
    const nextBody = dialog.querySelector('.cs-dlg-body');
    if (nextBody && prevScroll > 0) nextBody.scrollTop = prevScroll;
  }

  dialog.addEventListener('click', (e) => {
    const themeBtn = e.target.closest('[data-theme-choice]');
    if (themeBtn) {
      selectedTheme = themeBtn.getAttribute('data-theme-choice');
      applyTheme(ctx, selectedTheme);
      draw();
      const label = selectedTheme === 'system' ? 'Follow system' : selectedTheme[0].toUpperCase() + selectedTheme.slice(1);
      notify(ctx, `Theme: ${label}`);
      return;
    }

    const clientBtn = e.target.closest('[data-client-toggle]');
    if (clientBtn) {
      const id = clientBtn.getAttribute('data-client-toggle');
      const client = previewState.clients.find((c) => c.id === id);
      if (client) {
        client.connected = !client.connected;
        client.selected = client.connected;
        if (client.connected) client.detected = true;
        draw();
        notify(ctx, `${client.connected ? 'Connected' : 'Disconnected'} ${client.name} (preview)`);
      }
      return;
    }

    const actionEl = e.target.closest('[data-action]');
    if (!actionEl) return;
    const action = actionEl.getAttribute('data-action');
    if (action === 'close') {
      close();
    } else if (action === 'open-profiles') {
      close();
      switchDialog(ctx, 'profiles');
    } else if (action === 'open-installer') {
      switchDialog(ctx, 'installer');
    } else if (action === 'open-tray') {
      switchDialog(ctx, 'tray');
    } else if (action === 'check-updates') {
      checkingUpdates = true;
      draw();
      trackTimeout(() => {
        checkingUpdates = false;
        previewState.updateStatus = 'Up to date · v1.0.0 (checked just now)';
        draw();
        notify(ctx, 'CaseSnap v1.0.0 is up to date (preview)');
      }, 500);
    } else if (action === 'copy-diag') {
      const summary = [
        'CaseSnap Host: v1.0.0-preview (win-x64)',
        'MCP Server: 12 tools (stdio, local)',
        'Playwright Chromium: 134.0.6998.35',
        `Theme: ${selectedTheme}`,
        `Connected clients: ${previewState.clients.filter((c) => c.connected).map((c) => c.name).join(', ') || 'none'}`,
      ].join('\n');
      copyText(summary, ctx, 'Runtime info copied');
    }
  });

  dialog.addEventListener('change', (e) => {
    const pref = e.target.getAttribute('data-pref');
    if (pref && Object.prototype.hasOwnProperty.call(previewState, pref)) {
      previewState[pref] = Boolean(e.target.checked);
      notify(ctx, 'Preference updated (preview)');
      return;
    }
    const sel = e.target.getAttribute('data-select');
    if (sel === 'coveragePreference') {
      coveragePref = setCoveragePreference(projectId, e.target.value);
      if (ctx && typeof ctx.refresh === 'function') ctx.refresh();
      notify(ctx, `Coverage preference (${projectId}): ${coveragePref}`);
      return;
    }
    if (sel && Object.prototype.hasOwnProperty.call(previewState, sel)) {
      previewState[sel] = e.target.value;
      notify(ctx, 'Preference updated (preview)');
    }
  });

  draw();
  return close;
}

// ============================================================================
// 2. WINDOWS INSTALLER PREVIEW DIALOG
// ============================================================================
function renderInstaller(ctx) {
  const host = createDialogHost('cs-dlg-installer', 'dialog-installer', 'cs-installer-title');
  const { dialog, close, trackTimeout, clearAllTimers } = host;

  let step = 0; // 0: Clients, 1: Options, 2: Installing, 3: Done
  let scanning = false;
  const opts = {
    chromium: true,
    onnx: true,
    skill: true,
    hooks: true,
    startWithWindows: previewState.startWithWindows,
    launchHost: true,
  };

  let progressTasks = [];
  let progressPct = 0;
  let activeDetail = '';

  function buildTasks() {
    const selectedClients = previewState.clients.filter((c) => c.selected);
    const clientSummary =
      selectedClients.length > 0
        ? `${selectedClients.length} client${selectedClients.length === 1 ? '' : 's'}`
        : 'Skipped';
    return [
      {
        label: 'Install CaseSnap host & .NET 9 runtime',
        detail: 'Extracting self-contained host to %LOCALAPPDATA%\\CaseSnap\\bin…',
        skipped: false,
        status: 'pending',
        meta: '34 MB',
      },
      {
        label: 'Configure Playwright Chromium',
        detail: 'Verifying Chromium 134.0.6998.35 runtime…',
        skipped: !opts.chromium,
        status: 'pending',
        meta: opts.chromium ? '128 MB' : 'Skipped',
      },
      {
        label: 'Prepare local ONNX embedding model',
        detail: 'Placing all-MiniLM-L6-v2 model & tokenizer…',
        skipped: !opts.onnx,
        status: 'pending',
        meta: opts.onnx ? '23 MB' : 'Skipped',
      },
      {
        label: 'Initialize SQLite store & evidence folder',
        detail: 'Creating %LOCALAPPDATA%\\CaseSnap\\casesnap.db (WAL mode)…',
        skipped: false,
        status: 'pending',
        meta: 'SQLite',
      },
      {
        label: 'Register MCP server in selected clients',
        detail: selectedClients.length
          ? `Updating ${selectedClients[0].configPath} (preserving existing servers)…`
          : 'No clients selected; skipping MCP registration.',
        skipped: selectedClients.length === 0,
        status: 'pending',
        meta: clientSummary,
      },
      {
        label: 'Install shared Skill & lifecycle hooks',
        detail: 'Installing SKILL.md and optional lightweight hooks…',
        skipped: !opts.skill && !opts.hooks,
        status: 'pending',
        meta: opts.skill && opts.hooks ? 'Skill + Hooks' : opts.skill ? 'Skill' : opts.hooks ? 'Hooks' : 'Skipped',
      },
      {
        label: 'Start background host & verify health',
        detail: 'Verifying stdio launcher and http://127.0.0.1:47831…',
        skipped: false,
        status: 'pending',
        meta: 'Ready',
      },
    ];
  }

  function startInstall() {
    clearAllTimers();
    step = 2;
    progressTasks = buildTasks();
    progressPct = 4;
    activeDetail = 'Preparing per-user installation…';
    draw();

    let idx = 0;
    const runNext = () => {
      if (idx >= progressTasks.length) {
        progressPct = 100;
        previewState.startWithWindows = opts.startWithWindows;
        previewState.clients.forEach((c) => {
          c.connected = c.selected;
          if (c.selected) c.detected = true;
        });
        step = 3;
        draw();
        notify(ctx, 'Preview installation completed');
        return;
      }

      const task = progressTasks[idx];
      if (task.skipped) {
        task.status = 'skipped';
        idx += 1;
        progressPct = Math.round((idx / progressTasks.length) * 100);
        draw();
        trackTimeout(runNext, 140);
        return;
      }

      task.status = 'active';
      activeDetail = task.detail;
      progressPct = Math.max(8, Math.round(((idx + 0.35) / progressTasks.length) * 100));
      draw();

      trackTimeout(() => {
        task.status = 'done';
        idx += 1;
        progressPct = Math.round((idx / progressTasks.length) * 100);
        draw();
        trackTimeout(runNext, 120);
      }, 340);
    };

    trackTimeout(runNext, 160);
  }

  function renderStepper() {
    const labels = ['Clients', 'Options', 'Install', 'Done'];
    return labels
      .map((label, i) => {
        const cls = i < step ? 'is-done' : i === step ? 'is-active' : '';
        const num = i < step ? icon('check', 10) : String(i + 1);
        const sep = i < labels.length - 1 ? '<span class="cs-inst-sep" aria-hidden="true"></span>' : '';
        return `<span class="cs-inst-step ${cls}"><span class="cs-inst-step-num">${num}</span><span>${esc(label)}</span></span>${sep}`;
      })
      .join('');
  }

  function renderBody() {
    if (step === 0) {
      const detectedCount = previewState.clients.filter((c) => c.detected).length;
      const rows = previewState.clients
        .map((c) => {
          const caps = c.caps.map((cap) => `<span class="cs-cap">${esc(cap)}</span>`).join('');
          const status = c.detected
            ? '<span class="cs-pill cs-pill-green">Detected</span>'
            : '<span class="cs-pill">Not found</span>';
          return `
            <label class="cs-check-row">
              <input type="checkbox" data-inst-client="${esc(c.id)}" ${c.selected ? 'checked' : ''}>
              <div class="cs-check-main">
                <div class="cs-check-top">
                  <span class="cs-check-name">${esc(c.name)}</span>
                  <span class="cs-caps">${caps}${status}</span>
                </div>
                <span class="cs-check-path">${esc(c.configPath)}</span>
              </div>
            </label>`;
        })
        .join('');

      return `
        <p class="cs-inst-lead">
          Detected ${detectedCount} local AI clients. Select which clients should register CaseSnap MCP automatically.
        </p>
        <div class="cs-list">${rows}</div>
        <div class="cs-note-bar">
          ${icon('info', 14)}
          <span>Existing MCP entries are preserved. Project source files are never modified.</span>
        </div>`;
    }

    if (step === 1) {
      return `
        <div class="cs-section">
          <div class="cs-section-head">
            <span class="cs-section-label">Install Directory</span>
            <span class="cs-pill">Per-user · No admin</span>
          </div>
          <div class="cs-path-bar">
            <span>%LOCALAPPDATA%\\CaseSnap\\</span>
            <span class="cs-dlg-subtitle-mono">~187 MB</span>
          </div>
        </div>

        <div class="cs-section">
          <div class="cs-section-head">
            <span class="cs-section-label">Components</span>
          </div>
          <div class="cs-list">
            <label class="cs-check-row">
              <input type="checkbox" checked disabled>
              <div class="cs-check-main">
                <div class="cs-check-top">
                  <span class="cs-check-name">CaseSnap Host &amp; self-contained .NET runtime</span>
                  <span class="cs-dlg-subtitle-mono">34 MB · Required</span>
                </div>
                <span class="cs-row-desc">Single-instance local host, SQLite store, and lightweight stdio launcher</span>
              </div>
            </label>
            <label class="cs-check-row">
              <input type="checkbox" data-inst-opt="chromium" ${opts.chromium ? 'checked' : ''}>
              <div class="cs-check-main">
                <div class="cs-check-top">
                  <span class="cs-check-name">Playwright Chromium (pinned version)</span>
                  <span class="cs-dlg-subtitle-mono">128 MB</span>
                </div>
                <span class="cs-row-desc">Lazy-loaded only during browser tests and Reproduce sessions</span>
              </div>
            </label>
            <label class="cs-check-row">
              <input type="checkbox" data-inst-opt="onnx" ${opts.onnx ? 'checked' : ''}>
              <div class="cs-check-main">
                <div class="cs-check-top">
                  <span class="cs-check-name">Local ONNX embedding model &amp; tokenizer</span>
                  <span class="cs-dlg-subtitle-mono">23 MB</span>
                </div>
                <span class="cs-row-desc">Offline semantic search across pages and test context</span>
              </div>
            </label>
          </div>
        </div>

        <div class="cs-section">
          <div class="cs-section-head">
            <span class="cs-section-label">Integration &amp; Startup</span>
          </div>
          <div class="cs-list">
            <label class="cs-row">
              <div class="cs-row-main">
                <div class="cs-row-title">Install shared testing Skill (SKILL.md)</div>
                <div class="cs-row-desc">Guides connected agents on test planning and evidence sync</div>
              </div>
              <span class="cs-switch"><input type="checkbox" data-inst-opt="skill" ${opts.skill ? 'checked' : ''}></span>
            </label>
            <label class="cs-row">
              <div class="cs-row-main">
                <div class="cs-row-title">Install lightweight lifecycle Hooks</div>
                <div class="cs-row-desc">Session recovery and result reminders for clients that support hooks</div>
              </div>
              <span class="cs-switch"><input type="checkbox" data-inst-opt="hooks" ${opts.hooks ? 'checked' : ''}></span>
            </label>
            <label class="cs-row">
              <div class="cs-row-main">
                <div class="cs-row-title">Start with Windows</div>
                <div class="cs-row-desc">Keep background host available in system tray after sign-in</div>
              </div>
              <span class="cs-switch"><input type="checkbox" data-inst-opt="startWithWindows" ${opts.startWithWindows ? 'checked' : ''}></span>
            </label>
          </div>
        </div>`;
    }

    if (step === 2) {
      const taskHtml = progressTasks
        .map((t) => {
          const ic =
            t.status === 'done'
              ? icon('check', 13)
              : t.status === 'active'
                ? icon('loader', 13)
                : icon('circle', 9);
          const rowCls = t.status === 'done' ? 'is-done' : t.status === 'active' ? 'is-active' : '';
          return `
            <div class="cs-task-row ${rowCls}">
              <span class="cs-task-icon">${ic}</span>
              <span>${esc(t.label)}</span>
              <span class="cs-task-meta">${esc(t.status === 'done' ? 'Done' : t.meta)}</span>
            </div>`;
        })
        .join('');

      return `
        <div class="cs-progress-box">
          <div class="cs-progress-head">
            <span class="cs-row-title">Installing CaseSnap (Preview)…</span>
            <span class="cs-dlg-subtitle-mono">${progressPct}%</span>
          </div>
          <div class="cs-progress-track" role="progressbar" aria-valuenow="${progressPct}" aria-valuemin="0" aria-valuemax="100">
            <div class="cs-progress-fill" style="width: ${progressPct}%"></div>
          </div>
          <div class="cs-dlg-subtitle-mono">${esc(activeDetail)}</div>
        </div>
        <div class="cs-task-list">${taskHtml}</div>`;
    }

    const connectedNames = previewState.clients
      .filter((c) => c.connected)
      .map((c) => c.name);

    return `
      <div class="cs-done-banner">
        <span class="cs-done-banner-icon">${icon('check-circle', 18)}</span>
        <div>
          <div class="cs-done-banner-title">CaseSnap is installed and verified</div>
          <div class="cs-done-banner-sub">Simulated setup completed. No local files or system settings were modified.</div>
        </div>
      </div>

      <div class="cs-kv-grid">
        <div class="cs-kv-item">
          <span class="cs-kv-k">Background Host</span>
          <span class="cs-kv-v">Running · 127.0.0.1:47831</span>
        </div>
        <div class="cs-kv-item">
          <span class="cs-kv-k">System Tray</span>
          <span class="cs-kv-v">Active · Notification area</span>
        </div>
        <div class="cs-kv-item">
          <span class="cs-kv-k">Connected Clients</span>
          <span class="cs-kv-v">${esc(connectedNames.length ? connectedNames.join(', ') : 'None selected')}</span>
        </div>
        <div class="cs-kv-item">
          <span class="cs-kv-k">Windows Startup</span>
          <span class="cs-kv-v">${opts.startWithWindows ? 'Enabled (background)' : 'Manual start'}</span>
        </div>
      </div>

      <div class="cs-note-bar">
        ${icon('info', 14)}
        <span>Next: inspect the Windows notification tray menu or return to the CaseSnap workspace.</span>
      </div>`;
  }

  function renderFooter() {
    if (step === 0) {
      const selectedCount = previewState.clients.filter((c) => c.selected).length;
      return `
        <button type="button" class="cs-btn cs-btn-ghost cs-btn-sm" data-action="rescan" ${scanning ? 'disabled' : ''}>
          ${icon('refresh-cw', 12)}<span>${scanning ? 'Scanning…' : 'Rescan clients'}</span>
        </button>
        <div class="cs-dlg-foot-actions">
          <button type="button" class="cs-btn" data-action="close">Cancel</button>
          <button type="button" class="cs-btn cs-btn-primary" data-testid="installer-next" data-action="next">
            Options (${selectedCount}) ${icon('chevron-right', 13)}
          </button>
        </div>`;
    }

    if (step === 1) {
      return `
        <button type="button" class="cs-btn cs-btn-ghost" data-testid="installer-back" data-action="back">Back</button>
        <div class="cs-dlg-foot-actions">
          <button type="button" class="cs-btn" data-action="close">Cancel</button>
          <button type="button" class="cs-btn cs-btn-primary" data-testid="installer-install" data-action="install">
            Install preview
          </button>
        </div>`;
    }

    if (step === 2) {
      return `
        <span class="cs-dlg-foot-note">Simulated install · No system changes</span>
        <div class="cs-dlg-foot-actions">
          <button type="button" class="cs-btn" data-testid="installer-cancel" data-action="cancel-install">Cancel</button>
        </div>`;
    }

    return `
      <div class="cs-dlg-foot-actions">
        <button type="button" class="cs-btn cs-btn-ghost cs-btn-sm" data-action="restart-wizard">Run again</button>
        <button type="button" class="cs-btn cs-btn-sm" data-action="open-tray">System tray preview</button>
      </div>
      <div class="cs-dlg-foot-actions">
        <button type="button" class="cs-btn cs-btn-primary" data-testid="installer-done" data-action="finish">
          Open CaseSnap
        </button>
      </div>`;
  }

  function draw() {
    const prevBody = dialog.querySelector('.cs-dlg-body');
    const prevScroll = prevBody ? prevBody.scrollTop : 0;
    dialog.innerHTML = `
      <div class="cs-dlg-head">
        <div class="cs-dlg-title-group">
          ${BRAND_SVG(16)}
          <h2 class="cs-dlg-title" id="cs-installer-title">CaseSnap Setup</h2>
          <span class="cs-dlg-subtitle-mono">casesnap-mcp-setup.exe</span>
          <span class="cs-dlg-preview-pill">Preview</span>
        </div>
        <button type="button" class="cs-dlg-close" data-testid="dialog-close" data-action="close" aria-label="Close installer">
          ${icon('x', 15)}
        </button>
      </div>

      <div class="cs-inst-steps" aria-label="Installer steps">${renderStepper()}</div>
      <div class="cs-dlg-body">${renderBody()}</div>
      <div class="cs-dlg-foot">${renderFooter()}</div>
    `;
    const nextBody = dialog.querySelector('.cs-dlg-body');
    if (nextBody && prevScroll > 0) nextBody.scrollTop = prevScroll;
  }

  dialog.addEventListener('click', (e) => {
    const actionEl = e.target.closest('[data-action]');
    if (!actionEl) return;
    const action = actionEl.getAttribute('data-action');
    if (action === 'close') {
      close();
    } else if (action === 'rescan') {
      scanning = true;
      draw();
      trackTimeout(() => {
        scanning = false;
        draw();
        notify(ctx, 'Scanned installed AI clients (preview)');
      }, 380);
    } else if (action === 'next') {
      step = 1;
      draw();
    } else if (action === 'back') {
      step = 0;
      draw();
    } else if (action === 'install') {
      startInstall();
    } else if (action === 'cancel-install') {
      clearAllTimers();
      step = 1;
      draw();
      notify(ctx, 'Preview installation cancelled');
    } else if (action === 'restart-wizard') {
      step = 0;
      draw();
    } else if (action === 'open-tray') {
      switchDialog(ctx, 'tray');
    } else if (action === 'finish') {
      close();
      if (typeof location !== 'undefined' && location.hash === '#installer') {
        navigate(ctx, `#${(ctx && ctx.run && ctx.run.ticket) || 'AUTH-123'}/pipeline`);
      }
      notify(ctx, 'CaseSnap host ready (preview)');
    }
  });

  dialog.addEventListener('change', (e) => {
    const cid = e.target.getAttribute('data-inst-client');
    if (cid) {
      const client = previewState.clients.find((c) => c.id === cid);
      if (client) {
        client.selected = Boolean(e.target.checked);
        draw();
      }
      return;
    }
    const optKey = e.target.getAttribute('data-inst-opt');
    if (optKey && Object.prototype.hasOwnProperty.call(opts, optKey)) {
      opts[optKey] = Boolean(e.target.checked);
    }
  });

  draw();
  return close;
}

// ============================================================================
// 3. SYSTEM TRAY PREVIEW DIALOG
// ============================================================================
function renderTray(ctx) {
  const host = createDialogHost('cs-dlg-tray', 'dialog-tray', 'cs-tray-title');
  const { dialog, close, trackTimeout } = host;

  const STATUS_META = {
    idle: {
      label: 'Idle',
      dot: 'cs-dot-green',
      header: 'CaseSnap · Idle',
      sub: 'Background host ready · 46 MB · 0 browsers',
    },
    running: {
      label: 'Running',
      dot: 'cs-dot-blue',
      header: 'CaseSnap · Running',
      sub: 'AUTH-124 · Running E03 · Opening login page…',
    },
    attention: {
      label: 'Attention',
      dot: 'cs-dot-amber',
      header: 'CaseSnap · Attention required',
      sub: 'AUTH-123 · 1 failed assertion (E03)',
    },
    disconnected: {
      label: 'Disconnected',
      dot: 'cs-dot-muted',
      header: 'CaseSnap · Disconnected',
      sub: 'Host stopped · Select Restart to reconnect',
    },
  };

  let menuOpen = true;
  let recentExpanded = false;
  let quitConfirmOpen = false;
  let busyLabel = '';

  function draw() {
    const meta = STATUS_META[previewState.trayStatus] || STATUS_META.running;

    const statusBtns = Object.entries(STATUS_META)
      .map(([key, cfg]) => {
        const active = previewState.trayStatus === key;
        return `
          <button type="button" class="cs-seg-btn ${active ? 'is-active' : ''}" data-testid="tray-state-${esc(key)}" data-tray-state="${esc(key)}" aria-pressed="${active}">
            <span class="cs-dot ${cfg.dot}" aria-hidden="true"></span>
            <span>${esc(cfg.label)}</span>
          </button>`;
      })
      .join('');

    const recentRunsHtml = recentExpanded
      ? `
        <div class="cs-tray-submenu" role="group" aria-label="Recent runs">
          <button type="button" class="cs-tray-subitem" data-tray-run="#AUTH-123/pipeline">
            <span class="cs-dot cs-dot-red" aria-hidden="true"></span>
            <span class="cs-tray-subitem-id">AUTH-123</span>
            <span class="cs-tray-subitem-title">Account Lockout</span>
          </button>
          <button type="button" class="cs-tray-subitem" data-tray-run="#AUTH-124/pipeline">
            <span class="cs-dot cs-dot-blue" aria-hidden="true"></span>
            <span class="cs-tray-subitem-id">AUTH-124</span>
            <span class="cs-tray-subitem-title">Session Refresh</span>
          </button>
          <button type="button" class="cs-tray-subitem" data-tray-run="#PAY-042/pipeline">
            <span class="cs-dot cs-dot-green" aria-hidden="true"></span>
            <span class="cs-tray-subitem-id">PAY-042</span>
            <span class="cs-tray-subitem-title">Card Checkout</span>
          </button>
          <button type="button" class="cs-tray-subitem" data-tray-run="#TLS-101/pipeline">
            <span class="cs-dot cs-dot-amber" aria-hidden="true"></span>
            <span class="cs-tray-subitem-id">TLS-101</span>
            <span class="cs-tray-subitem-title">Local HTTPS</span>
          </button>
        </div>`
      : '';

    const quitConfirmHtml = quitConfirmOpen
      ? previewState.trayStatus === 'running'
        ? `
          <div class="cs-tray-confirm" data-testid="tray-quit-confirm" role="alertdialog" aria-label="Quit with active run">
            <div class="cs-tray-confirm-head">
              <span class="cs-tray-warn-icon">${icon('alert-triangle', 15)}</span>
              <span>Active run in progress (AUTH-124)</span>
            </div>
            <p class="cs-tray-confirm-body">
              Stopping now will flush SQLite WAL, preserve collected evidence, and cleanly close the active browser context.
            </p>
            <div class="cs-tray-confirm-actions">
              <button type="button" class="cs-btn cs-btn-sm" data-action="cancel-quit">Keep running</button>
              <button type="button" class="cs-btn cs-btn-sm cs-btn-danger" data-testid="tray-quit-force" data-action="confirm-quit">
                Flush &amp; Quit
              </button>
            </div>
          </div>`
        : `
          <div class="cs-tray-confirm" data-testid="tray-quit-confirm" role="alertdialog" aria-label="Quit CaseSnap host">
            <div class="cs-tray-confirm-head">
              <span>Stop CaseSnap background host?</span>
            </div>
            <p class="cs-tray-confirm-body">
              AI clients will not be able to reach CaseSnap MCP until the host is started again.
            </p>
            <div class="cs-tray-confirm-actions">
              <button type="button" class="cs-btn cs-btn-sm" data-action="cancel-quit">Cancel</button>
              <button type="button" class="cs-btn cs-btn-sm cs-btn-danger" data-testid="tray-quit-force" data-action="confirm-quit">
                Quit host
              </button>
            </div>
          </div>`
      : '';

    const popupHtml = menuOpen
      ? `
        <div class="cs-tray-popup" data-testid="tray-menu" role="menu" aria-label="CaseSnap tray menu">
          <div class="cs-tray-popup-head">
            <div class="cs-tray-popup-status">
              <span class="cs-dot ${meta.dot}" aria-hidden="true"></span>
              <span>${esc(busyLabel || meta.header)}</span>
            </div>
            <div class="cs-tray-popup-sub">${esc(meta.sub)}</div>
          </div>
          <div class="cs-tray-sep" role="separator"></div>

          <button type="button" class="cs-tray-item is-primary" role="menuitem" data-action="open-app">
            <span class="cs-tray-item-icon">${icon('app-window', 14)}</span>
            <span>Open CaseSnap</span>
          </button>

          <button type="button" class="cs-tray-item" role="menuitem" aria-expanded="${recentExpanded}" data-action="toggle-recent">
            <span class="cs-tray-item-icon">${icon('clock', 14)}</span>
            <span>Recent Runs</span>
            <span class="cs-tray-item-end">${icon(recentExpanded ? 'chevron-down' : 'chevron-right', 13)}</span>
          </button>
          ${recentRunsHtml}

          <button type="button" class="cs-tray-item" role="menuitem" data-action="open-settings">
            <span class="cs-tray-item-icon">${icon('settings', 14)}</span>
            <span>Settings</span>
          </button>

          <div class="cs-tray-sep" role="separator"></div>

          <button type="button" class="cs-tray-item" role="menuitemcheckbox" aria-checked="${previewState.startWithWindows}" data-action="toggle-startup">
            <span class="cs-tray-item-icon">${previewState.startWithWindows ? icon('check', 14) : ''}</span>
            <span>Start with Windows</span>
          </button>

          <button type="button" class="cs-tray-item" role="menuitem" data-action="check-updates">
            <span class="cs-tray-item-icon">${icon('refresh-cw', 13)}</span>
            <span>Check for Updates</span>
          </button>

          <div class="cs-tray-sep" role="separator"></div>

          <button type="button" class="cs-tray-item" role="menuitem" data-action="restart-host">
            <span class="cs-tray-item-icon">${icon('refresh-cw', 13)}</span>
            <span>Restart</span>
          </button>

          <button type="button" class="cs-tray-item is-danger" role="menuitem" data-testid="tray-quit" data-action="request-quit">
            <span class="cs-tray-item-icon">${icon('power', 13)}</span>
            <span>Quit</span>
          </button>
        </div>`
      : `<div class="cs-tray-closed-hint">Tray menu dismissed · Click the CaseSnap tray icon below to reopen.</div>`;

    dialog.innerHTML = `
      <div class="cs-dlg-head">
        <div class="cs-dlg-title-group">
          <h2 class="cs-dlg-title" id="cs-tray-title">System Tray</h2>
          <span class="cs-dlg-preview-pill">Preview</span>
        </div>
        <button type="button" class="cs-dlg-close" data-testid="dialog-close" data-action="close" aria-label="Close system tray preview">
          ${icon('x', 15)}
        </button>
      </div>

      <div class="cs-dlg-body cs-dlg-body-compact">
        <div class="cs-tray-controls">
          <span class="cs-section-label">Host state</span>
          <div class="cs-segmented" role="group" aria-label="Simulated tray state">${statusBtns}</div>
        </div>

        <div class="cs-tray-stage">
          <div class="cs-tray-desktop">
            ${quitConfirmHtml}
            ${popupHtml}
          </div>

          <div class="cs-taskbar" aria-label="Simulated Windows taskbar">
            <div class="cs-taskbar-left">
              <span>Windows notification area</span>
            </div>
            <div class="cs-taskbar-right">
              ${icon('chevron-up', 12)}
              <button type="button" class="cs-tray-icon-btn" data-action="toggle-menu" title="CaseSnap (${esc(meta.label)}) — Click to toggle menu" aria-label="CaseSnap tray icon">
                ${BRAND_SVG(13)}
                <span class="cs-tray-badge ${meta.dot}" aria-hidden="true"></span>
              </button>
              ${icon('wifi', 13)}
              ${icon('volume-2', 13)}
              <div class="cs-taskbar-clock" aria-hidden="true">
                <span>14:09</span>
                <span>12/30/2026</span>
              </div>
            </div>
          </div>
        </div>
      </div>

      <div class="cs-dlg-foot">
        <span class="cs-dlg-foot-note">Closing dashboard keeps background host active</span>
        <div class="cs-dlg-foot-actions">
          <button type="button" class="cs-btn cs-btn-sm" data-action="open-settings">Settings</button>
          <button type="button" class="cs-btn cs-btn-primary cs-btn-sm" data-action="close">Done</button>
        </div>
      </div>
    `;
  }

  dialog.addEventListener('click', (e) => {
    const stateBtn = e.target.closest('[data-tray-state]');
    if (stateBtn) {
      previewState.trayStatus = stateBtn.getAttribute('data-tray-state');
      quitConfirmOpen = false;
      menuOpen = true;
      busyLabel = '';
      draw();
      return;
    }

    const runBtn = e.target.closest('[data-tray-run]');
    if (runBtn) {
      const hash = runBtn.getAttribute('data-tray-run');
      close();
      navigate(ctx, hash);
      notify(ctx, `Opened ${hash.slice(1).split('/')[0]}`);
      return;
    }

    const actionEl = e.target.closest('[data-action]');
    if (!actionEl) return;
    const action = actionEl.getAttribute('data-action');

    if (action === 'close') {
      close();
    } else if (action === 'toggle-menu') {
      menuOpen = !menuOpen;
      if (!menuOpen) quitConfirmOpen = false;
      draw();
    } else if (action === 'open-app') {
      const targetTicket = (ctx && ctx.run && ctx.run.ticket) || 'AUTH-123';
      close();
      navigate(ctx, `#${targetTicket}/pipeline`);
      notify(ctx, 'Opened CaseSnap workspace');
    } else if (action === 'toggle-recent') {
      recentExpanded = !recentExpanded;
      draw();
    } else if (action === 'open-settings') {
      switchDialog(ctx, 'settings');
    } else if (action === 'toggle-startup') {
      previewState.startWithWindows = !previewState.startWithWindows;
      draw();
      notify(
        ctx,
        previewState.startWithWindows
          ? 'Start with Windows enabled (preview)'
          : 'Start with Windows disabled (preview)'
      );
    } else if (action === 'check-updates') {
      busyLabel = 'Checking for updates…';
      draw();
      trackTimeout(() => {
        busyLabel = '';
        previewState.updateStatus = 'Up to date · v1.0.0 (checked just now)';
        draw();
        notify(ctx, 'CaseSnap v1.0.0 is up to date (preview)');
      }, 480);
    } else if (action === 'restart-host') {
      quitConfirmOpen = false;
      busyLabel = 'Restarting host…';
      draw();
      trackTimeout(() => {
        busyLabel = '';
        previewState.trayStatus = 'idle';
        draw();
        notify(ctx, 'Background host restarted (preview)');
      }, 550);
    } else if (action === 'request-quit') {
      quitConfirmOpen = true;
      draw();
    } else if (action === 'cancel-quit') {
      quitConfirmOpen = false;
      draw();
    } else if (action === 'confirm-quit') {
      const wasRunning = previewState.trayStatus === 'running';
      quitConfirmOpen = false;
      previewState.trayStatus = 'disconnected';
      menuOpen = false;
      draw();
      notify(
        ctx,
        wasRunning
          ? 'Active run flushed safely · SQLite & evidence preserved (preview)'
          : 'Background host stopped (preview)'
      );
    }
  });

  draw();
  return close;
}

// ============================================================================
// PUBLIC CONTRACT
// ============================================================================
export function openDialog(name, ctx = {}) {
  switch (name) {
    case 'settings':
      return renderSettings(ctx);
    case 'installer':
      return renderInstaller(ctx);
    case 'tray':
      return renderTray(ctx);
    default:
      return () => {};
  }
}
