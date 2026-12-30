/* CaseSnap Preview — Right Detail Inspector, Diagnostic Replay & Artifact Viewer
 * Exports: { mountDetail }
 * One record per case, original verdict & evidence preserved, diagnostic replays appended in-place.
 * No backend calls, no external resources, no production mutations.
 */

const rootCleanups = new WeakMap();
const caseStore = new Map();

const FALLBACK_ICONS = {
  x: '<path d="M18 6 6 18M6 6l12 12"/>',
  play: '<polygon points="6 4 20 12 6 20 6 4"/>',
  square: '<rect x="5" y="5" width="14" height="14" rx="2"/>',
  pause: '<rect x="6" y="4" width="4" height="16" rx="1"/><rect x="14" y="4" width="4" height="16" rx="1"/>',
  'step-forward': '<polygon points="5 4 15 12 5 20 5 4"/><line x1="19" y1="5" x2="19" y2="19"/>',
  'chevron-down': '<path d="m6 9 6 6 6-6"/>',
  'chevron-right': '<path d="m9 18 6-6-6-6"/>',
  'more-horizontal': '<circle cx="6" cy="12" r="1.2" fill="currentColor" stroke="none"/><circle cx="12" cy="12" r="1.2" fill="currentColor" stroke="none"/><circle cx="18" cy="12" r="1.2" fill="currentColor" stroke="none"/>',
  copy: '<rect x="9" y="9" width="13" height="13" rx="2"/><path d="M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1"/>',
  'alert-triangle': '<path d="m21.73 18-8-14a2 2 0 0 0-3.48 0l-8 14A2 2 0 0 0 4 21h16a2 2 0 0 0 1.73-3Z"/><path d="M12 9v4"/><path d="M12 17h.01"/>',
  'alert-circle': '<circle cx="12" cy="12" r="10"/><path d="M12 8v4"/><path d="M12 16h.01"/>',
  'x-circle': '<circle cx="12" cy="12" r="10"/><path d="m15 9-6 6M9 9l6 6"/>',
  'check-circle': '<circle cx="12" cy="12" r="10"/><path d="m9 12 2 2 4-4"/>',
  clock: '<circle cx="12" cy="12" r="10"/><path d="M12 6v6l4 2"/>',
  maximize: '<path d="M8 3H5a2 2 0 0 0-2 2v3m18 0V5a2 2 0 0 0-2-2h-3m0 18h3a2 2 0 0 0 2-2v-3M3 16v3a2 2 0 0 0 2 2h3"/>',
  film: '<rect x="2" y="2" width="20" height="20" rx="2.18"/><line x1="7" y1="2" x2="7" y2="22"/><line x1="17" y1="2" x2="17" y2="22"/><line x1="2" y1="12" x2="22" y2="12"/>',
  image: '<rect x="3" y="3" width="18" height="18" rx="2"/><circle cx="9" cy="9" r="2"/><path d="m21 15-3.086-3.086a2 2 0 0 0-2.828 0L6 21"/>',
  download: '<path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/><polyline points="7 10 12 15 17 10"/><line x1="12" y1="15" x2="12" y2="3"/>',
  activity: '<polyline points="22 12 18 12 15 21 9 3 6 12 2 12"/>',
  terminal: '<polyline points="4 17 10 11 4 5"/><line x1="12" y1="19" x2="20" y2="19"/>',
  'file-text': '<path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"/><polyline points="14 2 14 8 20 8"/><line x1="16" y1="13" x2="8" y2="13"/><line x1="16" y1="17" x2="8" y2="17"/>',
  'zoom-in': '<circle cx="11" cy="11" r="8"/><line x1="21" y1="21" x2="16.65" y2="16.65"/><line x1="11" y1="8" x2="11" y2="14"/><line x1="8" y1="11" x2="14" y2="11"/>',
};

function esc(value) {
  return String(value ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;');
}

function safeMediaUrl(url) {
  if (!url || typeof url !== 'string') return null;
  const trimmed = url.trim();
  if (trimmed.startsWith('./') || trimmed.startsWith('media/') || trimmed.startsWith('data:image/')) {
    return trimmed;
  }
  return null;
}

function iconHtml(name, size = 14) {
  try {
    if (typeof window !== 'undefined' && typeof window.icon === 'function') {
      const res = window.icon(name, size);
      if (typeof res === 'string' && res.includes('<svg')) return res;
      if (res && typeof res === 'object' && typeof res.outerHTML === 'string') return res.outerHTML;
    }
  } catch (_) {}
  const body = FALLBACK_ICONS[name] || FALLBACK_ICONS['alert-circle'];
  return `<svg viewBox="0 0 24 24" width="${size}" height="${size}" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${body}</svg>`;
}

function statusTone(status) {
  const s = String(status || '').toLowerCase();
  if (s === 'failed' || s === 'reproduced') return 'red';
  if (s === 'passed' || s === 'not reproduced') return 'green';
  if (s === 'running') return 'blue';
  if (s === 'blocked' || s === 'cancelled') return 'amber';
  return 'muted';
}

function copyText(text) {
  if (navigator.clipboard && typeof navigator.clipboard.writeText === 'function') {
    return navigator.clipboard.writeText(text).catch(() => fallbackCopy(text));
  }
  return Promise.resolve(fallbackCopy(text));
}

function fallbackCopy(text) {
  try {
    const ta = document.createElement('textarea');
    ta.value = text;
    ta.setAttribute('readonly', '');
    ta.style.position = 'fixed';
    ta.style.opacity = '0';
    document.body.appendChild(ta);
    ta.select();
    document.execCommand('copy');
    document.body.removeChild(ta);
  } catch (_) {}
}

function downloadBlob(filename, content, mime = 'application/json') {
  const blob = new Blob([content], { type: mime });
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = filename;
  document.body.appendChild(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}

function downloadHref(filename, href) {
  const safe = safeMediaUrl(href);
  if (!safe) return;
  const a = document.createElement('a');
  a.href = safe;
  a.download = filename;
  document.body.appendChild(a);
  a.click();
  a.remove();
}

function inferKind(run, item) {
  if (String(item.type || '').toLowerCase() === 'unit') return 'unit';
  if (item.kind && item.kind !== 'normal') return item.kind;
  const ticket = String(run?.ticket || '');
  const err = String(item.error || '');
  if (ticket === 'TLS-101' || /cert|tls|ssl/i.test(err)) return 'cert';
  if (ticket === 'WEB-204' || /unknown|chrome-error|could not open/i.test(err)) return 'unknown';
  if (item.status === 'Failed') return 'assertion';
  return 'normal';
}

function inferWriteRisk(run, item) {
  const text = `${run?.title || ''} ${item?.name || ''}`;
  return /delete|order|checkout|payment|email|refund|transfer|mutate/i.test(text);
}

function buildCaseRecord(run, item) {
  const kind = inferKind(run, item);
  const urlBase = run?.url ? (run.url.startsWith('http') ? run.url : `http://${run.url}`) : 'http://localhost:5173';
  const status = item.status || 'Passed';
  const isFailed = status === 'Failed';
  const isBlocked = status === 'Blocked';
  const isRunning = status === 'Running';
  const isPending = status === 'Pending';

  if (kind === 'unit') {
    const unitCmd = `dotnet test --filter "FullyQualifiedName~${item.id}_${String(item.name || 'Case').replace(/[^A-Za-z0-9]+/g, '')}"`;
    const agentPrompt = [
      `Re-run unit test ${item.id} (${item.name}) for ${run?.ticket || 'ticket'} (${run?.id || 'run'}) and update CaseSnap result.`,
      `Command hint: ${unitCmd}`,
    ].join('\n');

    return {
      kind: 'unit',
      unitCmd,
      agentPrompt,
      writeRisk: false,
      status,
      duration: item.duration || '32ms',
      revision: '9f12a7',
      isTechFailure: false,
      image: null,
      video: null,
      hasTrace: false,
      reason: isFailed ? (item.error || 'Assertion failed in unit test') : isBlocked ? (item.error || 'Unit fixture unavailable') : null,
      failedStep: isFailed || isBlocked ? 2 : null,
      expected: isFailed ? 'Unit assertion matches specification.' : 'All unit assertions pass.',
      actual: isFailed ? (item.error || 'Assertion returned unexpected value.') : isPending ? 'Not started yet.' : `Passed in ${item.duration || '32ms'}.`,
      steps: [
        { title: 'Arrange test fixture', target: 'Unit test context', state: isPending ? 'pending' : 'passed', ms: isPending ? '—' : '8ms' },
        { title: item.name || 'Execute unit assertion', target: 'Assert condition', state: isFailed ? 'failed' : isBlocked ? 'blocked' : isPending ? 'pending' : 'passed', ms: item.duration || '24ms' },
      ],
      tech: {
        category: 'Unit',
        code: isFailed ? 'UNIT_ASSERTION_FAILED' : isBlocked ? 'UNIT_BLOCKED' : 'OK',
        runner: 'Connected AI agent',
        revision: '9f12a7',
        retryable: 'Via AI agent',
      },
      consoleLogs: isPending ? [] : [
        { ts: '00.01s', level: isFailed ? 'error' : 'info', msg: `Agent reported ${item.id} (${status})` },
      ],
      network: [],
      stackTrace: isFailed
        ? `Xunit.Sdk.AssertionException: ${item.error || 'Expected condition to hold'}\n   at CaseSnap.Tests.${item.id}() in tests/UnitTests.cs:line 54`
        : null,
      rawError: null,
    };
  }

  if (kind === 'assertion') {
    const isCanonicalE03 = run?.ticket === 'AUTH-123' && item.id === 'E03';
    const img = safeMediaUrl(item.image) || (isCanonicalE03 ? './media/dashboard.png' : null);
    const vid = safeMediaUrl(item.video) || (isCanonicalE03 ? './media/replay.webm' : null);
    const errMsg = item.error || 'Locked account reached dashboard';

    return {
      kind: 'assertion',
      writeRisk: inferWriteRisk(run, item),
      status,
      duration: item.duration || '2.4s',
      revision: '9f12a7',
      isTechFailure: false,
      image: img,
      video: vid,
      hasTrace: true,
      reason: errMsg,
      failedStep: isCanonicalE03 ? 4 : 3,
      expected: isCanonicalE03
        ? 'Login blocked with "Account locked" banner on /login.'
        : 'Expected UI state and assertion match specification.',
      actual: isCanonicalE03
        ? `${errMsg} (redirected to /dashboard).`
        : `${errMsg}.`,
      steps: isCanonicalE03
        ? [
            { title: 'Open login page', target: `${urlBase}/login`, state: 'passed', ms: '360ms' },
            { title: 'Restore fixture locked-user-01', target: 'profile:locked-user (5 failed attempts)', state: 'passed', ms: '210ms' },
            { title: 'Submit credentials', target: 'button[type="submit"]', state: 'passed', ms: '540ms' },
            { title: 'Assert lockout banner visible', target: '[data-testid="lockout-banner"]', state: 'failed', ms: '1290ms' },
            { title: 'Verify URL remains /login', target: 'expect(page).toHaveURL(/\\/login/)', state: 'skipped', ms: '—' },
          ]
        : [
            { title: 'Open target page', target: urlBase, state: 'passed', ms: '340ms' },
            { title: item.name || 'Execute browser action', target: 'Recorded step', state: 'passed', ms: '520ms' },
            { title: 'Verify expected assertion', target: 'expect(locator).toBeVisible()', state: 'failed', ms: '980ms' },
          ],
      tech: {
        category: 'Assertion',
        code: 'ASSERTION_FAILED',
        requestedUrl: isCanonicalE03 ? `${urlBase}/login` : urlBase,
        finalUrl: isCanonicalE03 ? `${urlBase}/dashboard` : urlBase,
        browser: 'Chromium 134',
        viewport: '960×540',
        revision: '9f12a7',
        retryable: 'true',
      },
      consoleLogs: isCanonicalE03
        ? [
            { ts: '00.37s', level: 'info', msg: '[auth] Loaded /login (rev 9f12a7)' },
            { ts: '01.11s', level: 'warn', msg: '[auth] lockoutCheck bypassed: featureFlag=false' },
            { ts: '01.15s', level: 'error', msg: '[casesnap] Assertion failed at step 4: lockout banner missing on /dashboard' },
          ]
        : [
            { ts: '00.40s', level: 'error', msg: `[casesnap] ${item.id}: ${errMsg}` },
          ],
      network: isCanonicalE03
        ? [
            { method: 'GET', path: '/login', status: 200, ms: '38ms', note: 'document' },
            { method: 'POST', path: '/api/auth/login', status: 200, ms: '114ms', note: 'session issued (unexpected)' },
            { method: 'GET', path: '/dashboard', status: 200, ms: '62ms', note: 'redirect target' },
          ]
        : [],
      stackTrace: [
        `AssertionError: ${errMsg}`,
        `    at runCase (cases/${run?.ticket || 'RUN'}/${item.id}.spec.js:28:11)`,
        '    at BrowserCaseRunner.executeStep (CaseSnap.Browser/Runner.cs:184)',
      ].join('\n'),
      rawError: isCanonicalE03
        ? [
            'Error: expect(locator).toBeVisible() failed',
            '  Locator: [data-testid="lockout-banner"]',
            '  Expected: visible',
            '  Received: <element(s) not found> (current URL: http://localhost:5173/dashboard)',
          ].join('\n')
        : `Error: ${errMsg}`,
    };
  }

  if (kind === 'cert') {
    const errMsg = item.error || 'Certificate does not match host';
    const targetUrl = run?.url ? (run.url.startsWith('http') ? run.url : `https://${run.url}`) : 'https://192.168.1.24:5173';
    return {
      kind: 'cert',
      writeRisk: false,
      status: item.status || 'Blocked',
      duration: item.duration || '0.4s',
      revision: '9f12a7',
      isTechFailure: true,
      image: null,
      video: null,
      hasTrace: false,
      reason: `${errMsg} (environment TLS error — business assertions not executed)`,
      failedStep: 1,
      expected: 'Establish valid TLS handshake and open target page.',
      actual: `${errMsg}. Business assertions were not executed.`,
      steps: [
        { title: 'Open target page', target: `${targetUrl}/login`, state: 'blocked', ms: item.duration || '410ms' },
        { title: 'Fill credentials', target: 'input[name="email"]', state: 'skipped', ms: '—' },
        { title: 'Submit login form', target: 'button[type="submit"]', state: 'skipped', ms: '—' },
        { title: 'Verify session state', target: 'expect(page).toHaveURL(/dashboard/)', state: 'skipped', ms: '—' },
      ],
      tech: {
        category: 'Navigation (Environment)',
        code: 'ERR_CERT_COMMON_NAME_INVALID',
        requestedUrl: `${targetUrl}/login`,
        finalUrl: 'chrome-error://chromewebdata/ (diagnostic only)',
        browser: 'Chromium 134 (HTTPS validation enabled)',
        viewport: '960×540',
        revision: '9f12a7',
        retryable: 'false (fix hostname or certificate)',
      },
      consoleLogs: [
        { ts: '00.12s', level: 'error', msg: `Main document failed: net::ERR_CERT_COMMON_NAME_INVALID (${targetUrl})` },
      ],
      network: [
        { method: 'GET', path: `${targetUrl}/login`, status: 'TLS_ERR', ms: '18ms', note: 'CN=app.local != host' },
      ],
      stackTrace: null,
      rawError: [
        `page.goto: net::ERR_CERT_COMMON_NAME_INVALID at ${targetUrl}/login`,
        'Diagnostic signal: Chromium opened chrome-error://chromewebdata/ (not allowlisted).',
        'Policy: ignoreHTTPSErrors=false',
      ].join('\n'),
    };
  }

  if (kind === 'unknown') {
    const errMsg = item.error || 'Could not open page';
    return {
      kind: 'unknown',
      writeRisk: false,
      status: item.status || 'Blocked',
      duration: item.duration || '0.6s',
      revision: '9f12a7',
      isTechFailure: true,
      image: null,
      video: null,
      hasTrace: false,
      reason: `${errMsg} (unresolved navigation failure — root cause unconfirmed)`,
      failedStep: 1,
      expected: `Open ${urlBase}/login in clean browser context.`,
      actual: `${errMsg}. Navigation failed before page render; root cause unconfirmed.`,
      steps: [
        { title: 'Open login page', target: `${urlBase}/login`, state: 'blocked', ms: item.duration || '620ms' },
        { title: 'Wait for login form', target: 'form[data-testid="login-form"]', state: 'skipped', ms: '—' },
        { title: 'Submit form', target: 'button[type="submit"]', state: 'skipped', ms: '—' },
        { title: 'Assert redirect', target: 'expect(page).toHaveURL(/home/)', state: 'skipped', ms: '—' },
      ],
      tech: {
        category: 'Navigation (Unresolved)',
        code: 'ERR_UNKNOWN_NAVIGATION',
        requestedUrl: `${urlBase}/login`,
        finalUrl: 'chrome-error://chromewebdata/ (diagnostic signal)',
        context: 'DOM sync 127.0.0.1 OK · browser runner ::1 failed (unconfirmed)',
        browser: 'Chromium 134',
        viewport: '960×540',
        revision: '9f12a7',
        retryable: 'true',
      },
      consoleLogs: [
        { ts: '00.09s', level: 'info', msg: `DOM sync verified ${urlBase}/login (HTTP 200)` },
        { ts: '00.61s', level: 'error', msg: 'Main document navigation aborted before render (cause unconfirmed).' },
      ],
      network: [
        { method: 'GET', path: '/login', status: 'FAILED', ms: '608ms', note: 'main document aborted' },
      ],
      stackTrace: null,
      rawError: [
        `Navigation failed for ${urlBase}/login`,
        'Diagnostic signal: FrameNavigated observed chrome-error://chromewebdata/ (original error preserved).',
        'Context: DOM sync resolved 127.0.0.1:5173; browser runner failed on ::1.',
      ].join('\n'),
    };
  }

  // Normal browser case (Passed / Running / Pending / generic Blocked)
  const img = safeMediaUrl(item.image);
  const vid = safeMediaUrl(item.video);
  const targetRoute = run?.ticket === 'AUTH-123' && item.id === 'E01' ? `${urlBase}/login` : urlBase;
  const steps = isPending
    ? [
        { title: 'Open target page', target: targetRoute, state: 'pending', ms: '—' },
        { title: item.name || 'Execute test case', target: 'Waiting for connected agent', state: 'pending', ms: '—' },
        { title: 'Verify assertions', target: 'Waiting for connected agent', state: 'pending', ms: '—' },
      ]
    : isRunning
    ? [
        { title: 'Open target page', target: targetRoute, state: 'passed', ms: '310ms' },
        { title: item.name || 'Run browser interaction', target: 'In progress', state: 'running', ms: 'running…' },
        { title: 'Verify expected outcome', target: 'Pending', state: 'pending', ms: '—' },
      ]
    : isBlocked
    ? [
        { title: 'Restore test precondition', target: 'fixture:session-seed', state: 'blocked', ms: '180ms' },
        { title: 'Open target page', target: targetRoute, state: 'skipped', ms: '—' },
      ]
    : [
        { title: 'Open target page', target: targetRoute, state: 'passed', ms: '320ms' },
        { title: item.name || 'Execute browser steps', target: 'Recorded flow', state: 'passed', ms: '440ms' },
        { title: 'Verify assertions', target: 'Expected state matched', state: 'passed', ms: '410ms' },
      ];

  return {
    kind: 'normal',
    writeRisk: inferWriteRisk(run, item),
    status,
    duration: item.duration || (isPending ? '—' : isRunning ? '1.1s' : '1.2s'),
    revision: '9f12a7',
    isTechFailure: isBlocked,
    image: img,
    video: vid,
    hasTrace: Boolean(img || vid),
    reason: isBlocked ? (item.error || 'Precondition could not be restored.') : null,
    failedStep: isBlocked ? 1 : null,
    expected: 'Page renders and assertions match specification.',
    actual: isPending
      ? 'Not started yet.'
      : isRunning
      ? 'In progress (step 2 of 3).'
      : isBlocked
      ? (item.error || 'Blocked before test steps could run.')
      : `Completed with expected UI state in ${item.duration || '1.2s'}.`,
    steps,
    tech: {
      category: isBlocked ? 'Precondition' : 'Browser',
      code: isBlocked ? 'PRECONDITION_BLOCKED' : 'OK',
      requestedUrl: targetRoute,
      browser: 'Chromium 134',
      viewport: '960×540',
      revision: '9f12a7',
    },
    consoleLogs: isPending ? [] : [
      { ts: '00.32s', level: isBlocked ? 'warn' : 'info', msg: `[casesnap] ${item.id}: ${status}` },
    ],
    network: [],
    stackTrace: null,
    rawError: isBlocked ? (item.error || 'Precondition unavailable') : null,
  };
}

function createIdleRepro(mode = 'headed') {
  return {
    active: false,
    paused: false,
    mode,
    plan: null,
    steps: [],
    currentIndex: 0,
    elapsedMs: 0,
    stepTimer: null,
    clockTimer: null,
  };
}

function getOrCreateState(run, item, project) {
  const scopeProject = project || run?.project || 'project';
  const key = `${scopeProject}:${run?.ticket || 'ticket'}:${run?.id || 'run'}:${item?.id || 'item'}`;
  if (caseStore.has(key)) {
    const existing = caseStore.get(key);
    existing.record = buildCaseRecord(run, item);
    if (!existing.repro) existing.repro = createIdleRepro(existing.mode);
    return existing;
  }
  const state = {
    key,
    caseId: item?.id || 'item',
    record: buildCaseRecord(run, item),
    replays: [],
    repro: createIdleRepro('headed'),
    mounted: null,
    mediaMode: 'screenshot',
    mode: 'headed',
    confirmRisk: false,
    modeMenuOpen: false,
    overflowOpen: false,
    openSections: new Set(),
  };
  caseStore.set(key, state);
  return state;
}

function clearReproTimers(state) {
  const r = state?.repro;
  if (!r) return;
  if (r.stepTimer) { clearTimeout(r.stepTimer); r.stepTimer = null; }
  if (r.clockTimer) { clearInterval(r.clockTimer); r.clockTimer = null; }
}

function notifyMounted(state, fn) {
  const view = state?.mounted;
  if (!view || view.disposed || rootCleanups.get(view.root) !== view.cleanup) return;
  fn(view);
}

function startClockTimer(state) {
  const r = state.repro;
  if (r.clockTimer) { clearInterval(r.clockTimer); r.clockTimer = null; }
  if (!r.active || r.paused) return;
  r.clockTimer = setInterval(() => {
    if (!r.active || r.paused) {
      clearInterval(r.clockTimer);
      r.clockTimer = null;
      return;
    }
    r.elapsedMs += 150;
    notifyMounted(state, (view) => view.updateElapsed(r.elapsedMs));
  }, 150);
}

function scheduleCurrentStep(state) {
  const r = state.repro;
  if (r.stepTimer) { clearTimeout(r.stepTimer); r.stepTimer = null; }
  if (!r.active || r.paused || r.mode === 'step') return;

  const dur = r.plan.stepDurations[r.currentIndex] ?? 800;
  r.stepTimer = setTimeout(() => {
    r.stepTimer = null;
    if (!r.active || r.paused) return;
    advanceReproStep(state);
  }, dur);
}

function finishReproduce(state, outcome) {
  const r = state.repro;
  clearReproTimers(state);
  if (!r.active) return;

  const isCancelled = outcome === 'Cancelled';
  const modeLabel = r.mode === 'headed' ? 'Headed' : r.mode === 'headless' ? 'Headless' : 'Step';
  const elapsed = `${Math.max(0.2, r.elapsedMs / 1000).toFixed(1)}s`;
  const replayEntry = {
    id: state.replays.length + 1,
    outcome,
    mode: modeLabel,
    duration: elapsed,
    when: 'just now',
    note: isCancelled
      ? 'Stopped by user. Original verdict and evidence unchanged.'
      : r.plan.note,
  };

  r.active = false;
  r.paused = false;

  // Append diagnostic replay under the same case; never mutate original verdict or evidence
  state.replays.unshift(replayEntry);
  notifyMounted(state, (view) => {
    view.render();
    view.toast(isCancelled ? `Replay stopped (${state.caseId})` : `Diagnostic replay: ${outcome}`);
  });
}

function advanceReproStep(state) {
  const r = state.repro;
  if (!r.active) return;
  const idx = r.currentIndex;
  const plan = r.plan;
  const step = r.steps[idx];
  const stepMs = `${Math.round((plan.stepDurations[idx] || 400) * 0.55)}ms`;

  if (idx === plan.failIndex) {
    if (step) {
      step.state = state.record.status === 'Blocked' ? 'blocked' : 'failed';
      step.ms = stepMs;
    }
    finishReproduce(state, plan.outcome);
    return;
  }

  if (step) {
    step.state = 'passed';
    step.ms = stepMs;
  }

  const nextIdx = idx + 1;
  if (nextIdx >= r.steps.length || nextIdx >= plan.stepDurations.length) {
    finishReproduce(state, plan.outcome);
    return;
  }

  r.currentIndex = nextIdx;
  r.steps[nextIdx].state = 'running';
  r.steps[nextIdx].ms = 'running…';
  notifyMounted(state, (view) => view.render());
  scheduleCurrentStep(state);
}

function buildReplayPlan(record) {
  const totalSteps = Math.max(1, (record.steps || []).length);
  const failIndex = record.failedStep
    ? Math.min(record.failedStep - 1, totalSteps - 1)
    : record.status === 'Passed'
    ? -1
    : Math.min(totalSteps - 1, 2);

  const stepsToRun = failIndex >= 0 ? failIndex + 1 : totalSteps;
  // Keep total replay ~2.8-3.4s so Stop stays visible reliably during interaction and finishes fast
  const perStep = Math.max(750, Math.ceil(3100 / stepsToRun));
  const outcome = record.status === 'Blocked'
    ? 'Blocked (reproduced)'
    : record.status === 'Passed'
    ? 'Passed (verified)'
    : 'Reproduced';

  const note = failIndex >= 0
    ? `Confirmed at step ${failIndex + 1} of ${totalSteps}. Original verdict and evidence unchanged.`
    : `All ${totalSteps} steps verified. Original verdict and evidence unchanged.`;

  return {
    outcome,
    failIndex,
    stepDurations: Array(stepsToRun).fill(perStep),
    note,
  };
}

export function mountDetail(ctx) {
  const { root, run, item } = ctx || {};
  if (!root || !item) return () => {};

  if (rootCleanups.has(root)) {
    try { rootCleanups.get(root)(); } catch (_) {}
  }

  const state = getOrCreateState(run, item, ctx.project);
  state.openSections = new Set();
  state.modeMenuOpen = false;
  state.overflowOpen = false;
  state.confirmRisk = false;

  let activeDialog = null;

  function toast(msg) {
    if (typeof ctx.toast === 'function') ctx.toast(msg);
  }

  function closeLightbox() {
    if (activeDialog) {
      try { if (activeDialog.open) activeDialog.close(); } catch (_) {}
      activeDialog.remove();
      activeDialog = null;
    }
  }

  const view = {
    root,
    disposed: false,
    cleanup: null,
    render,
    toast,
    updateElapsed(ms) {
      const el = root.querySelector('[data-repro-elapsed]');
      if (el) el.textContent = `${(ms / 1000).toFixed(1)}s`;
    },
  };

  function cleanup() {
    if (view.disposed) return;
    view.disposed = true;
    if (state.mounted === view) state.mounted = null;
    closeLightbox();
    document.removeEventListener('click', onDocClick);
    if (rootCleanups.get(root) === cleanup) rootCleanups.delete(root);
  }

  view.cleanup = cleanup;
  state.mounted = view;
  rootCleanups.set(root, cleanup);

  function stepIcon(st) {
    if (st === 'passed') return iconHtml('check-circle', 13);
    if (st === 'failed') return iconHtml('x-circle', 13);
    if (st === 'blocked') return iconHtml('alert-triangle', 13);
    if (st === 'running') return iconHtml('play', 12);
    return iconHtml('clock', 12);
  }

  function openLightbox(kind) {
    closeLightbox();
    const rec = state.record;
    const dlg = document.createElement('dialog');
    dlg.className = 'cs-d-dialog';
    dlg.setAttribute('data-testid', 'detail-lightbox');
    let zoom = 'fit';

    const imgUrl = !item.deleted ? safeMediaUrl(rec.image) : null;
    const vidUrl = !item.deleted ? safeMediaUrl(rec.video) : null;

    function renderDialog() {
      const modeTitle = kind === 'video' ? 'Video replay' : kind === 'trace' ? 'Action trace' : 'Screenshot';
      const fileLabel = kind === 'video'
        ? (vidUrl ? vidUrl.split('/').pop() : 'replay.webm')
        : kind === 'trace'
        ? `${String(item.id).toLowerCase()}-trace.json`
        : (imgUrl ? imgUrl.split('/').pop() : 'screenshot.png');

      let toolsHtml = '';
      if (kind === 'screenshot') {
        toolsHtml = `
          <div class="cs-d-seg" role="group" aria-label="Zoom level">
            <button type="button" class="cs-d-seg-btn" data-zoom-set="fit" aria-pressed="${zoom === 'fit'}">Fit</button>
            <button type="button" class="cs-d-seg-btn" data-zoom-set="100" aria-pressed="${zoom === '100'}">100%</button>
            <button type="button" class="cs-d-seg-btn" data-zoom-set="150" aria-pressed="${zoom === '150'}">150%</button>
            <button type="button" class="cs-d-seg-btn" data-zoom-set="200" aria-pressed="${zoom === '200'}">200%</button>
          </div>
          ${imgUrl ? `<button type="button" class="cs-d-btn cs-d-btn-sm" data-dlg-dl="img">${iconHtml('download', 13)}<span>Download</span></button>` : ''}
        `;
      } else if (kind === 'video') {
        toolsHtml = vidUrl
          ? `<button type="button" class="cs-d-btn cs-d-btn-sm" data-dlg-dl="vid">${iconHtml('download', 13)}<span>Download</span></button>`
          : '';
      } else {
        toolsHtml = `<button type="button" class="cs-d-btn cs-d-btn-sm" data-dlg-dl="trace">${iconHtml('download', 13)}<span>Download trace</span></button>`;
      }

      let stageHtml = '';
      if (kind === 'screenshot' && imgUrl) {
        stageHtml = `<img class="cs-d-dlg-img" data-zoom="${esc(zoom)}" src="${esc(imgUrl)}" alt="${esc(item.name)} screenshot">`;
      } else if (kind === 'video' && vidUrl) {
        stageHtml = `<video class="cs-d-dlg-video" controls autoplay playsinline muted src="${esc(vidUrl)}"></video>`;
      } else {
        const steps = rec.steps || [];
        const maxMs = Math.max(1, ...steps.map((s) => parseInt(s.ms, 10) || 120));
        stageHtml = `
          <div class="cs-d-trace-view">
            <div class="cs-d-trace-head">
              <strong>${esc(item.id)} · Action Trace</strong>
              <span class="cs-d-mono cs-d-muted">${esc(rec.duration)} · ${esc(rec.tech?.browser || 'Chromium')}</span>
            </div>
            ${steps.map((st, idx) => {
              const numMs = parseInt(st.ms, 10) || 0;
              const pct = numMs ? Math.max(8, Math.round((numMs / maxMs) * 100)) : 4;
              return `
                <div class="cs-d-trace-row" data-state="${esc(st.state)}">
                  <span class="cs-d-mono cs-d-muted">Step ${idx + 1}</span>
                  <span>${stepIcon(st.state)}</span>
                  <div class="cs-d-min0">
                    <div>${esc(st.title)}</div>
                    <div class="cs-d-step-sub">${esc(st.target)}</div>
                    <div class="cs-d-trace-bar-wrap"><div class="cs-d-trace-bar" style="width:${pct}%"></div></div>
                  </div>
                  <span class="cs-d-mono cs-d-muted cs-d-right">${esc(st.ms)}</span>
                </div>
              `;
            }).join('')}
          </div>
        `;
      }

      dlg.innerHTML = `
        <div class="cs-d-dlg-head">
          <div class="cs-d-dlg-title">
            <span class="cs-d-id">${esc(item.id)}</span>
            <span>${esc(modeTitle)}</span>
            <span class="cs-d-tag cs-d-mono">${esc(fileLabel)}</span>
          </div>
          <div class="cs-d-dlg-tools">
            ${toolsHtml}
            <button type="button" class="cs-d-icon-btn" data-dlg-close aria-label="Close viewer">${iconHtml('x', 15)}</button>
          </div>
        </div>
        <div class="cs-d-dlg-stage">${stageHtml}</div>
      `;
    }

    function applyZoom() {
      const img = dlg.querySelector('.cs-d-dlg-img');
      if (!img) return;
      img.dataset.zoom = zoom;
      const scale = zoom === '200' ? 2 : zoom === '150' ? 1.5 : zoom === '100' ? 1 : null;
      if (scale) {
        const naturalW = img.naturalWidth || 960;
        img.style.setProperty('--zoom-w', `${Math.round(naturalW * scale)}px`);
      } else {
        img.style.removeProperty('--zoom-w');
      }
      dlg.querySelectorAll('[data-zoom-set]').forEach((b) => {
        b.setAttribute('aria-pressed', String(b.dataset.zoomSet === zoom));
      });
    }

    renderDialog();
    const initialImg = dlg.querySelector('.cs-d-dlg-img');
    if (initialImg) {
      initialImg.addEventListener('load', applyZoom);
      applyZoom();
    }

    dlg.addEventListener('click', (e) => {
      if (e.target === dlg) { closeLightbox(); return; }
      const btn = e.target.closest('button');
      if (!btn) return;
      if (btn.hasAttribute('data-dlg-close')) {
        closeLightbox();
      } else if (btn.dataset.zoomSet) {
        zoom = btn.dataset.zoomSet;
        applyZoom();
      } else if (btn.dataset.dlgDl === 'img' && imgUrl) {
        downloadHref(`${item.id}.png`, imgUrl);
        toast('Downloaded screenshot');
      } else if (btn.dataset.dlgDl === 'vid' && vidUrl) {
        downloadHref(`${item.id}.webm`, vidUrl);
        toast('Downloaded video');
      } else if (btn.dataset.dlgDl === 'trace') {
        downloadTraceJson();
      }
    });
    dlg.addEventListener('cancel', () => closeLightbox());
    document.body.appendChild(dlg);
    activeDialog = dlg;
    try { dlg.showModal(); } catch (_) { dlg.setAttribute('open', ''); }
  }

  function downloadTraceJson() {
    const rec = state.record;
    downloadBlob(`${String(item.id).toLowerCase()}-trace.json`, JSON.stringify({
      run: run?.id,
      ticket: run?.ticket,
      caseId: item.id,
      status: rec.status,
      steps: rec.steps,
      network: rec.network,
      consoleLogs: rec.consoleLogs,
      diagnosticReplays: state.replays,
    }, null, 2));
    toast('Downloaded trace JSON');
  }

  function exportCaseHtml() {
    const rec = state.record;
    const html = `<!doctype html><html lang="en"><head><meta charset="utf-8"><title>${esc(item.id)} — CaseSnap Report</title>
<style>body{font:13px/1.5 'Segoe UI',system-ui,sans-serif;max-width:760px;margin:28px auto;padding:0 16px;color:#18181b}pre{background:#f7f7f5;padding:10px;border:1px solid #e6e6e3;border-radius:6px;overflow:auto}</style></head>
<body><h1>${esc(item.id)} · ${esc(item.name)}</h1>
<p><strong>${esc(run?.ticket || '')}</strong> (${esc(run?.id || '')}) · <strong>${esc(rec.status)}</strong> · ${esc(rec.duration)}</p>
<p><strong>Expected:</strong> ${esc(rec.expected)}<br><strong>Actual:</strong> ${esc(rec.actual)}</p>
${rec.rawError ? `<h2>Raw error</h2><pre>${esc(rec.rawError)}</pre>` : ''}</body></html>`;
    downloadBlob(`${String(item.id).toLowerCase()}-report.html`, html, 'text/html');
    toast(`Exported ${item.id} HTML report`);
  }

  function startReproduce(modeOverride, bypassRiskConfirm = false) {
    if (view.disposed || state.repro.active) return;
    const rec = state.record;
    if (rec.kind === 'unit') {
      copyText(rec.agentPrompt);
      toast('Unit reproduction instructions copied');
      return;
    }

    const mode = modeOverride || state.mode || 'headed';
    state.mode = mode;
    state.modeMenuOpen = false;
    state.overflowOpen = false;

    if (!bypassRiskConfirm && rec.writeRisk) {
      state.confirmRisk = true;
      render();
      return;
    }
    state.confirmRisk = false;

    const plan = buildReplayPlan(rec);
    const steps = (rec.steps || []).map((s) => ({ ...s, state: 'pending', ms: '—' }));
    if (steps.length === 0) {
      steps.push({ title: item.name || 'Execute browser case', target: run?.url || 'localhost:5173', state: 'pending', ms: '—' });
    }

    clearReproTimers(state);
    state.repro = {
      active: true,
      paused: false,
      mode,
      plan,
      steps,
      currentIndex: 0,
      elapsedMs: 0,
      stepTimer: null,
      clockTimer: null,
    };

    state.repro.steps[0].state = 'running';
    state.repro.steps[0].ms = 'running…';

    startClockTimer(state);
    render();
    scheduleCurrentStep(state);
  }

  function advanceStep() {
    if (view.disposed || !state.repro.active) return;
    advanceReproStep(state);
  }

  function stopReproduce() {
    if (!state.repro.active) return;
    finishReproduce(state, 'Cancelled');
  }

  function togglePause() {
    const r = state.repro;
    if (!r.active) return;
    if (r.paused) {
      r.paused = false;
      startClockTimer(state);
      render();
      scheduleCurrentStep(state);
    } else {
      r.paused = true;
      clearReproTimers(state);
      render();
    }
  }

  function onDocClick(e) {
    if ((state.modeMenuOpen || state.overflowOpen) && !root.contains(e.target)) {
      state.modeMenuOpen = false;
      state.overflowOpen = false;
      render();
    }
  }
  document.addEventListener('click', onDocClick);

  function renderReason(rec) {
    if (!rec.reason) return '';
    const isBlocked = rec.status === 'Blocked' || rec.isTechFailure;
    const tone = isBlocked ? 'amber' : 'red';
    const stepPrefix = rec.failedStep
      ? `${isBlocked ? 'Blocked' : 'Failed'} at step ${rec.failedStep} of ${(rec.steps || []).length}`
      : rec.status;
    return `
      <div class="cs-d-reason" data-tone="${tone}">
        <span class="cs-d-reason-ico">${iconHtml(isBlocked ? 'alert-triangle' : 'x-circle', 14)}</span>
        <div class="cs-d-reason-body">
          <div class="cs-d-reason-title">${esc(stepPrefix)}</div>
          <div class="cs-d-reason-text">${esc(rec.reason)}</div>
        </div>
      </div>
    `;
  }

  function renderActions(rec) {
    const imgUrl = !item.deleted ? safeMediaUrl(rec.image) : null;
    const vidUrl = !item.deleted ? safeMediaUrl(rec.video) : null;

    const overflowMenu = `
      <div class="cs-d-overflow-wrap">
        <button type="button" class="cs-d-icon-btn cs-d-more-btn" data-toggle-overflow aria-label="More actions" aria-expanded="${state.overflowOpen ? 'true' : 'false'}" title="More actions">
          ${iconHtml('more-horizontal', 15)}
        </button>
        ${state.overflowOpen ? `
          <div class="cs-d-menu cs-d-menu-right" role="menu" aria-label="Case actions">
            ${imgUrl ? `<button type="button" class="cs-d-menu-item" role="menuitem" data-dl="img"><span class="cs-d-menu-title">${iconHtml('download', 12)} Download screenshot</span></button>` : ''}
            ${vidUrl ? `<button type="button" class="cs-d-menu-item" role="menuitem" data-dl="vid"><span class="cs-d-menu-title">${iconHtml('download', 12)} Download video</span></button>` : ''}
            ${rec.hasTrace ? `<button type="button" class="cs-d-menu-item" role="menuitem" data-dl="trace"><span class="cs-d-menu-title">${iconHtml('download', 12)} Download trace JSON</span></button>` : ''}
            <button type="button" class="cs-d-menu-item" role="menuitem" data-export-case><span class="cs-d-menu-title">${iconHtml('file-text', 12)} Export HTML report</span></button>
          </div>
        ` : ''}
      </div>
    `;

    if (rec.kind === 'unit') {
      return `
        <section class="cs-d-unit-box" aria-label="Unit test actions">
          <div class="cs-d-unit-head">
            <span>Agent-executed unit test</span>
            <span class="cs-d-tag">No MCP shell exec</span>
          </div>
          <pre class="cs-d-unit-code">${esc(rec.unitCmd)}</pre>
          <div class="cs-d-actions">
            <button type="button" class="cs-d-btn cs-d-btn-primary" data-copy-unit>
              ${iconHtml('copy', 13)}
              <span>Copy instructions</span>
            </button>
            <button type="button" class="cs-d-btn" data-request-agent>
              ${iconHtml('terminal', 13)}
              <span>Ask agent to rerun</span>
            </button>
            ${rec.status === 'Failed' ? `<button type="button" class="cs-d-btn" data-copy-error>${iconHtml('copy', 13)}<span>Copy error</span></button>` : ''}
            ${overflowMenu}
          </div>
        </section>
      `;
    }

    const modeName = state.mode === 'headed' ? 'Reproduce' : state.mode === 'headless' ? 'Run headless' : 'Step by step';
    const repro = state.repro;

    return `
      <section class="cs-d-action-block" aria-label="Case actions">
        <div class="cs-d-actions">
          <div class="cs-d-split">
            <button type="button" class="cs-d-btn cs-d-btn-primary" data-testid="reproduce" ${repro.active ? 'disabled' : ''}>
              ${iconHtml('play', 12)}
              <span>${esc(modeName)}</span>
            </button>
            <button type="button" class="cs-d-btn cs-d-btn-primary cs-d-split-caret" data-toggle-mode aria-label="Reproduce mode" aria-expanded="${state.modeMenuOpen ? 'true' : 'false'}" ${repro.active ? 'disabled' : ''}>
              ${iconHtml('chevron-down', 13)}
            </button>
            ${state.modeMenuOpen ? `
              <div class="cs-d-menu" role="menu" aria-label="Reproduction modes">
                <button type="button" class="cs-d-menu-item" role="menuitemradio" aria-checked="${state.mode === 'headed'}" data-pick-mode="headed">
                  <span class="cs-d-menu-title">${iconHtml('play', 12)} Reproduce (Headed)</span>
                  <span class="cs-d-menu-desc">Visible browser replay</span>
                </button>
                <button type="button" class="cs-d-menu-item" role="menuitemradio" aria-checked="${state.mode === 'headless'}" data-pick-mode="headless">
                  <span class="cs-d-menu-title">${iconHtml('terminal', 12)} Run headless</span>
                  <span class="cs-d-menu-desc">Background replay without window</span>
                </button>
                <button type="button" class="cs-d-menu-item" role="menuitemradio" aria-checked="${state.mode === 'step'}" data-pick-mode="step">
                  <span class="cs-d-menu-title">${iconHtml('step-forward', 12)} Step by step</span>
                  <span class="cs-d-menu-desc">Advance one recorded step at a time</span>
                </button>
              </div>
            ` : ''}
          </div>

          <button type="button" class="cs-d-btn" data-copy-error>
            ${iconHtml('copy', 13)}
            <span>Copy error</span>
          </button>

          ${overflowMenu}
        </div>

        ${state.confirmRisk ? `
          <div class="cs-d-notice" data-tone="amber" role="alertdialog" aria-label="Confirm mutating replay">
            <div class="cs-d-notice-head">${iconHtml('alert-triangle', 13)}<span>Write operation requires confirmation</span></div>
            <p class="cs-d-notice-text">This case may modify application state. Confirm to run diagnostic replay.</p>
            <div class="cs-d-notice-actions">
              <button type="button" class="cs-d-btn cs-d-btn-sm cs-d-btn-primary" data-confirm-risk>Confirm &amp; Reproduce</button>
              <button type="button" class="cs-d-btn cs-d-btn-sm" data-cancel-risk>Cancel</button>
            </div>
          </div>
        ` : ''}
      </section>
    `;
  }

  function renderLiveRepro() {
    const repro = state.repro;
    if (!repro.active) return '';
    const total = Math.max(1, repro.steps.length);
    const curIdx = Math.min(repro.currentIndex, total - 1);
    const curStep = repro.steps[curIdx];
    const pct = Math.min(100, Math.round(((curIdx + 1) / total) * 100));
    const elapsedText = `${(repro.elapsedMs / 1000).toFixed(1)}s`;

    return `
      <section class="cs-d-repro-live" data-paused="${repro.paused ? 'true' : 'false'}" aria-live="polite">
        <div class="cs-d-repro-head">
          <div class="cs-d-repro-title">
            <span class="cs-d-pulse" aria-hidden="true"></span>
            <span>${repro.paused ? 'Paused' : 'Reproducing'}</span>
            <span class="cs-d-mono cs-d-repro-step-count">Step ${curIdx + 1}/${total}</span>
          </div>
          <span class="cs-d-mono cs-d-muted" data-repro-elapsed>${esc(elapsedText)}</span>
        </div>
        <div class="cs-d-repro-bar" aria-hidden="true"><div class="cs-d-repro-fill" style="width:${pct}%"></div></div>
        <div class="cs-d-repro-current">${esc(curStep ? curStep.title : '')}</div>
        <div class="cs-d-repro-controls">
          ${repro.mode === 'step'
            ? `<button type="button" class="cs-d-btn cs-d-btn-sm cs-d-btn-primary" data-repro-next>
                ${iconHtml('step-forward', 12)}
                <span>Next step</span>
              </button>`
            : `<button type="button" class="cs-d-btn cs-d-btn-sm" data-repro-pause>
                ${iconHtml(repro.paused ? 'play' : 'pause', 12)}
                <span>${repro.paused ? 'Resume' : 'Pause'}</span>
              </button>`}
          <button type="button" class="cs-d-btn cs-d-btn-sm cs-d-btn-danger" data-testid="stop-reproduce">
            ${iconHtml('square', 12)}
            <span>Stop</span>
          </button>
        </div>
      </section>
    `;
  }

  function renderReplays() {
    if (state.replays.length === 0) return '';
    return `
      <section class="cs-d-replays" aria-label="Diagnostic replays">
        <div class="cs-d-replays-head">
          <span>Diagnostic replay${state.replays.length > 1 ? `s (${state.replays.length})` : ''}</span>
          <span class="cs-d-muted">Original verdict preserved</span>
        </div>
        <ul class="cs-d-replay-list">
          ${state.replays.map((r) => `
            <li class="cs-d-replay-item">
              <div class="cs-d-replay-row">
                <span class="cs-d-status" data-tone="${statusTone(r.outcome)}">
                  <span class="cs-d-status-dot" aria-hidden="true"></span>
                  <span>${esc(r.outcome)}</span>
                </span>
                <span class="cs-d-meta">
                  <span>${esc(r.mode)}</span>
                  <span class="cs-d-dot-sep">·</span>
                  <span class="cs-d-mono">${esc(r.duration)}</span>
                  <span class="cs-d-dot-sep">·</span>
                  <span>${esc(r.when)}</span>
                </span>
              </div>
              <div class="cs-d-replay-note">${esc(r.note)}</div>
            </li>
          `).join('')}
        </ul>
      </section>
    `;
  }

  function renderMedia(rec) {
    if (rec.kind === 'unit') return '';

    if (item.deleted) {
      return `
        <div class="cs-d-media-note">
          ${iconHtml('alert-circle', 13)}
          <span>Evidence files removed · test history preserved.</span>
        </div>
      `;
    }

    const imgUrl = safeMediaUrl(rec.image);
    const vidUrl = safeMediaUrl(rec.video);

    if (!imgUrl && !vidUrl) {
      if (rec.hasTrace) {
        return `
          <div class="cs-d-media-actions">
            <button type="button" class="cs-d-btn cs-d-btn-sm" data-open-trace>${iconHtml('activity', 12)}<span>Trace</span></button>
          </div>
        `;
      }
      if (rec.isTechFailure) {
        return `
          <div class="cs-d-media-note">
            ${iconHtml('alert-triangle', 13)}
            <span>Navigation stopped before page render — no visual media captured.</span>
          </div>
        `;
      }
      return '';
    }

    const showingVideo = state.mediaMode === 'video' && Boolean(vidUrl);
    const imgName = imgUrl ? imgUrl.split('/').pop() : 'screenshot.png';

    return `
      <section class="cs-d-media" aria-label="Evidence artifacts">
        <div class="cs-d-media-bar">
          ${imgUrl && vidUrl ? `
            <div class="cs-d-seg" role="group" aria-label="Artifact view">
              <button type="button" class="cs-d-seg-btn" data-media-mode="screenshot" aria-pressed="${!showingVideo}">Screenshot</button>
              <button type="button" class="cs-d-seg-btn" data-media-mode="video" aria-pressed="${showingVideo}">Video</button>
            </div>
          ` : `<span class="cs-d-media-label">${showingVideo ? 'Video' : 'Screenshot'}</span>`}
          <div class="cs-d-media-tools">
            <button type="button" class="cs-d-btn cs-d-btn-sm" data-open-full="${showingVideo ? 'video' : 'screenshot'}">${iconHtml('maximize', 12)}<span>Fullscreen</span></button>
            ${rec.hasTrace ? `<button type="button" class="cs-d-btn cs-d-btn-sm" data-open-trace>${iconHtml('activity', 12)}<span>Trace</span></button>` : ''}
          </div>
        </div>

        ${showingVideo
          ? `<div class="cs-d-video-wrap">
              <video controls playsinline muted preload="metadata" src="${esc(vidUrl)}"></video>
            </div>`
          : `<button type="button" class="cs-d-shot-btn" data-testid="screenshot" aria-label="Zoom screenshot ${esc(imgName)}">
              <img src="${esc(imgUrl)}" alt="${esc(item.name)} screenshot" data-shot-img>
              <div class="cs-d-shot-foot">
                <span class="cs-d-mono">${esc(imgName)}</span>
                <span class="cs-d-zoom-hint">${iconHtml('zoom-in', 12)} Click to zoom</span>
              </div>
            </button>`}
      </section>
    `;
  }

  function renderExpectedActual(rec) {
    const isErr = rec.status === 'Failed';
    const isWarn = rec.status === 'Blocked';
    return `
      <section class="cs-d-diff" aria-label="Expected versus actual">
        <div class="cs-d-diff-row">
          <span class="cs-d-diff-label">Expected</span>
          <span class="cs-d-diff-val">${esc(rec.expected)}</span>
        </div>
        <div class="cs-d-diff-row ${isErr ? 'cs-d-diff-row-actual' : isWarn ? 'cs-d-diff-row-warn' : ''}">
          <span class="cs-d-diff-label">Actual</span>
          <span class="cs-d-diff-val">${esc(rec.actual)}</span>
        </div>
      </section>
    `;
  }

  function renderTechnicalSections(rec) {
    const steps = rec.steps || [];
    const techEntries = Object.entries(rec.tech || {}).filter(([, v]) => v !== null && v !== undefined && v !== '');
    const logs = rec.consoleLogs || [];
    const net = rec.network || [];
    const isOpen = (key) => (state.openSections.has(key) ? ' open' : '');

    return `
      <section class="cs-d-sections" aria-label="Steps and technical details">
        ${steps.length > 0 ? `
          <details class="cs-d-details" data-sec="steps"${isOpen('steps')}>
            <summary>
              <span class="cs-d-sum-left"><span class="cs-d-chev">${iconHtml('chevron-right', 13)}</span>Test steps</span>
              <span class="cs-d-sum-meta">${steps.length}</span>
            </summary>
            <div class="cs-d-details-body">
              <ol class="cs-d-steps">
                ${steps.map((st, idx) => `
                  <li class="cs-d-step" data-state="${esc(st.state)}">
                    <span class="cs-d-step-ico">${stepIcon(st.state)}</span>
                    <span class="cs-d-step-text">
                      ${idx + 1}. ${esc(st.title)}
                      <span class="cs-d-step-sub">${esc(st.target)}</span>
                    </span>
                    <span class="cs-d-step-dur">${esc(st.ms)}</span>
                  </li>
                `).join('')}
              </ol>
            </div>
          </details>
        ` : ''}

        <details class="cs-d-details" data-sec="technical"${isOpen('technical')}>
          <summary data-testid="technical">
            <span class="cs-d-sum-left"><span class="cs-d-chev">${iconHtml('chevron-right', 13)}</span>Technical details</span>
            <span class="cs-d-sum-meta">${esc(rec.tech?.code || 'OK')}</span>
          </summary>
          <div class="cs-d-details-body">
            <dl class="cs-d-kv">
              ${techEntries.map(([k, v]) => `
                <dt>${esc(k.replace(/([A-Z])/g, ' $1').replace(/^./, (c) => c.toUpperCase()))}</dt>
                <dd>${esc(v)}</dd>
              `).join('')}
            </dl>

            ${logs.length > 0 ? `
              <div class="cs-d-subblock">
                <div class="cs-d-subhead">Console (${logs.length})</div>
                <div class="cs-d-log-list">
                  ${logs.map((l) => `
                    <div class="cs-d-log-row" data-lvl="${esc(l.level)}">
                      <span>${esc(l.ts)}</span>
                      <span>${esc(l.level)}</span>
                      <span>${esc(l.msg)}</span>
                    </div>
                  `).join('')}
                </div>
              </div>
            ` : ''}

            ${net.length > 0 ? `
              <div class="cs-d-subblock">
                <div class="cs-d-subhead">Network (${net.length})</div>
                <table class="cs-d-net-table">
                  <thead><tr><th>Method</th><th>Path</th><th>Status</th><th>Time</th></tr></thead>
                  <tbody>
                    ${net.map((n) => `
                      <tr>
                        <td>${esc(n.method)}</td>
                        <td>${esc(n.path)}${n.note ? `<div class="cs-d-step-sub">${esc(n.note)}</div>` : ''}</td>
                        <td class="${String(n.status).startsWith('2') ? 'cs-d-net-status-ok' : 'cs-d-net-status-err'}">${esc(n.status)}</td>
                        <td>${esc(n.ms)}</td>
                      </tr>
                    `).join('')}
                  </tbody>
                </table>
              </div>
            ` : ''}

            ${rec.stackTrace ? `
              <div class="cs-d-subblock">
                <div class="cs-d-subhead">Stack trace</div>
                <pre class="cs-d-pre">${esc(rec.stackTrace)}</pre>
              </div>
            ` : ''}

            ${rec.rawError ? `
              <div class="cs-d-subblock">
                <div class="cs-d-subhead">Raw error</div>
                <pre class="cs-d-pre">${esc(rec.rawError)}</pre>
              </div>
            ` : ''}
          </div>
        </details>
      </section>
    `;
  }

  function formatErrorClipboard(rec) {
    return [
      `[${run?.ticket || 'CASE'} / ${run?.id || 'RUN'}] ${item.id} · ${item.name}`,
      `Status: ${rec.status}`,
      rec.failedStep ? `Step: ${rec.failedStep} of ${(rec.steps || []).length}` : null,
      `Expected: ${rec.expected}`,
      `Actual: ${rec.actual}`,
      rec.tech?.code ? `Code: ${rec.tech.code}` : null,
      rec.tech?.requestedUrl ? `URL: ${rec.tech.requestedUrl}` : null,
    ].filter(Boolean).join('\n');
  }

  function render() {
    if (view.disposed) return;
    const rec = state.record;

    root.innerHTML = `
      <div class="cs-d">
        <header class="cs-d-head">
          <div class="cs-d-head-top">
            <div class="cs-d-id-row">
              <span class="cs-d-id">${esc(item.id)}</span>
              <span class="cs-d-tag">${esc(item.type || 'Browser')}</span>
              <span class="cs-d-status" data-tone="${statusTone(rec.status)}">
                <span class="cs-d-status-dot" aria-hidden="true"></span>
                <span>${esc(rec.status)}</span>
              </span>
            </div>
            <button type="button" class="cs-d-icon-btn" data-testid="detail-close" aria-label="Close detail panel" title="Close">
              ${iconHtml('x', 15)}
            </button>
          </div>
          <h2 class="cs-d-title">${esc(item.name)}</h2>
          <div class="cs-d-meta">
            <span class="cs-d-mono">${esc(run?.ticket || '')}</span>
            <span class="cs-d-dot-sep">·</span>
            <span class="cs-d-mono">${esc(run?.id || '')}</span>
            <span class="cs-d-dot-sep">·</span>
            <span class="cs-d-mono">${esc(run?.url || 'localhost:5173')}</span>
            <span class="cs-d-dot-sep">·</span>
            <span class="cs-d-mono">${esc(rec.duration)}</span>
          </div>
        </header>

        <div class="cs-d-body">
          ${renderReason(rec)}
          ${renderActions(rec)}
          ${renderLiveRepro()}
          ${renderReplays()}
          ${renderMedia(rec)}
          ${renderExpectedActual(rec)}
          ${renderTechnicalSections(rec)}
        </div>
      </div>
    `;

    bindEvents(rec);
  }

  function bindEvents(rec) {
    const shotImg = root.querySelector('[data-shot-img]');
    if (shotImg) {
      shotImg.addEventListener('error', () => {
        const fb = document.createElement('div');
        fb.className = 'cs-d-shot-fallback';
        fb.innerHTML = `${iconHtml('image', 15)}<span>Screenshot preview unavailable</span>`;
        shotImg.replaceWith(fb);
      }, { once: true });
    }

    root.querySelectorAll('details[data-sec]').forEach((det) => {
      det.addEventListener('toggle', () => {
        const k = det.dataset.sec;
        if (!k) return;
        if (det.open) state.openSections.add(k);
        else state.openSections.delete(k);
      });
    });

    const container = root.querySelector('.cs-d');
    if (!container) return;

    container.addEventListener('click', (e) => {
      const btn = e.target.closest('button');
      if (!btn) return;

      if (btn.dataset.testid === 'detail-close') {
        if (typeof ctx.close === 'function') ctx.close();
        return;
      }

      if (btn.dataset.testid === 'reproduce') {
        startReproduce(state.mode);
        return;
      }

      if (btn.dataset.testid === 'stop-reproduce') {
        stopReproduce();
        return;
      }

      if (btn.hasAttribute('data-repro-pause')) {
        togglePause();
        return;
      }

      if (btn.hasAttribute('data-repro-next')) {
        advanceStep();
        return;
      }

      if (btn.hasAttribute('data-toggle-mode')) {
        e.stopPropagation();
        state.modeMenuOpen = !state.modeMenuOpen;
        state.overflowOpen = false;
        render();
        return;
      }

      if (btn.hasAttribute('data-toggle-overflow')) {
        e.stopPropagation();
        state.overflowOpen = !state.overflowOpen;
        state.modeMenuOpen = false;
        render();
        return;
      }

      if (btn.dataset.pickMode) {
        state.mode = btn.dataset.pickMode;
        state.modeMenuOpen = false;
        startReproduce(state.mode);
        return;
      }

      if (btn.hasAttribute('data-confirm-risk')) {
        startReproduce(state.mode, true);
        return;
      }

      if (btn.hasAttribute('data-cancel-risk')) {
        state.confirmRisk = false;
        render();
        return;
      }

      if (btn.dataset.testid === 'screenshot') {
        openLightbox('screenshot');
        return;
      }

      if (btn.dataset.mediaMode) {
        state.mediaMode = btn.dataset.mediaMode;
        render();
        return;
      }

      if (btn.dataset.openFull) {
        openLightbox(btn.dataset.openFull);
        return;
      }

      if (btn.hasAttribute('data-open-trace')) {
        openLightbox('trace');
        return;
      }

      if (btn.dataset.dl) {
        state.overflowOpen = false;
        render();
        if (btn.dataset.dl === 'img' && rec.image) {
          downloadHref(`${item.id}.png`, rec.image);
          toast('Downloaded screenshot');
        } else if (btn.dataset.dl === 'vid' && rec.video) {
          downloadHref(`${item.id}.webm`, rec.video);
          toast('Downloaded video');
        } else if (btn.dataset.dl === 'trace') {
          downloadTraceJson();
        }
        return;
      }

      if (btn.hasAttribute('data-export-case')) {
        state.overflowOpen = false;
        render();
        exportCaseHtml();
        return;
      }

      if (btn.hasAttribute('data-copy-error')) {
        copyText(formatErrorClipboard(rec));
        toast('Error summary copied');
        return;
      }

      if (btn.hasAttribute('data-copy-unit')) {
        copyText(rec.agentPrompt);
        toast('Unit reproduction instructions copied');
        return;
      }

      if (btn.hasAttribute('data-request-agent')) {
        toast(`Sent rerun request for ${item.id} to connected AI agent`);
      }
    });
  }

  render();

  if (ctx.autoReproduce && state.record.kind !== 'unit') {
    if (!state.repro.active) startReproduce('headed', true);
  } else if (ctx.autoReproduce && state.record.kind === 'unit') {
    copyText(state.record.agentPrompt);
    toast('Unit reproduction instructions copied');
  }

  return cleanup;
}
