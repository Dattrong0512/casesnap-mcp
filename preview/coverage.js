// CaseSnap Preview — Code Coverage Diff Inspector
// Vanilla ES module. Zero external dependencies, zero network calls.

const PREF_STORAGE_KEY = 'casesnap.preview.coverage.pref.v1';
const VALID_PREFS = new Set(['ask', 'isolated', 'dependency', 'skip']);

const FALLBACK_ICONS = {
  x: '<path d="M18 6 6 18M6 6l12 12"/>',
  'file-code': '<path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8Z"/><path d="M14 2v6h6"/><path d="m10 13-2 2 2 2"/><path d="m14 13 2 2-2 2"/>',
  'chevron-down': '<path d="m6 9 6 6 6-6"/>',
  'chevron-right': '<path d="m9 18 6-6-6-6"/>',
};

// Coherent mock coverage diff for AUTH-123 R042 (preview mode only; never used when window.caseSnapLive is truthy).
const AUTH_123_R042_COVERAGE = Object.freeze({
  runId: 'R042',
  projectId: 'my-app',
  revision: '9f3a1c2',
  baseRevision: '8c41f20',
  sourceTool: 'c8',
  measurementScope: 'changed_lines',
  measuredAt: '2026-12-30T14:18:04Z',
  reportArtifactRef: 'reports/AUTH-123-R042-coverage.html',
  lines: Object.freeze({ covered: 92, total: 100 }),
  branches: Object.freeze({ covered: 22, total: 26 }),
  functions: Object.freeze({ covered: 18, total: 19 }),
  files: Object.freeze([
    Object.freeze({
      path: 'src/auth/lockoutPolicy.ts',
      lines: Object.freeze({ covered: 38, total: 42 }),
      uncoveredLines: Object.freeze([64, 65, 66, 91]),
      diff: Object.freeze([
        { oldLine: 55, newLine: 55, kind: 'context', text: 'export function evaluateLockout(state: AuthState, nowMs: number) {', covered: null, testIds: [] },
        { oldLine: 56, newLine: null, kind: 'removed', text: '  if (state.failedAttempts >= 5) return { locked: true };', covered: null, testIds: [] },
        { oldLine: null, newLine: 56, kind: 'added', text: '  const windowExpired = nowMs - state.lastFailedAt > COOLDOWN_MS;', covered: true, testIds: ['U01', 'U03'] },
        { oldLine: null, newLine: 57, kind: 'added', text: '  if (windowExpired) return { locked: false, attempts: 0 };', covered: true, testIds: ['U03'] },
        { oldLine: null, newLine: 58, kind: 'added', text: '  const attempts = state.failedAttempts + 1;', covered: true, testIds: ['U01', 'E01', 'E02'] },
        { oldLine: null, newLine: 59, kind: 'added', text: '  if (attempts >= MAX_ATTEMPTS) {', covered: true, testIds: ['U01', 'E02'] },
        { oldLine: null, newLine: 60, kind: 'added', text: '    return { locked: true, attempts, until: nowMs + COOLDOWN_MS };', covered: true, testIds: ['U02', 'U04', 'E02'] },
        { oldLine: null, newLine: 61, kind: 'added', text: '  }', covered: null, testIds: [] },
        { oldLine: 57, newLine: 62, kind: 'context', text: '  return { locked: false, attempts };', covered: true, testIds: ['U01', 'E01'] },
        { oldLine: null, newLine: 64, kind: 'added', text: '  if (state.overrideUntil && state.overrideUntil > nowMs) {', covered: false, testIds: [] },
        { oldLine: null, newLine: 65, kind: 'added', text: '    return { locked: false, attempts: 0, bypassed: true };', covered: false, testIds: [] },
        { oldLine: null, newLine: 66, kind: 'added', text: '  }', covered: null, testIds: [] },
        { oldLine: 88, newLine: 89, kind: 'context', text: 'export function isTokenAllowed(account: Account, nowMs: number) {', covered: null, testIds: [] },
        { oldLine: null, newLine: 90, kind: 'added', text: '  if (account.lockedUntil && account.lockedUntil > nowMs) return false;', covered: true, testIds: ['U02', 'E03'] },
        { oldLine: null, newLine: 91, kind: 'added', text: '  if (account.requiresAdminReset) return false;', covered: false, testIds: [] },
        { oldLine: 89, newLine: 92, kind: 'context', text: '  return account.active;', covered: true, testIds: ['U02'] },
      ]),
    }),
    Object.freeze({
      path: 'src/auth/loginController.ts',
      lines: Object.freeze({ covered: 31, total: 34 }),
      uncoveredLines: Object.freeze([118, 142, 143]),
      diff: Object.freeze([
        { oldLine: 112, newLine: 112, kind: 'context', text: 'export async function handleLogin(req: LoginReq, res: Response) {', covered: null, testIds: [] },
        { oldLine: 113, newLine: null, kind: 'removed', text: '  const ok = await verifyPassword(req.email, req.password);', covered: null, testIds: [] },
        { oldLine: null, newLine: 113, kind: 'added', text: '  const account = await findAccount(req.email);', covered: true, testIds: ['E01', 'E02', 'E03'] },
        { oldLine: null, newLine: 114, kind: 'added', text: '  if (!isTokenAllowed(account, Date.now())) {', covered: true, testIds: ['U02', 'E03'] },
        { oldLine: null, newLine: 115, kind: 'added', text: '    await auditLog.emit("auth.lockout.blocked", { id: account.id });', covered: true, testIds: ['U04', 'E02'] },
        { oldLine: null, newLine: 116, kind: 'added', text: '    return res.status(423).json({ code: "ACCOUNT_LOCKED" });', covered: true, testIds: ['E02'] },
        { oldLine: null, newLine: 117, kind: 'added', text: '  }', covered: null, testIds: [] },
        { oldLine: null, newLine: 118, kind: 'added', text: '  if (req.headers["x-retry-after"]) res.setHeader("Retry-After", "900");', covered: false, testIds: [] },
        { oldLine: 114, newLine: 119, kind: 'context', text: '  const ok = await verifyPassword(account, req.password);', covered: true, testIds: ['E01'] },
      ]),
    }),
    Object.freeze({
      path: 'src/ui/LoginForm.tsx',
      lines: Object.freeze({ covered: 23, total: 24 }),
      uncoveredLines: Object.freeze([77]),
      diff: Object.freeze([
        { oldLine: 72, newLine: 72, kind: 'context', text: '  const showLockout = error?.code === "ACCOUNT_LOCKED";', covered: true, testIds: ['E01', 'E02'] },
        { oldLine: null, newLine: 73, kind: 'added', text: '  const bannerRole = showLockout ? "alert" : "status";', covered: true, testIds: [] },
        { oldLine: null, newLine: 74, kind: 'added', text: '  if (showLockout) {', covered: true, testIds: ['E02'] },
        { oldLine: null, newLine: 75, kind: 'added', text: '    return <LockoutBanner role={bannerRole} retryMinutes={15} />;', covered: true, testIds: ['E02'] },
        { oldLine: null, newLine: 76, kind: 'added', text: '  }', covered: null, testIds: [] },
        { oldLine: null, newLine: 77, kind: 'added', text: '  if (error?.retryAfter) return <CooldownNotice seconds={error.retryAfter} />;', covered: false, testIds: [] },
        { oldLine: 73, newLine: 78, kind: 'context', text: '  return <FormError message={error?.message} />;', covered: true, testIds: ['E01'] },
      ]),
    }),
  ]),
});

function icon(name, size = 14) {
  if (typeof window !== 'undefined' && typeof window.icon === 'function') {
    const out = window.icon(name, size);
    if (typeof out === 'string' && out.trim().startsWith('<svg')) return out;
  }
  const body = FALLBACK_ICONS[name] || FALLBACK_ICONS['file-code'];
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

function readMap(storageKey) {
  try {
    const raw = window.localStorage.getItem(storageKey);
    if (!raw) return {};
    const parsed = JSON.parse(raw);
    return parsed && typeof parsed === 'object' && !Array.isArray(parsed) ? parsed : {};
  } catch (_) {
    return {};
  }
}

function writeMap(storageKey, map) {
  try {
    window.localStorage.setItem(storageKey, JSON.stringify(map));
  } catch (_) {
    // Ignore storage quota or privacy restrictions.
  }
}

function normalizeProject(projectId) {
  const key = String(projectId || 'my-app').trim();
  return key || 'my-app';
}

function calcPct(metric) {
  const covered = Number(metric && metric.covered) || 0;
  const total = Number(metric && metric.total) || 0;
  return total > 0 ? Math.round((covered / total) * 100) : 0;
}

export function getCoveragePreference(projectId) {
  const map = readMap(PREF_STORAGE_KEY);
  const val = map[normalizeProject(projectId)];
  return VALID_PREFS.has(val) ? val : 'ask';
}

export function setCoveragePreference(projectId, pref) {
  const next = VALID_PREFS.has(pref) ? pref : 'ask';
  const map = readMap(PREF_STORAGE_KEY);
  map[normalizeProject(projectId)] = next;
  writeMap(PREF_STORAGE_KEY, map);
  return next;
}

function getCoverageForRun(run) {
  if (!run) return null;
  if (run.coverageDeclined) return null;
  const projectId = normalizeProject(run.project);
  if (getCoveragePreference(projectId) === 'skip') return null;

  // Production mode: consume run.coverage only, never fall back to mock data.
  if (typeof window !== 'undefined' && window.caseSnapLive) {
    return run.coverage && typeof run.coverage === 'object' ? run.coverage : null;
  }

  if (run.coverage && typeof run.coverage === 'object') {
    return run.coverage;
  }

  const ticket = String(run.ticket || '').toUpperCase();
  const runId = String(run.id || '').toUpperCase();
  if (ticket === 'DECL-001') return null;
  if (ticket === 'AUTH-123' && runId === 'R042') {
    return AUTH_123_R042_COVERAGE;
  }
  return null;
}

function splitHunks(diff) {
  if (!Array.isArray(diff) || diff.length === 0) return [];
  const hunks = [];
  let current = [];
  let prevOld = null;
  let prevNew = null;

  for (const line of diff) {
    const oldNum = typeof line.oldLine === 'number' ? line.oldLine : null;
    const newNum = typeof line.newLine === 'number' ? line.newLine : null;
    const oldGap = oldNum !== null && prevOld !== null && oldNum > prevOld + 1;
    const newGap = newNum !== null && prevNew !== null && newNum > prevNew + 1;

    if (current.length > 0 && (oldGap || newGap)) {
      hunks.push(current);
      current = [];
    }
    current.push(line);
    if (oldNum !== null) prevOld = oldNum;
    if (newNum !== null) prevNew = newNum;
  }
  if (current.length > 0) hunks.push(current);

  return hunks.map((lines) => {
    const firstOld = lines.find((l) => typeof l.oldLine === 'number');
    const firstNew = lines.find((l) => typeof l.newLine === 'number');
    const oldStart = firstOld ? firstOld.oldLine : 0;
    const newStart = firstNew ? firstNew.newLine : 0;
    const oldCount = lines.filter((l) => l.kind !== 'added').length;
    const newCount = lines.filter((l) => l.kind !== 'removed').length;
    return {
      header: `@@ -${oldStart},${oldCount} +${newStart},${newCount} @@`,
      lines,
    };
  });
}

function splitFilePath(rawPath) {
  const full = String(rawPath || '');
  const idx = full.lastIndexOf('/');
  if (idx === -1) return { dir: '', name: full };
  return { dir: full.slice(0, idx + 1), name: full.slice(idx + 1) };
}

function formatRevision(data) {
  const rev = data.revision ? String(data.revision) : '';
  const base = data.baseRevision ? String(data.baseRevision) : '';
  if (base && rev) return `${base}..${rev}`;
  return rev || base;
}

export function coverageSummary(run) {
  const data = getCoverageForRun(run);
  if (!data) return '';
  const pct = calcPct(data.lines);
  const scope = data.measurementScope === 'changed_lines' ? 'Changed lines' : String(data.measurementScope || 'Coverage');
  return `<button type="button" class="cov-summary-btn" data-testid="coverage" title="Inspect code coverage diff (${esc(pct)}% ${esc(scope)})">${esc(pct)}% coverage</button>`;
}

export function mountCoverage(ctx = {}) {
  const root = ctx.root;
  if (!root) return () => {};

  const run = ctx.run || null;
  const data = getCoverageForRun(run);
  const collapsed = new Set();
  let disposed = false;
  let pinnedLine = null;
  let activeLine = null;

  document.body.classList.add('cov-diff-open');

  function getTooltipEl() {
    return root.querySelector('[data-testid="cov-tooltip"]');
  }

  function hideTooltip() {
    const tip = getTooltipEl();
    if (tip) tip.hidden = true;
    if (activeLine) {
      activeLine.removeAttribute('aria-describedby');
      activeLine.classList.remove('is-tip-active');
      activeLine = null;
    }
    pinnedLine = null;
  }

  function positionTooltip(lineEl) {
    const tip = getTooltipEl();
    if (!tip || !lineEl) return;
    const lineRect = lineEl.getBoundingClientRect();
    const body = root.querySelector('.cov-body');
    if (body) {
      const bodyRect = body.getBoundingClientRect();
      if (lineRect.bottom < bodyRect.top || lineRect.top > bodyRect.bottom) {
        hideTooltip();
        return;
      }
    }
    const tipRect = tip.getBoundingClientRect();
    const vw = window.innerWidth;
    const vh = window.innerHeight;

    let top = lineRect.top - tipRect.height - 6;
    if (top < 8) top = lineRect.bottom + 6;
    if (top + tipRect.height > vh - 8) top = Math.max(8, vh - tipRect.height - 8);

    const anchorLeft = lineRect.left + 84;
    const maxLeft = Math.max(8, vw - tipRect.width - 8);
    const left = Math.min(Math.max(8, anchorLeft), maxLeft);

    tip.style.top = `${Math.round(top)}px`;
    tip.style.left = `${Math.round(left)}px`;
  }

  function showTooltipFor(lineEl, { pin = false } = {}) {
    const tip = getTooltipEl();
    if (!tip || !lineEl) return;

    const coveredAttr = lineEl.getAttribute('data-covered');
    if (coveredAttr !== 'true' && coveredAttr !== 'false') return;

    if (activeLine && activeLine !== lineEl) {
      activeLine.removeAttribute('aria-describedby');
      activeLine.classList.remove('is-tip-active');
    }

    const rawTests = lineEl.getAttribute('data-cov-tests') || '';
    const testIds = rawTests ? rawTests.split('\u001f').filter(Boolean) : [];

    if (coveredAttr === 'false') {
      tip.innerHTML =
        `<span class="cov-tip-dot is-miss" aria-hidden="true"></span>` +
        `<span class="cov-tip-text">Uncovered line</span>`;
    } else if (testIds.length > 0) {
      const chips = testIds.map((id) => `<span class="cov-tip-id">${esc(id)}</span>`).join('');
      tip.innerHTML =
        `<span class="cov-tip-dot is-hit" aria-hidden="true"></span>` +
        `<span class="cov-tip-text">Covered by</span>` +
        `<span class="cov-tip-ids">${chips}</span>`;
    } else {
      tip.innerHTML =
        `<span class="cov-tip-dot is-hit" aria-hidden="true"></span>` +
        `<span class="cov-tip-text">Covered · attribution unavailable</span>`;
    }

    tip.hidden = false;
    activeLine = lineEl;
    if (pin) pinnedLine = lineEl;
    lineEl.setAttribute('aria-describedby', 'cov-line-tooltip');
    lineEl.classList.add('is-tip-active');
    positionTooltip(lineEl);
  }

  function renderFile(file, idx) {
    const isCollapsed = collapsed.has(idx);
    const pct = calcPct(file.lines);
    const uncoveredCount = Array.isArray(file.uncoveredLines)
      ? file.uncoveredLines.length
      : Math.max(0, (Number(file.lines && file.lines.total) || 0) - (Number(file.lines && file.lines.covered) || 0));
    const { dir, name } = splitFilePath(file.path);
    const hunks = splitHunks(file.diff);

    const statusBadge = uncoveredCount > 0
      ? `<span class="cov-file-badge is-miss">${esc(uncoveredCount)} uncovered</span>`
      : `<span class="cov-file-badge is-hit">100%</span>`;

    const hunksHtml = isCollapsed
      ? ''
      : `<div class="cov-diff-scroll">` +
          `<div class="cov-diff-table" role="region" aria-label="${esc(file.path)} diff">` +
            (hunks.length === 0
              ? `<div class="cov-diff-empty">No changed lines in diff.</div>`
              : hunks.map((hunk) => {
                  const rowsHtml = hunk.lines.map((line) => {
                    const kind = line.kind === 'added' || line.kind === 'removed' ? line.kind : 'context';
                    const sign = kind === 'added' ? '+' : kind === 'removed' ? '-' : ' ';
                    const covVal = line.covered === true ? 'true' : line.covered === false ? 'false' : 'null';
                    const gutterClass = covVal === 'true' ? 'is-cov-hit' : covVal === 'false' ? 'is-cov-miss' : 'is-cov-none';
                    const testIds = Array.isArray(line.testIds) ? line.testIds.map((t) => String(t)) : [];
                    const interactive = covVal === 'true' || covVal === 'false';
                    const lineLabel = covVal === 'true'
                      ? (testIds.length ? `Line ${line.newLine ?? line.oldLine}, covered by ${testIds.join(', ')}` : `Line ${line.newLine ?? line.oldLine}, covered, attribution unavailable`)
                      : covVal === 'false'
                        ? `Line ${line.newLine ?? line.oldLine}, uncovered`
                        : '';

                    return (
                      `<div class="cov-line is-${esc(kind)}${interactive ? ' is-trackable' : ''}" ` +
                        `data-testid="cov-line" data-kind="${esc(kind)}" data-covered="${esc(covVal)}" ` +
                        `data-cov-tests="${esc(testIds.join('\u001f'))}"` +
                        (interactive ? ` tabindex="0" aria-label="${esc(lineLabel)}"` : '') +
                      `>` +
                        `<span class="cov-ln cov-ln-old" aria-hidden="true">${line.oldLine != null ? esc(line.oldLine) : ''}</span>` +
                        `<span class="cov-ln cov-ln-new" aria-hidden="true">${line.newLine != null ? esc(line.newLine) : ''}</span>` +
                        `<span class="cov-gutter ${gutterClass}" data-testid="cov-gutter" aria-hidden="true"></span>` +
                        `<span class="cov-sign" aria-hidden="true">${sign}</span>` +
                        `<span class="cov-code">${esc(line.text)}</span>` +
                      `</div>`
                    );
                  }).join('');

                  return (
                    `<div class="cov-hunk" data-testid="cov-hunk">${esc(hunk.header)}</div>` +
                    rowsHtml
                  );
                }).join('')) +
          `</div>` +
        `</div>`;

    return (
      `<section class="cov-file${isCollapsed ? ' is-collapsed' : ''}" data-testid="cov-file">` +
        `<button type="button" class="cov-file-head" data-testid="cov-file-toggle" data-action="toggle-file" data-file-index="${idx}" aria-expanded="${isCollapsed ? 'false' : 'true'}" title="${esc(file.path)}">` +
          `<span class="cov-file-chev">${icon(isCollapsed ? 'chevron-right' : 'chevron-down', 13)}</span>` +
          `<span class="cov-file-path">` +
            (dir ? `<span class="cov-file-dir">${esc(dir)}</span>` : '') +
            `<span class="cov-file-name">${esc(name)}</span>` +
          `</span>` +
          `<span class="cov-file-meta">` +
            `<span class="cov-file-pct cov-mono">${esc(pct)}%</span>` +
            statusBadge +
          `</span>` +
        `</button>` +
        hunksHtml +
      `</section>`
    );
  }

  function render() {
    if (disposed) return;

    const prevBody = root.querySelector('.cov-body');
    const savedScroll = prevBody ? prevBody.scrollTop : 0;

    if (!data) {
      root.innerHTML = `
        <div class="cov-panel" data-testid="coverage-panel">
          <header class="cov-head">
            <div class="cov-head-top">
              <div class="cov-title-group">
                <h2 class="cov-title">Code coverage</h2>
                ${run ? `<span class="cov-meta-mono">${esc(run.ticket)} · ${esc(run.id)}</span>` : ''}
              </div>
              <button type="button" class="cov-icon-btn" data-testid="detail-close" data-action="close" aria-label="Close coverage panel">
                ${icon('x', 15)}
              </button>
            </div>
          </header>
          <div class="cov-body">
            <p class="cov-empty">Coverage is hidden or not recorded for this run.</p>
          </div>
        </div>
      `;
      return;
    }

    const files = Array.isArray(data.files) ? data.files : [];
    const linesPct = calcPct(data.lines);
    const branchesPct = calcPct(data.branches);
    const funcsPct = calcPct(data.functions);
    const revText = formatRevision(data);

    root.innerHTML = `
      <div class="cov-panel" data-testid="coverage-panel">
        <header class="cov-head">
          <div class="cov-head-top">
            <div class="cov-title-group">
              <h2 class="cov-title">Coverage diff</h2>
              ${run ? `<span class="cov-meta-mono">${esc(run.ticket)} · ${esc(data.runId || run.id)}</span>` : ''}
            </div>
            <button type="button" class="cov-icon-btn" data-testid="detail-close" data-action="close" aria-label="Close coverage panel">
              ${icon('x', 15)}
            </button>
          </div>
          <div class="cov-strip" data-testid="cov-metrics" aria-label="Coverage metrics">
            <span class="cov-strip-item"><span class="cov-strip-k">Lines</span> <strong class="cov-mono">${esc(linesPct)}%</strong> <span class="cov-strip-sub cov-mono">${esc(data.lines?.covered ?? 0)}/${esc(data.lines?.total ?? 0)}</span></span>
            <span class="cov-strip-sep" aria-hidden="true">·</span>
            <span class="cov-strip-item"><span class="cov-strip-k">Branches</span> <strong class="cov-mono">${esc(branchesPct)}%</strong> <span class="cov-strip-sub cov-mono">${esc(data.branches?.covered ?? 0)}/${esc(data.branches?.total ?? 0)}</span></span>
            <span class="cov-strip-sep" aria-hidden="true">·</span>
            <span class="cov-strip-item"><span class="cov-strip-k">Functions</span> <strong class="cov-mono">${esc(funcsPct)}%</strong> <span class="cov-strip-sub cov-mono">${esc(data.functions?.covered ?? 0)}/${esc(data.functions?.total ?? 0)}</span></span>
            ${revText ? `<span class="cov-strip-rev cov-mono" title="Revision range">${esc(revText)}</span>` : ''}
          </div>
        </header>

        <div class="cov-body">
          ${files.length > 0 ? files.map((f, i) => renderFile(f, i)).join('') : '<p class="cov-empty">No changed files in this coverage diff.</p>'}
        </div>

        <div class="cov-tooltip" id="cov-line-tooltip" role="tooltip" data-testid="cov-tooltip" hidden></div>
      </div>
    `;

    const nextBody = root.querySelector('.cov-body');
    if (nextBody && savedScroll > 0) nextBody.scrollTop = savedScroll;
  }

  function onClick(e) {
    const actionBtn = e.target.closest('[data-action]');
    if (actionBtn) {
      const action = actionBtn.getAttribute('data-action');
      if (action === 'close') {
        if (typeof ctx.close === 'function') ctx.close();
      } else if (action === 'toggle-file') {
        const idx = Number(actionBtn.getAttribute('data-file-index'));
        if (Number.isInteger(idx)) {
          hideTooltip();
          if (collapsed.has(idx)) collapsed.delete(idx);
          else collapsed.add(idx);
          render();
        }
      }
      return;
    }

    const lineEl = e.target.closest('.cov-line.is-trackable');
    if (lineEl) {
      if (pinnedLine === lineEl) {
        hideTooltip();
      } else {
        showTooltipFor(lineEl, { pin: true });
      }
      return;
    }

    if (pinnedLine) hideTooltip();
  }

  function onMouseOver(e) {
    if (pinnedLine) return;
    const lineEl = e.target.closest('.cov-line.is-trackable');
    if (lineEl) {
      if (activeLine !== lineEl) showTooltipFor(lineEl);
    } else if (activeLine && !activeLine.matches(':focus')) {
      hideTooltip();
    }
  }

  function onMouseLeave() {
    if (!pinnedLine && (!activeLine || !activeLine.matches(':focus'))) {
      hideTooltip();
    }
  }

  function onFocusIn(e) {
    const lineEl = e.target.closest('.cov-line.is-trackable');
    if (lineEl) {
      pinnedLine = null;
      showTooltipFor(lineEl);
    }
  }

  function onFocusOut(e) {
    if (pinnedLine) return;
    const next = e.relatedTarget && e.relatedTarget.closest ? e.relatedTarget.closest('.cov-line.is-trackable') : null;
    if (!next) hideTooltip();
  }

  function onKeyDown(e) {
    if (e.key === 'Escape' && activeLine) {
      hideTooltip();
    }
  }

  function onScroll() {
    if (activeLine) positionTooltip(activeLine);
  }

  root.addEventListener('click', onClick);
  root.addEventListener('mouseover', onMouseOver);
  root.addEventListener('mouseleave', onMouseLeave);
  root.addEventListener('focusin', onFocusIn);
  root.addEventListener('focusout', onFocusOut);
  root.addEventListener('scroll', onScroll, true);
  document.addEventListener('keydown', onKeyDown);

  render();

  return () => {
    disposed = true;
    document.body.classList.remove('cov-diff-open');
    root.removeEventListener('click', onClick);
    root.removeEventListener('mouseover', onMouseOver);
    root.removeEventListener('mouseleave', onMouseLeave);
    root.removeEventListener('focusin', onFocusIn);
    root.removeEventListener('focusout', onFocusOut);
    root.removeEventListener('scroll', onScroll, true);
    document.removeEventListener('keydown', onKeyDown);
    root.innerHTML = '';
  };
}
