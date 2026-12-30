import { mountLiveDetail } from './live-detail.js';
import { loadAccount, openProfiles } from './live-profiles.js';
import { coverageSummary, mountCoverage, setCoveragePreference as setLocalCoveragePref } from '/shared/coverage.js';

window.caseSnapLive = true;

const $ = (id) => document.getElementById(id);
const esc = (v) => String(v ?? '').replace(/[&<>"']/g, (c) => ({
  '&': '&amp;',
  '<': '&lt;',
  '>': '&gt;',
  '"': '&quot;',
  "'": '&#39;'
}[c]));

const THEME_KEY = 'casesnap.theme';
const SAMPLE_PROMPT = 'Use casesnap-mcp to test this ticket on http://localhost:5173, create the test cases, and collect evidence.';
const ACTIVE_RUN_STATUSES = new Set(['planning', 'queued', 'running', 'waitingforagent']);
const DONE_CASE_STATUSES = new Set(['passed', 'failed', 'blocked', 'cancelled']);

const ICONS = {
  pipeline: '<svg class="cs-icon" width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><circle cx="6" cy="6" r="2.5"/><circle cx="18" cy="6" r="2.5"/><circle cx="12" cy="18" r="2.5"/><path d="M8.5 6h7M7.2 8.2 10.8 15.8M16.8 8.2 13.2 15.8"/></svg>',
  evidence: '<svg class="cs-icon" width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><rect x="3" y="4" width="18" height="16" rx="2"/><circle cx="8.5" cy="9.5" r="1.5"/><path d="m21 15-4.5-4.5L7 20"/></svg>',
  chevronDown: '<svg class="cs-icon" width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round"><path d="m6 9 6 6 6-6"/></svg>',
  chevronRight: '<svg class="cs-icon" width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round"><path d="m9 18 6-6-6-6"/></svg>',
  user: '<svg class="cs-icon" width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="8" r="4"/><path d="M4 20a8 8 0 0 1 16 0"/></svg>',
  settings: '<svg class="cs-icon" width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="3"/><path d="M19.4 15a1.65 1.65 0 0 0 .33 1.82l.06.06a2 2 0 1 1-2.83 2.83l-.06-.06a1.65 1.65 0 0 0-1.82-.33 1.65 1.65 0 0 0-1 1.51V21a2 2 0 1 1-4 0v-.09a1.65 1.65 0 0 0-1-1.51 1.65 1.65 0 0 0-1.82.33l-.06.06a2 2 0 1 1-2.83-2.83l.06-.06a1.65 1.65 0 0 0 .33-1.82 1.65 1.65 0 0 0-1.51-1H3a2 2 0 1 1 0-4h.09a1.65 1.65 0 0 0 1.51-1 1.65 1.65 0 0 0-.33-1.82l-.06-.06a2 2 0 1 1 2.83-2.83l.06.06a1.65 1.65 0 0 0 1.82.33h.01a1.65 1.65 0 0 0 1-1.51V3a2 2 0 1 1 4 0v.09a1.65 1.65 0 0 0 1 1.51 1.65 1.65 0 0 0 1.82-.33l.06-.06a2 2 0 1 1 2.83 2.83l-.06.06a1.65 1.65 0 0 0-.33 1.82v.01a1.65 1.65 0 0 0 1.51 1H21a2 2 0 1 1 0 4h-.09a1.65 1.65 0 0 0-1.51 1Z"/></svg>',
  sidebar: '<svg class="cs-icon" width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><rect x="3" y="4" width="18" height="16" rx="2"/><path d="M9 4v16"/></svg>',
  close: '<svg class="cs-icon" width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M18 6 6 18M6 6l12 12"/></svg>'
};

const statusKey = (v) => String(v || 'Pending').trim().toLowerCase();
const readThemePref = () => {
  try {
    const val = localStorage.getItem(THEME_KEY);
    return val === 'dark' || val === 'light' || val === 'system' ? val : 'light';
  } catch {
    return 'light';
  }
};
const resolveTheme = (pref) => {
  if (pref === 'system') {
    return window.matchMedia?.('(prefers-color-scheme: dark)').matches ? 'dark' : 'light';
  }
  return pref === 'dark' ? 'dark' : 'light';
};
const applyTheme = (pref) => {
  document.documentElement.dataset.theme = resolveTheme(pref);
};

const state = {
  runs: [],
  project: '',
  run: null,
  accountLabel: 'Choose account',
  accountKey: '',
  accountReqSeq: 0,
  profileDialogOpen: false,
  tab: 'pipeline',
  query: '',
  filter: 'issues',
  selected: null,
  detailMode: null,
  checked: new Set(),
  groups: new Map(),
  evidenceAutoOpened: false,
  cleanup: null,
  pollTimer: null,
  themePref: readThemePref()
};

function safeHttpUrl(value) {
  if (!value) return '';
  try {
    const parsed = new URL(String(value).trim());
    return parsed.protocol === 'http:' || parsed.protocol === 'https:' ? parsed.href : '';
  } catch {
    return '';
  }
}

function safeDownloadUrl(value) {
  if (!value) return '';
  try {
    const parsed = new URL(String(value), location.origin);
    if (parsed.origin === location.origin && parsed.pathname.startsWith('/api/exports/')) {
      return parsed.pathname;
    }
  } catch {
    // Ignore malformed export URLs.
  }
  return '';
}

function formatBytes(bytes) {
  const n = Number(bytes) || 0;
  if (n < 1024) return `${n} B`;
  if (n < 1024 * 1024) return `${(n / 1024).toFixed(1)} KB`;
  return `${(n / (1024 * 1024)).toFixed(1)} MB`;
}

function formatDuration(ms) {
  const n = Number(ms) || 0;
  if (n <= 0) return '';
  if (n < 1000) return `${Math.round(n)}ms`;
  return `${(n / 1000).toFixed(1)}s`;
}

function toast(html, { isError = false, timeoutMs = 4500 } = {}) {
  const host = $('toast-host');
  if (!host) return;
  const el = document.createElement('div');
  el.className = `live-toast${isError ? ' is-error' : ''}`;
  el.setAttribute('role', isError ? 'alert' : 'status');
  el.innerHTML = html;
  host.append(el);
  if (timeoutMs > 0) {
    setTimeout(() => el.remove(), timeoutMs);
  }
}

async function request(path, options = {}) {
  const method = String(options.method || 'GET').toUpperCase();
  const isMutation = method !== 'GET' && method !== 'HEAD';
  const headers = {
    Accept: 'application/json',
    ...(isMutation ? { 'Content-Type': 'application/json', 'X-CaseSnap': '1' } : {}),
    ...(options.headers || {})
  };
  const response = await fetch(path, { cache: 'no-store', ...options, headers });
  const text = await response.text();
  let data = null;
  if (text) {
    try {
      data = JSON.parse(text);
    } catch {
      data = { raw: text };
    }
  }
  if (!response.ok) {
    const err = new Error(data?.error || data?.message || `HTTP ${response.status}`);
    err.status = response.status;
    err.payload = data;
    throw err;
  }
  return data;
}

function normalizeCoverage(cov) {
  if (!cov || typeof cov !== 'object') return null;
  const scope = cov.measurementScope || (String(cov.scopeLabel || '').toLowerCase() === 'changed lines' ? 'changed_lines' : cov.scopeLabel || '');
  return scope && !cov.measurementScope ? { ...cov, measurementScope: scope } : cov;
}

function normalizeRun(r) {
  const envUrl = safeHttpUrl(r.environment || r.url || '');
  return {
    ...r,
    id: r.runId || r.id,
    project: r.projectId || r.project || '',
    ticket: r.ticketId || r.ticket || r.runId || r.id,
    title: r.title || r.ticketId || r.runId || r.id,
    url: envUrl,
    environment: r.environment || r.url || '',
    coverage: normalizeCoverage(r.coverage)
  };
}

function resolveRunUrl(run) {
  const base = safeHttpUrl(run.environment || run.url || '');
  const firstStep = (run.cases || []).find((c) => c.steps?.length && c.steps[0]?.value);
  const rawVal = firstStep?.steps?.[0]?.value;
  if (rawVal) {
    const abs = safeHttpUrl(rawVal);
    if (abs) return abs;
    if (base) {
      try {
        const joined = new URL(rawVal, base);
        if (joined.protocol === 'http:' || joined.protocol === 'https:') return joined.href;
      } catch {
        // Keep base URL.
      }
    }
  }
  return base;
}

function casesOf(run) {
  return Array.isArray(run?.cases) ? run.cases : [];
}

function typeOf(c) {
  return statusKey(c.type) === 'browser' ? 'browser' : 'unit';
}

function caseIdOf(c) {
  return c.caseId || c.id || '';
}

function artifactContentUrl(a, runId) {
  if (a?.contentUrl || a?.url) return a.contentUrl || a.url;
  const aid = a?.artifactId || a?.id;
  if (aid && runId) {
    return `/api/runs/${encodeURIComponent(runId)}/evidence/artifacts/${encodeURIComponent(aid)}/content`;
  }
  return '';
}

function artifactsOf(c) {
  const runId = state.run?.id || '';
  return (c.attempts || [])
    .flatMap((a) => a.artifacts || [])
    .filter((a) => !a.isDeleted)
    .map((a) => (a.contentUrl || a.url ? a : { ...a, contentUrl: artifactContentUrl(a, runId) }));
}

function firstArtifact(c, kind) {
  const found = artifactsOf(c).find((a) => String(a.kind || '').toLowerCase() === kind);
  return found?.contentUrl || found?.url || '';
}

function counts(run) {
  const list = casesOf(run);
  return {
    total: list.length,
    done: list.filter((c) => DONE_CASE_STATUSES.has(statusKey(c.status))).length,
    passed: list.filter((c) => statusKey(c.status) === 'passed').length,
    failed: list.filter((c) => statusKey(c.status) === 'failed').length,
    blocked: list.filter((c) => statusKey(c.status) === 'blocked').length
  };
}

function groupKey(type) {
  return `${state.run?.id || ''}:${state.tab}:${type}`;
}

function isGroupOpen(type) {
  const k = groupKey(type);
  if (state.groups.has(k)) return state.groups.get(k);
  return true;
}

function setGroupOpen(type, open) {
  state.groups.set(groupKey(type), Boolean(open));
}

function detailItem(c) {
  const arts = artifactsOf(c);
  const last = (c.attempts || []).at(-1);
  return {
    ...c,
    id: caseIdOf(c),
    name: c.title || c.name || caseIdOf(c),
    type: typeOf(c) === 'browser' ? 'Browser' : 'Unit',
    status: c.status || 'Pending',
    duration: formatDuration(last?.durationMs ?? c.durationMs),
    error: c.error || last?.summary || last?.failedStep || '',
    image: firstArtifact(c, 'screenshot'),
    video: firstArtifact(c, 'video'),
    trace: firstArtifact(c, 'trace'),
    raw: c,
    artifacts: arts
  };
}

function groupCases(list) {
  return ['browser', 'unit']
    .map((type) => ({ type, cases: list.filter((c) => typeOf(c) === type) }))
    .filter((g) => g.cases.length > 0);
}

function filterCases(all, mode) {
  let list = all;
  if (mode === 'evidence') {
    if (state.filter === 'issues') {
      list = list.filter((c) => ['failed', 'blocked'].includes(statusKey(c.status)));
    } else if (state.filter === 'media') {
      list = list.filter((c) => artifactsOf(c).length > 0);
    }
  }
  const q = state.query.trim().toLowerCase();
  if (q) {
    list = list.filter((c) =>
      caseIdOf(c).toLowerCase().includes(q) ||
      String(c.title || c.name || '').toLowerCase().includes(q) ||
      String(c.status || '').toLowerCase().includes(q)
    );
  }
  return list;
}

function statusGlyph(s) {
  if (s === 'passed') return '✓';
  if (s === 'failed') return '×';
  if (s === 'blocked') return '△';
  if (s === 'running') return '●';
  return '○';
}

function projectsFromRuns() {
  return [...new Set(state.runs.map((r) => r.project).filter(Boolean))];
}

function ticketsForProject(project) {
  const byTicket = new Map();
  for (const r of state.runs) {
    if (project && r.project !== project) continue;
    const prev = byTicket.get(r.ticket);
    if (!prev || String(r.updatedAt || '') > String(prev.updatedAt || '')) {
      byTicket.set(r.ticket, r);
    }
  }
  return [...byTicket.values()];
}

function renderSidebar() {
  const projects = projectsFromRuns();
  const select = $('project-select');
  if (select) {
    select.innerHTML = projects.map((p) => `<option value="${esc(p)}">${esc(p)}</option>`).join('');
    if (projects.length > 0) {
      if (!projects.includes(state.project)) state.project = projects[0];
      select.value = state.project;
    }
  }

  const nav = $('sidebar-runs');
  if (!nav) return;
  const tickets = ticketsForProject(state.project);
  nav.innerHTML = tickets.map((r) => {
    const verdict = r.verdict && r.verdict !== 'Pending' ? r.verdict : (r.status || 'Pending');
    const vk = statusKey(verdict);
    const selected = r.id === state.run?.id;
    return `<button type="button" class="live-ticket${selected ? ' is-selected' : ''}" data-run="${esc(r.id)}" aria-current="${selected ? 'page' : 'false'}">
      <span class="live-ticket-top">
        <span class="live-ticket-id mono">${esc(r.ticket)}</span>
        <span class="live-ticket-status rail-hide is-${esc(vk)}">${esc(verdict)}</span>
      </span>
      <span class="live-ticket-title rail-hide">${esc(r.title)}</span>
    </button>`;
  }).join('');

  nav.querySelectorAll('[data-run]').forEach((btn) => {
    btn.addEventListener('click', async () => {
      const next = state.runs.find((x) => x.id === btn.dataset.run);
      if (!next) return;
      $('app-shell')?.classList.remove('is-drawer-open');
      if (next.id === state.run?.id) return;
      teardown();
      state.run = next;
      state.selected = null;
      state.checked.clear();
      state.evidenceAutoOpened = false;
      await loadRun(false);
      await syncAccount(true);
      render();
      schedulePolling();
    });
  });
}

function rowHtml(c) {
  const id = caseIdOf(c);
  const s = statusKey(c.status);
  const arts = artifactsOf(c);
  const kindLabels = [...new Set(arts.map((a) => String(a.kind || '').toLowerCase()).filter(Boolean))];
  const canRepro = typeOf(c) === 'browser' && ['failed', 'blocked'].includes(s);
  const checked = state.checked.has(id);
  const selected = state.selected === id && state.detailMode === 'case';
  return `<article class="live-row is-${esc(s)}${selected ? ' is-selected' : ''}" data-testid="case-${esc(id)}" tabindex="0">
    <input type="checkbox" class="live-check" data-check="${esc(id)}" aria-label="Select ${esc(id)}"${checked ? ' checked' : ''}>
    <span class="live-status" aria-hidden="true">${statusGlyph(s)}</span>
    <span class="live-case-id mono">${esc(id)}</span>
    <span class="live-row-title">${esc(c.title || c.name || id)}</span>
    ${kindLabels.length ? `<span class="live-artifacts mono">${kindLabels.map((k) => `<span class="live-art-pill">${esc(k)}</span>`).join('')}</span>` : ''}
    ${canRepro ? `<button type="button" class="live-repro" data-testid="reproduce" data-reproduce="${esc(id)}">Reproduce</button>` : ''}
  </article>`;
}

function groupHtml(g) {
  const open = isGroupOpen(g.type);
  const label = g.type === 'browser' ? 'Playwright Tests' : 'Unit Tests';
  const failed = g.cases.filter((c) => statusKey(c.status) === 'failed').length;
  const blocked = g.cases.filter((c) => statusKey(c.status) === 'blocked').length;
  const passed = g.cases.filter((c) => statusKey(c.status) === 'passed').length;
  const countLabel = `${g.cases.length} ${g.cases.length === 1 ? 'test' : 'tests'}`;
  return `<section class="live-group" data-testid="group-${g.type}" aria-expanded="${open ? 'true' : 'false'}">
    <button type="button" class="live-group-head" data-group="${g.type}" aria-expanded="${open ? 'true' : 'false'}">
      <span class="live-group-chev" aria-hidden="true">${open ? ICONS.chevronDown : ICONS.chevronRight}</span>
      <strong class="live-group-title">${label}</strong>
      <span class="live-group-count mono">${countLabel}</span>
      <span class="live-group-badges">
        ${failed ? `<span class="live-badge is-failed">${failed} failed</span>` : ''}
        ${blocked ? `<span class="live-badge is-blocked">${blocked} blocked</span>` : ''}
        ${passed ? `<span class="live-badge is-passed">${passed} passed</span>` : ''}
      </span>
    </button>
    ${open ? `<div class="live-group-rows">${g.cases.map(rowHtml).join('')}</div>` : ''}
  </section>`;
}

function incompleteBannerHtml() {
  if (!state.run?.evidenceIncomplete) return '';
  return `<div class="live-banner is-warn" data-testid="evidence-incomplete-banner" role="status">
    Evidence incomplete. Some files were deleted. Original test cases and verdict are preserved.
  </div>`;
}

function groupsHtml(mode) {
  const filtered = filterCases(casesOf(state.run), mode);
  if (!filtered.length) {
    return `<div class="live-empty-inline">No matching test cases.</div>`;
  }
  return groupCases(filtered).map(groupHtml).join('');
}

function pipelineHtml() {
  const c = counts(state.run);
  const covHtml = state.run.coverage ? coverageSummary(state.run) : '';
  return `${incompleteBannerHtml()}
  <div class="live-summary">
    <strong class="live-summary-main">${c.done}/${c.total} completed</strong>
    <span class="live-summary-stat passed">✓ ${c.passed} passed</span>
    ${c.failed ? `<span class="live-summary-stat failed">× ${c.failed} failed</span>` : ''}
    ${c.blocked ? `<span class="live-summary-stat blocked">△ ${c.blocked} blocked</span>` : ''}
    ${covHtml ? `<span class="live-summary-cov">${covHtml}</span>` : ''}
  </div>
  <div class="live-toolbar">
    <div class="live-toolbar-group">
      <button type="button" class="live-btn" data-expand="all" data-testid="expand-all">Expand all</button>
      <button type="button" class="live-btn" data-expand="none" data-testid="collapse-all">Collapse all</button>
    </div>
    <input id="case-search" class="live-search" type="search" value="${esc(state.query)}" placeholder="Filter cases…" aria-label="Filter cases">
  </div>
  <div class="live-groups" id="live-groups">${groupsHtml('pipeline')}</div>`;
}

function deleteButtonHtml() {
  if (state.checked.size === 0) return '';
  return `<button type="button" class="live-btn live-btn-danger" data-testid="btn-delete-evidence">Delete evidence (${state.checked.size})</button>`;
}

function evidenceHtml() {
  const all = casesOf(state.run);
  const issuesCount = all.filter((c) => ['failed', 'blocked'].includes(statusKey(c.status))).length;
  const mediaCount = all.filter((c) => artifactsOf(c).length > 0).length;
  return `<div class="live-evidence" data-testid="evidence-screen">
    ${incompleteBannerHtml()}
    <div class="live-toolbar">
      <div class="live-seg" role="group" aria-label="Filter evidence">
        <button type="button" class="live-seg-btn" data-filter="issues" data-testid="issues" aria-pressed="${state.filter === 'issues'}">Issues <span class="mono">${issuesCount}</span></button>
        <button type="button" class="live-seg-btn" data-filter="media" data-testid="with-media" aria-pressed="${state.filter === 'media'}">With media <span class="mono">${mediaCount}</span></button>
        <button type="button" class="live-seg-btn" data-filter="all" data-testid="evidence-all" aria-pressed="${state.filter === 'all'}">All <span class="mono">${all.length}</span></button>
      </div>
      <div class="live-toolbar-right">
        <input id="case-search" class="live-search" type="search" value="${esc(state.query)}" placeholder="Filter evidence…" aria-label="Filter evidence">
        <span id="live-delete-slot">${deleteButtonHtml()}</span>
        <button type="button" class="live-btn" data-testid="btn-export-open">Export report</button>
      </div>
    </div>
    <div class="live-groups" id="live-groups">${groupsHtml('evidence')}</div>
  </div>`;
}

function renderEnvMeta() {
  const meta = $('env-meta');
  if (!meta || !state.run) return;
  const url = safeHttpUrl(state.run.url);
  const urlDisplay = url ? url.replace(/\/$/, '') : '';
  meta.innerHTML = `${url ? `<a class="env-meta-item mono live-env-url" data-testid="env-url" href="${esc(url)}" target="_blank" rel="noopener noreferrer">${esc(urlDisplay)}</a>` : ''}
    <button type="button" data-testid="profiles-open" class="live-account" title="Manage login profiles for this URL">
      <span class="btn-ico" aria-hidden="true">${ICONS.user}</span>
      <span data-account-label>${esc(state.accountLabel || 'Choose account')}</span>
    </button>`;
}

function updateAccountDom() {
  const labelEl = $('env-meta')?.querySelector('[data-account-label]');
  if (labelEl) labelEl.textContent = state.accountLabel || 'Choose account';
}

async function syncAccount(force = false) {
  if (!state.run || !state.run.project || !state.run.url) {
    state.accountLabel = 'Choose account';
    state.accountKey = '';
    updateAccountDom();
    return;
  }
  const key = `${state.run.project}|${state.run.url}`;
  if (!force && key === state.accountKey) return;
  state.accountKey = key;
  const seq = ++state.accountReqSeq;
  try {
    const label = await loadAccount(state.run.project, state.run.url);
    if (seq !== state.accountReqSeq || state.profileDialogOpen) return;
    state.accountLabel = label || 'Choose account';
    updateAccountDom();
  } catch {
    if (seq !== state.accountReqSeq || state.profileDialogOpen) return;
    state.accountLabel = 'Choose account';
    updateAccountDom();
  }
}

function renderChrome() {
  applyTheme(state.themePref);
  const c = counts(state.run);
  const evCount = casesOf(state.run).filter((x) => artifactsOf(x).length > 0).length;

  $('topbar-breadcrumb').innerHTML = `<span class="live-crumb-ticket mono">${esc(state.run.ticket)}</span>
    <span class="live-crumb-sep" aria-hidden="true">/</span>
    <span class="live-crumb-title">${esc(state.run.title)}</span>`;

  renderEnvMeta();

  const navPipe = $('nav-pipeline');
  const navEv = $('nav-evidence');
  navPipe.classList.toggle('is-active', state.tab === 'pipeline');
  navPipe.setAttribute('aria-selected', state.tab === 'pipeline' ? 'true' : 'false');
  navEv.classList.toggle('is-active', state.tab === 'evidence');
  navEv.setAttribute('aria-selected', state.tab === 'evidence' ? 'true' : 'false');

  $('tab-pipeline-count').textContent = `${c.done}/${c.total}`;
  $('tab-evidence-count').textContent = `${evCount}`;
}

function bindGroups() {
  const container = $('live-groups');
  if (!container) return;

  container.querySelectorAll('[data-group]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const key = btn.dataset.group;
      const expanded = btn.getAttribute('aria-expanded') === 'true';
      setGroupOpen(key, !expanded);
      container.innerHTML = groupsHtml(state.tab);
      bindGroups();
    });
  });

  container.querySelectorAll('[data-testid^="case-"]').forEach((row) => {
    const open = (e) => {
      if (e.target.closest('button, input, label, a')) return;
      openDetail(row.dataset.testid.slice(5), false);
    };
    row.addEventListener('click', open);
    row.addEventListener('keydown', (e) => {
      if (e.key === 'Enter' || e.key === ' ') {
        if (e.target.closest('button, input')) return;
        e.preventDefault();
        openDetail(row.dataset.testid.slice(5), false);
      }
    });
  });

  container.querySelectorAll('[data-reproduce]').forEach((btn) => {
    btn.addEventListener('click', (e) => {
      e.stopPropagation();
      openDetail(btn.dataset.reproduce, true);
    });
  });

  container.querySelectorAll('[data-check]').forEach((checkbox) => {
    checkbox.addEventListener('change', (e) => {
      const id = checkbox.dataset.check;
      if (e.target.checked) state.checked.add(id);
      else state.checked.delete(id);
      updateDeleteButton();
    });
  });
}

function updateDeleteButton() {
  const slot = $('live-delete-slot');
  if (!slot) return;
  slot.innerHTML = deleteButtonHtml();
  slot.querySelector('[data-testid="btn-delete-evidence"]')?.addEventListener('click', openDeleteConfirm);
}

function bindMain() {
  $('main-content').querySelector('[data-expand="all"]')?.addEventListener('click', () => {
    ['browser', 'unit'].forEach((t) => setGroupOpen(t, true));
    $('live-groups').innerHTML = groupsHtml(state.tab);
    bindGroups();
  });

  $('main-content').querySelector('[data-expand="none"]')?.addEventListener('click', () => {
    ['browser', 'unit'].forEach((t) => setGroupOpen(t, false));
    $('live-groups').innerHTML = groupsHtml(state.tab);
    bindGroups();
  });

  $('main-content').querySelector('[data-testid="coverage"]')?.addEventListener('click', openCoverage);

  $('case-search')?.addEventListener('input', (e) => {
    state.query = e.target.value;
    $('live-groups').innerHTML = groupsHtml(state.tab);
    bindGroups();
  });

  $('main-content').querySelectorAll('[data-filter]').forEach((btn) => {
    btn.addEventListener('click', () => {
      state.filter = btn.dataset.filter;
      $('main-content').querySelectorAll('[data-filter]').forEach((other) => {
        other.setAttribute('aria-pressed', other.dataset.filter === state.filter ? 'true' : 'false');
      });
      $('live-groups').innerHTML = groupsHtml('evidence');
      bindGroups();
    });
  });

  $('main-content').querySelector('[data-testid="btn-export-open"]')?.addEventListener('click', openExportDialog);
  $('main-content').querySelector('[data-testid="btn-delete-evidence"]')?.addEventListener('click', openDeleteConfirm);

  bindGroups();
}

function render() {
  if (!state.run) return;
  renderSidebar();
  renderChrome();
  $('main-content').innerHTML = state.tab === 'pipeline' ? pipelineHtml() : evidenceHtml();
  bindMain();

  if (state.tab === 'evidence' && !state.evidenceAutoOpened) {
    const all = casesOf(state.run);
    const first = state.selected ||
      all.find((c) => ['failed', 'blocked'].includes(statusKey(c.status)))?.caseId ||
      all[0]?.caseId;
    if (first) {
      state.evidenceAutoOpened = true;
      openDetail(first, false);
    }
  }
}

function openCoverage() {
  if (!state.run?.coverage) return;
  teardown();
  state.selected = null;
  state.detailMode = 'coverage';
  const panel = $('detail-panel');
  panel.hidden = false;
  state.cleanup = mountCoverage({
    root: panel,
    run: state.run,
    close: () => {
      teardown();
      render();
    }
  });
}

function openDetail(id, autoReproduce) {
  const c = casesOf(state.run).find((x) => caseIdOf(x) === id);
  if (!c) return;
  teardown();
  state.selected = id;
  state.detailMode = 'case';
  document.querySelectorAll('.live-row.is-selected').forEach((el) => el.classList.remove('is-selected'));
  document.querySelector(`[data-testid="case-${CSS.escape(id)}"]`)?.classList.add('is-selected');
  const panel = $('detail-panel');
  panel.hidden = false;
  state.cleanup = mountLiveDetail({
    root: panel,
    run: state.run,
    item: detailItem(c),
    autoReproduce: Boolean(autoReproduce),
    close: () => {
      state.selected = null;
      teardown();
      render();
    },
    refresh: () => loadRun(true)
  });
}

function teardown() {
  if (typeof state.cleanup === 'function') state.cleanup();
  state.cleanup = null;
  state.detailMode = null;
  const panel = $('detail-panel');
  if (panel) {
    panel.hidden = true;
    panel.innerHTML = '';
  }
}

function openExportDialog() {
  if (!state.run) return;
  const dialog = document.createElement('dialog');
  dialog.className = 'live-dialog';
  dialog.setAttribute('data-testid', 'export-dialog');
  dialog.setAttribute('aria-label', 'Export report');
  dialog.innerHTML = `<form method="dialog" class="live-dialog-form">
    <header class="live-dialog-head">
      <h2>Export report</h2>
      <button type="button" class="live-icon-btn" data-close aria-label="Close">${ICONS.close}</button>
    </header>
    <div class="live-dialog-body">
      <label class="live-field">
        <span>Format</span>
        <select name="format" class="live-select">
          <option value="html">HTML report (offline)</option>
          <option value="zip">ZIP bundle</option>
        </select>
      </label>
      <label class="live-field">
        <span>Scope</span>
        <select name="scope" class="live-select">
          <option value="run">All cases in run</option>
          <option value="failed">Failed cases only</option>
          ${state.checked.size > 0 ? `<option value="case">Selected cases (${state.checked.size})</option>` : ''}
        </select>
      </label>
      <label class="live-check-row">
        <input type="checkbox" name="includeSensitive">
        <span>Include sensitive artifacts (local user export)</span>
      </label>
      <p class="live-dialog-error" data-error hidden role="alert"></p>
    </div>
    <footer class="live-dialog-foot">
      <button type="button" class="live-btn" data-close>Cancel</button>
      <button type="submit" class="live-btn live-btn-primary" data-testid="btn-export-submit">Export</button>
    </footer>
  </form>`;
  dialog.querySelectorAll('[data-close]').forEach((b) => b.addEventListener('click', () => dialog.close()));
  dialog.querySelector('form').addEventListener('submit', async (e) => {
    e.preventDefault();
    const form = e.currentTarget;
    const submitBtn = dialog.querySelector('[data-testid="btn-export-submit"]');
    const errEl = dialog.querySelector('[data-error]');
    errEl.hidden = true;
    submitBtn.disabled = true;
    const scope = form.scope.value;
    const payload = {
      format: form.format.value,
      scope,
      caseIds: scope === 'case' ? [...state.checked] : null,
      includeSensitive: form.includeSensitive.checked
    };
    try {
      const result = await request(`/api/runs/${encodeURIComponent(state.run.id)}/export`, {
        method: 'POST',
        body: JSON.stringify(payload)
      });
      dialog.close();
      const dl = safeDownloadUrl(result?.downloadUrl);
      toast(dl
        ? `Report exported. <a href="${esc(dl)}" download>Download</a>`
        : 'Report exported.');
    } catch (err) {
      errEl.hidden = false;
      errEl.textContent = err.message;
      submitBtn.disabled = false;
    }
  });
  dialog.addEventListener('close', () => dialog.remove());
  document.body.append(dialog);
  dialog.showModal();
}

async function openDeleteConfirm() {
  if (!state.run || state.checked.size === 0) return;
  let preview;
  try {
    preview = await request(`/api/runs/${encodeURIComponent(state.run.id)}/evidence?confirm=false`, {
      method: 'DELETE'
    });
  } catch (err) {
    toast(esc(err.message), { isError: true });
    return;
  }

  const dialog = document.createElement('dialog');
  dialog.className = 'live-dialog';
  dialog.setAttribute('data-testid', 'confirm-dialog');
  dialog.setAttribute('aria-label', 'Delete evidence');
  dialog.innerHTML = `<header class="live-dialog-head">
      <h2>Delete evidence</h2>
      <button type="button" class="live-icon-btn" data-close aria-label="Close">${ICONS.close}</button>
    </header>
    <div class="live-dialog-body">
      <p class="live-dialog-copy">Delete <strong>${esc(preview.fileCount ?? 0)}</strong> evidence file(s) (${esc(formatBytes(preview.totalBytes))}) for this run? Original test cases and verdict are preserved.</p>
      <p class="live-dialog-error" data-error hidden role="alert"></p>
    </div>
    <footer class="live-dialog-foot">
      <button type="button" class="live-btn" data-close>Cancel</button>
      <button type="button" class="live-btn live-btn-danger" data-testid="confirm-accept">Delete evidence</button>
    </footer>`;

  dialog.querySelectorAll('[data-close]').forEach((b) => b.addEventListener('click', () => dialog.close()));
  dialog.querySelector('[data-testid="confirm-accept"]').addEventListener('click', async (e) => {
    const btn = e.currentTarget;
    const errEl = dialog.querySelector('[data-error]');
    errEl.hidden = true;
    btn.disabled = true;
    try {
      const res = await request(`/api/runs/${encodeURIComponent(state.run.id)}/evidence?confirm=true`, {
        method: 'DELETE'
      });
      state.run.evidenceIncomplete = Boolean(res?.evidenceIncomplete ?? true);
      state.checked.clear();
      dialog.close();
      await loadRun(true);
    } catch (err) {
      errEl.hidden = false;
      errEl.textContent = err.message;
      btn.disabled = false;
    }
  });
  dialog.addEventListener('close', () => dialog.remove());
  document.body.append(dialog);
  dialog.showModal();
}

function openSettings() {
  const pref = state.run?.coveragePreference || 'ask';
  const dialog = document.createElement('dialog');
  dialog.className = 'live-dialog live-settings';
  dialog.setAttribute('data-testid', 'dialog-settings');
  dialog.setAttribute('aria-label', 'Settings');
  dialog.innerHTML = `<header class="live-dialog-head">
      <h2>Settings</h2>
      <button type="button" class="live-icon-btn" data-close aria-label="Close">${ICONS.close}</button>
    </header>
    <div class="live-dialog-body">
      <h3 class="live-settings-label">Appearance</h3>
      <div class="setting-row">
        <span>Theme</span>
        <div class="live-seg" role="group" aria-label="Theme">
          <button type="button" class="live-seg-btn" data-theme-choice="light" data-testid="theme-light" aria-pressed="${state.themePref === 'light'}">Light</button>
          <button type="button" class="live-seg-btn" data-theme-choice="dark" data-testid="theme-dark" aria-pressed="${state.themePref === 'dark'}">Dark</button>
          <button type="button" class="live-seg-btn" data-theme-choice="system" data-testid="theme-system" aria-pressed="${state.themePref === 'system'}">System</button>
        </div>
      </div>
      ${state.run ? `<h3 class="live-settings-label">Project</h3>
      <div class="setting-row">
        <label for="setting-coverage-pref">Coverage preference</label>
        <select id="setting-coverage-pref" class="live-select" data-testid="coverage-preference">
          <option value="ask">Ask before enabling</option>
          <option value="isolated">Install isolated tooling</option>
          <option value="dependency">Install project dependency</option>
          <option value="skip">Skip coverage</option>
        </select>
      </div>` : ''}
    </div>`;

  const covSelect = dialog.querySelector('[data-testid="coverage-preference"]');
  if (covSelect) {
    covSelect.value = pref;
    covSelect.addEventListener('change', async () => {
      const next = covSelect.value;
      try {
        await request(`/api/runs/${encodeURIComponent(state.run.id)}/coverage-preference`, {
          method: 'POST',
          body: JSON.stringify({ coveragePreference: next })
        });
        state.run.coveragePreference = next;
        setLocalCoveragePref(state.run.project, next);
        await loadRun(true);
      } catch (err) {
        toast(esc(err.message), { isError: true });
      }
    });
  }

  dialog.querySelectorAll('[data-theme-choice]').forEach((btn) => {
    btn.addEventListener('click', () => {
      state.themePref = btn.dataset.themeChoice;
      try { localStorage.setItem(THEME_KEY, state.themePref); } catch { /* ignore */ }
      applyTheme(state.themePref);
      dialog.querySelectorAll('[data-theme-choice]').forEach((other) => {
        other.setAttribute('aria-pressed', other.dataset.themeChoice === state.themePref ? 'true' : 'false');
      });
    });
  });

  dialog.querySelector('[data-close]').addEventListener('click', () => dialog.close());
  dialog.addEventListener('close', () => dialog.remove());
  document.body.append(dialog);
  dialog.showModal();
}

async function loadRun(renderIt = true) {
  if (!state.run) return;
  const raw = await request(`/api/runs/${encodeURIComponent(state.run.id)}/pipeline`);
  const next = { ...normalizeRun(raw), cases: Array.isArray(raw.cases) ? raw.cases : [] };
  next.url = resolveRunUrl(next);
  if (next.project && next.coveragePreference) {
    setLocalCoveragePref(next.project, next.coveragePreference);
  }
  state.run = next;
  const idx = state.runs.findIndex((r) => r.id === next.id);
  if (idx >= 0) state.runs[idx] = { ...state.runs[idx], ...next };
  if (renderIt) render();
}

function schedulePolling() {
  clearTimeout(state.pollTimer);
  if (!state.run) return;
  if (!ACTIVE_RUN_STATUSES.has(statusKey(state.run.status))) return;
  state.pollTimer = setTimeout(async () => {
    try {
      await loadRun(true);
      schedulePolling();
    } catch (err) {
      if (err.status === 401) {
        showPairingBanner(err.message);
      } else {
        schedulePolling();
      }
    }
  }, 2500);
}

function showEmptyState() {
  $('main-content').innerHTML = `<div class="live-empty" data-testid="empty-state">
    <h2>No test runs yet</h2>
    <p>Ask your AI agent to run a ticket through CaseSnap MCP.</p>
    <pre class="live-prompt mono" data-testid="sample-prompt">${esc(SAMPLE_PROMPT)}</pre>
    <button type="button" class="live-btn" id="btn-copy-sample">Copy prompt</button>
  </div>`;
  $('btn-copy-sample')?.addEventListener('click', async (e) => {
    try {
      await navigator.clipboard.writeText(SAMPLE_PROMPT);
      e.currentTarget.textContent = 'Copied';
    } catch {
      toast('Select and copy the prompt above.');
    }
  });
}

function showPairingBanner(message) {
  clearTimeout(state.pollTimer);
  teardown();
  $('main-content').innerHTML = `<div class="live-banner is-error" data-testid="pairing-banner" role="alert">
    <strong>Browser session is not paired.</strong>
    <p>${esc(message || 'Run CaseSnap.Server pair to generate a one-time pairing link and open it in this browser.')}</p>
    <code class="mono">CaseSnap.Server pair</code>
  </div>`;
}

function bindShell() {
  $('settings-icon').innerHTML = ICONS.settings;
  $('btn-sidebar-toggle').innerHTML = ICONS.sidebar;
  $('tab-pipeline-icon').innerHTML = ICONS.pipeline;
  $('tab-evidence-icon').innerHTML = ICONS.evidence;

  $('btn-settings').addEventListener('click', openSettings);

  $('btn-sidebar-toggle').addEventListener('click', () => {
    const shell = $('app-shell');
    const mobile = window.matchMedia?.('(max-width: 780px)').matches;
    if (mobile) {
      const open = shell.classList.toggle('is-drawer-open');
      $('btn-sidebar-toggle').setAttribute('aria-expanded', open ? 'true' : 'false');
    } else {
      const collapsed = shell.classList.toggle('is-collapsed');
      $('btn-sidebar-toggle').setAttribute('aria-expanded', collapsed ? 'false' : 'true');
    }
  });

  $('sidebar-backdrop')?.addEventListener('click', () => {
    $('app-shell')?.classList.remove('is-drawer-open');
    $('btn-sidebar-toggle')?.setAttribute('aria-expanded', 'false');
  });

  $('project-select')?.addEventListener('change', async (e) => {
    const nextProject = e.target.value;
    state.project = nextProject;
    const tickets = ticketsForProject(nextProject);
    const nextRun = tickets[0];
    if (nextRun) {
      teardown();
      state.run = nextRun;
      state.selected = null;
      state.checked.clear();
      state.evidenceAutoOpened = false;
      await loadRun(false);
      await syncAccount(true);
      render();
      schedulePolling();
    } else {
      renderSidebar();
    }
  });

  $('env-meta')?.addEventListener('click', (e) => {
    if (!e.target.closest('[data-testid="profiles-open"]') || !state.run) return;
    state.profileDialogOpen = true;
    const seq = ++state.accountReqSeq;
    const project = state.run.project;
    const url = state.run.url;
    openProfiles(project, url, async () => {
      try {
        const nextLabel = await loadAccount(project, url);
        if (seq !== state.accountReqSeq) return;
        state.accountLabel = nextLabel || 'Choose account';
      } catch {
        // Keep current label if lookup fails.
      } finally {
        state.profileDialogOpen = false;
        updateAccountDom();
      }
    });
  });

  $('nav-pipeline').addEventListener('click', () => {
    if (state.tab === 'pipeline' && state.detailMode !== 'coverage') return;
    teardown();
    state.tab = 'pipeline';
    state.selected = null;
    render();
  });

  $('nav-evidence').addEventListener('click', () => {
    if (state.tab === 'evidence') return;
    teardown();
    state.tab = 'evidence';
    state.selected = null;
    state.evidenceAutoOpened = false;
    render();
  });

  let tipWasVisibleOnEsc = false;
  document.addEventListener('keydown', (e) => {
    if (e.key !== 'Escape') return;
    tipWasVisibleOnEsc = Boolean($('detail-panel')?.querySelector('#cov-line-tooltip:not([hidden])'));
  }, true);
  document.addEventListener('keydown', (e) => {
    if (e.key !== 'Escape') return;
    if (document.querySelector('dialog[open]')) return;
    if (tipWasVisibleOnEsc) {
      tipWasVisibleOnEsc = false;
      return;
    }
    if (state.detailMode) {
      state.selected = null;
      teardown();
      render();
    }
  });

  window.matchMedia?.('(prefers-color-scheme: dark)').addEventListener?.('change', () => {
    if (state.themePref === 'system') applyTheme('system');
  });

  window.addEventListener('beforeunload', () => clearTimeout(state.pollTimer));
}

async function init() {
  applyTheme(state.themePref);
  bindShell();

  try {
    const data = await request('/api/runs');
    state.runs = (Array.isArray(data?.runs) ? data.runs : []).map(normalizeRun);
    if (!state.runs.length) {
      showEmptyState();
      return;
    }

    const url = new URL(location.href);
    const match = url.pathname.match(/^\/runs\/([^/]+)(?:\/([^/]+))?(?:\/(pipeline|evidence))?/);
    const runIdFromPath = match?.[2];
    const ticketFromPath = match?.[1] ? decodeURIComponent(match[1]) : null;
    const selectedSummary = (runIdFromPath && state.runs.find((r) => r.id === runIdFromPath))
      || (ticketFromPath && state.runs.find((r) => r.ticket === ticketFromPath))
      || state.runs[0];

    state.project = selectedSummary.project;
    state.run = selectedSummary;
    await loadRun(false);
    await syncAccount(true);

    const caseParam = url.searchParams.get('case');
    if (match?.[3] === 'evidence' || caseParam) {
      state.tab = 'evidence';
      state.evidenceAutoOpened = Boolean(caseParam);
      if (caseParam) state.selected = caseParam;
    }

    render();
    if (caseParam) openDetail(caseParam, false);
    schedulePolling();
  } catch (err) {
    if (err.status === 401) showPairingBanner(err.message);
    else showPairingBanner(err.message);
  }
}

init();
