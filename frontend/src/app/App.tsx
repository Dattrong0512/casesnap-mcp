import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { ChevronDown, Circle, CircleCheck, CircleDashed, CircleX, Copy, GitBranch, Globe, Image as ImageIcon, PanelLeft, Settings, TriangleAlert, User } from 'lucide-react';
import { api, ApiError, artifactsOf, safeHttpUrl } from '../lib/api';
import { applyTheme, readThemePref, saveThemePref, statusKey } from '../lib/format';
import type { CoveragePreference, EvidenceFilter, RunSummary, RunTab, ThemePref } from '../lib/types';
import { CoveragePanel } from '../features/coverage/CoveragePanel';
import { DetailPanel } from '../features/detail/DetailPanel';
import { EvidenceView } from '../features/evidence/EvidenceView';
import { PipelineView } from '../features/pipeline/PipelineView';
import { ProfilesDialog } from '../features/profiles/ProfilesDialog';
import { SettingsDialog } from '../features/settings/SettingsDialog';

declare global {
  interface Window {
    caseSnapLive?: boolean;
    caseSnapDesktop?: { isDesktop: boolean };
  }
}

const SAMPLE_PROMPT =
  'Use casesnap-mcp to test ticket AUTH-123 on http://localhost:5173. Create the test cases and collect evidence.';
const ACTIVE_RUN_STATUSES = new Set(['planning', 'queued', 'running', 'waitingforagent']);
const DONE_CASE_STATUSES = new Set(['passed', 'failed', 'blocked', 'cancelled']);

function pipelineCapacity() {
  // Reserve the header, stages, group headers and space for a failure reason.
  const fixedHeight = window.innerWidth <= 780 ? 460 : 380;
  return Math.max(0, Math.floor((window.innerHeight - fixedHeight) / 56));
}

function shortTitle(run: RunSummary) {
  const { title, ticket } = run;
  return title.startsWith(ticket) && !/\w/.test(title[ticket.length] || '')
    ? title.slice(ticket.length).replace(/^[\s:\-–—·/]+/, '')
    : title;
}

function verdictOf(run: RunSummary) {
  return run.verdict && statusKey(run.verdict) !== 'pending' ? run.verdict : run.status || 'Pending';
}

function TicketIcon({ verdict }: { verdict: string }) {
  const key = statusKey(verdict);
  const Icon = key === 'passed' ? CircleCheck : key === 'failed' ? CircleX :
    key === 'blocked' ? TriangleAlert : ACTIVE_RUN_STATUSES.has(key) ? CircleDashed : Circle;
  return <Icon size={16} className={`ticket-icon is-${key}`} aria-hidden="true" />;
}

interface ToastItem {
  id: number;
  message: string;
  isError?: boolean;
  downloadUrl?: string;
}

export function App() {
  const [runs, setRuns] = useState<RunSummary[]>([]);
  const [project, setProject] = useState('');
  const [run, setRun] = useState<RunSummary | null>(null);
  const [loading, setLoading] = useState(true);
  const [authError, setAuthError] = useState('');

  const [tab, setTab] = useState<RunTab>('pipeline');
  const [query, setQuery] = useState('');
  const [evidenceFilter, setEvidenceFilter] = useState<EvidenceFilter>('issues');
  const [checkedIds, setCheckedIds] = useState<Set<string>>(new Set());
  const [groupState, setGroupState] = useState<Record<string, Partial<Record<'browser' | 'unit', boolean>>>>({});
  const [rowCapacity, setRowCapacity] = useState(pipelineCapacity);

  const [detailCaseId, setDetailCaseId] = useState<string | null>(null);
  const [autoReproduce, setAutoReproduce] = useState(false);
  const [coverageOpen, setCoverageOpen] = useState(false);
  const [evidenceAutoOpened, setEvidenceAutoOpened] = useState(false);

  const [accountLabel, setAccountLabel] = useState('Choose account');
  const [profilesOpen, setProfilesOpen] = useState(false);
  const [settingsOpen, setSettingsOpen] = useState(false);
  const [themePref, setThemePref] = useState<ThemePref>(() => readThemePref());

  const [sidebarCollapsed, setSidebarCollapsed] = useState(false);
  const [drawerOpen, setDrawerOpen] = useState(false);
  const [toasts, setToasts] = useState<ToastItem[]>([]);
  const [copiedPrompt, setCopiedPrompt] = useState(false);

  const toastIdRef = useRef(1);
  const runSeqRef = useRef(0);
  const selectedRunId = useRef('');
  const lastEvidenceCase = useRef<string | null>(null);
  const envUrl = run?.cases ? safeHttpUrl(run.url) : '';

  useEffect(() => {
    const onResize = () => setRowCapacity(pipelineCapacity());
    window.addEventListener('resize', onResize);
    return () => window.removeEventListener('resize', onResize);
  }, []);

  useEffect(() => {
    window.caseSnapLive = true;
    applyTheme(themePref);
    const mq = window.matchMedia?.('(prefers-color-scheme: dark)');
    const onChange = () => {
      if (themePref === 'system') applyTheme('system');
    };
    mq?.addEventListener?.('change', onChange);
    return () => mq?.removeEventListener?.('change', onChange);
  }, [themePref]);

  const pushToast = useCallback((message: string, opts?: { isError?: boolean; downloadUrl?: string }) => {
    const id = toastIdRef.current++;
    setToasts((prev) => [...prev, { id, message, isError: opts?.isError, downloadUrl: opts?.downloadUrl }]);
    window.setTimeout(() => {
      setToasts((prev) => prev.filter((t) => t.id !== id));
    }, 5000);
  }, []);

  useEffect(() => {
    if (profilesOpen) return;
    setAccountLabel('Choose account');
    if (!run?.project || !envUrl) return;
    let alive = true;
    api.getProfiles(run.project, envUrl).then((data) => {
      if (!alive) return;
      const active = data.profiles.find((p) => p.id === data.activeId);
      setAccountLabel(active?.name || 'Choose account');
    }).catch(() => {
      if (alive) setAccountLabel('Choose account');
    });
    return () => { alive = false; };
  }, [run?.project, envUrl, profilesOpen]);

  const loadFullRun = useCallback(
    async (runId: string) => {
      if (selectedRunId.current !== runId) return;
      const seq = ++runSeqRef.current;
      const full = await api.getPipeline(runId);
      if (seq !== runSeqRef.current) return;
      setRun(full);
      setAuthError('');
    },
    []
  );

  useEffect(() => {
    let alive = true;
    let timer: number;
    const poll = async () => {
      try {
        const list = await api.listRuns();
        if (!alive) return;
        setRuns(list);
        if (run) {
          const current = list.find((r) => r.id === run.id);
          if (current && (!run.cases || ACTIVE_RUN_STATUSES.has(statusKey(run.status)) || current.updatedAt !== run.updatedAt)) {
            await loadFullRun(run.id);
          }
          return;
        }
        setAuthError('');
        if (!list.length) return;
        const url = new URL(location.href);
        const m = url.pathname.match(/^\/runs\/([^/]+)(?:\/([^/]+))?(?:\/(pipeline|evidence))?/);
        const runIdFromPath = m?.[2];
        const ticketFromPath = m?.[1] ? decodeURIComponent(m[1]) : null;
        const selected =
          (runIdFromPath && list.find((r) => r.id === runIdFromPath)) ||
          (ticketFromPath && list.find((r) => r.ticket === ticketFromPath)) ||
          list[0];

        setProject(selected.project);
        selectedRunId.current = selected.id;
        await loadFullRun(selected.id);
        if (!alive) return;

        const caseParam = url.searchParams.get('case');
        if (m?.[3] === 'evidence' || caseParam) {
          setTab('evidence');
          if (caseParam) {
            setDetailCaseId(caseParam);
            setEvidenceFilter('all');
            setEvidenceAutoOpened(true);
          }
        }
      } catch (err) {
        if (!alive) return;
        if (!run || (err instanceof ApiError && err.status === 401)) {
          setAuthError(err instanceof Error ? err.message : 'Could not connect to CaseSnap.');
        }
      } finally {
        if (alive) {
          setLoading(false);
          timer = window.setTimeout(poll, 3000);
        }
      }
    };
    if (run) timer = window.setTimeout(poll, 3000);
    else void poll();
    return () => {
      alive = false;
      window.clearTimeout(timer);
    };
  }, [run, loadFullRun]);

  // Auto-open first failure/blocked case once when switching to Evidence view.
  useEffect(() => {
    if (tab !== 'evidence' || evidenceAutoOpened || !run) return;
    const all = run.cases || [];
    const issue = all.find((c) => statusKey(c.status) === 'failed') || all.find((c) => statusKey(c.status) === 'blocked');
    const media = all.find((c) => artifactsOf(c, run.id).length);
    const first = issue || media || all[0];
    setEvidenceFilter(all.length <= 8 ? 'all' : issue ? 'issues' : media ? 'media' : 'all');
    if (first) {
      setDetailCaseId(first.caseId);
      setAutoReproduce(false);
      setEvidenceAutoOpened(true);
    }
  }, [tab, evidenceAutoOpened, run]);

  // Escape closes dialogs and detail panels cleanly.
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.key !== 'Escape') return;
      if (profilesOpen) {
        setProfilesOpen(false);
        return;
      }
      if (settingsOpen) {
        setSettingsOpen(false);
        return;
      }
      if (detailCaseId && !coverageOpen && !document.querySelector('dialog[open]')) {
        setDetailCaseId(null);
      }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [profilesOpen, settingsOpen, detailCaseId, coverageOpen]);

  const projects = useMemo(() => [...new Set(runs.map((r) => r.project).filter(Boolean))], [runs]);
  const tickets = useMemo(() => {
    const byTicket = new Map<string, RunSummary>();
    for (const r of runs) {
      if (project && r.project !== project) continue;
      const prev = byTicket.get(r.ticket);
      if (!prev || String(r.updatedAt || '') > String(prev.updatedAt || '')) {
        byTicket.set(r.ticket, r);
      }
    }
    return [...byTicket.values()];
  }, [runs, project]);

  const cases = run?.cases || [];
  const scopeKey = `${run?.id || ''}:${tab}`;
  const showAll = tab === 'evidence' || cases.length <= rowCapacity;
  const isExpanded = (type: 'browser' | 'unit') => Boolean(query.trim()) || (groupState[scopeKey]?.[type] ??
    (showAll || cases.some((c) => statusKey(c.type) === type && statusKey(c.status) !== 'passed')));
  const expandedGroups = { browser: isExpanded('browser'), unit: isExpanded('unit') };

  const toggleGroup = (type: 'browser' | 'unit') => {
    setGroupState((prev) => {
      return { ...prev, [scopeKey]: { ...prev[scopeKey], [type]: !expandedGroups[type] } };
    });
  };

  const setAllGroups = (expanded: boolean) => {
    setGroupState((prev) => ({ ...prev, [scopeKey]: { browser: expanded, unit: expanded } }));
  };

  const toggleCheck = (caseId: string, checked: boolean) => {
    setCheckedIds((prev) => {
      const next = new Set(prev);
      if (checked) next.add(caseId);
      else next.delete(caseId);
      return next;
    });
  };

  const selectRun = async (next: RunSummary) => {
    setDrawerOpen(false);
    if (next.id === run?.id) return;
    setDetailCaseId(null);
    setCoverageOpen(false);
    setCheckedIds(new Set());
    setQuery('');
    setEvidenceAutoOpened(false);
    lastEvidenceCase.current = null;
    selectedRunId.current = next.id;
    setRun(next);
    try {
      await loadFullRun(next.id);
    } catch (err) {
      if (selectedRunId.current === next.id) {
        pushToast(err instanceof Error ? err.message : 'Could not load ticket.', { isError: true });
      }
    }
  };

  const handleProjectChange = async (nextProject: string) => {
    setProject(nextProject);
    const first = runs.find((r) => r.project === nextProject);
    if (first) await selectRun(first);
  };

  const handleThemeChange = (pref: ThemePref) => {
    setThemePref(pref);
    saveThemePref(pref);
    applyTheme(pref);
  };

  const handleCoveragePrefChange = async (pref: CoveragePreference) => {
    if (!run) return;
    await api.setCoveragePreference(run.id, pref);
    await loadFullRun(run.id);
    if (pref === 'skip' && selectedRunId.current === run.id) setCoverageOpen(false);
  };

  const doneCount = cases.filter((c) => DONE_CASE_STATUSES.has(statusKey(c.status))).length;
  const evCount = run ? cases.filter((c) => artifactsOf(c, run.id).length > 0).length : 0;
  const selectedCase = detailCaseId ? cases.find((c) => c.caseId === detailCaseId) || null : null;

  return (
    <div className={`app-shell${sidebarCollapsed ? ' is-collapsed' : ''}${drawerOpen ? ' is-drawer-open' : ''}`} id="app-shell">
      <div className="sidebar-backdrop" onClick={() => setDrawerOpen(false)} />

      <aside className="sidebar" aria-label="Workspace navigation">
        <div className="sidebar-head">
          <a href="/" className="brand" aria-label="CaseSnap home">
            <img className="brand-mark" src="/app-icon.png" data-testid="brand-logo" width="26" height="26" alt="" />
            <span className="rail-hide">casesnap</span>
            <span className="brand-edition rail-hide">MCP</span>
          </a>
        </div>

        {projects.length > 0 && <div className="sidebar-section rail-hide">
          <label className="sr-only" htmlFor="project-select">
            Project
          </label>
          <div className="select-wrap">
            <select
              id="project-select"
              data-testid="project"
              className="project-select"
              aria-label="Project"
              value={project}
              onChange={(e) => void handleProjectChange(e.target.value)}
            >
              {projects.map((p) => (
                <option key={p} value={p}>
                  {p}
                </option>
              ))}
            </select>
            <span className="select-chevron" aria-hidden="true">
              <ChevronDown size={15} />
            </span>
          </div>
        </div>}

        <nav className="sidebar-runs" id="sidebar-runs" aria-label="Tickets">
          {tickets.map((latest) => {
            const selected = run && latest.ticket === run.ticket && latest.project === run.project;
            const t = selected ? run : latest;
            const verdict = verdictOf(t);
            return (
              <button
                key={t.id}
                type="button"
                className={`live-ticket${selected ? ' is-selected' : ''}`}
                title={latest.id === t.id ? `${t.ticket} · ${shortTitle(t) || verdict}` : `Open latest run · ${latest.id}`}
                aria-label={`${t.ticket} ${shortTitle(t)}, ${verdict}`}
                aria-current={selected ? 'page' : 'false'}
                onClick={() => void selectRun(latest)}
              >
                <span className="live-ticket-top">
                  <TicketIcon verdict={verdict} />
                  <span className="live-ticket-id mono rail-hide">{t.ticket}</span>
                  <span className="live-ticket-status rail-hide">{verdict}</span>
                </span>
                {shortTitle(t) && <span className="live-ticket-title rail-hide">{shortTitle(t)}</span>}
              </button>
            );
          })}
        </nav>

        <div className="sidebar-foot">
          <button
            type="button"
            className="foot-settings-btn"
            data-testid="settings"
            title="Settings"
            aria-label="Settings"
            onClick={() => setSettingsOpen(true)}
          >
            <Settings size={16} />
            <span className="rail-hide">Settings</span>
          </button>
        </div>
      </aside>

      <div className="workspace">
        <header className="topbar">
          <div className="topbar-left">
            <button
              type="button"
              className="icon-btn"
              data-testid="sidebar-toggle"
              aria-label="Toggle sidebar"
              aria-expanded={window.matchMedia('(max-width: 780px)').matches ? drawerOpen : !sidebarCollapsed}
              title="Toggle sidebar"
              onClick={() => {
                if (window.matchMedia?.('(max-width: 780px)').matches) setDrawerOpen((v) => !v);
                else setSidebarCollapsed((v) => !v);
              }}
            >
              <PanelLeft size={17} />
            </button>
            {run && (
              <div className="breadcrumb">
                <span className="live-crumb-ticket mono">{run.ticket}</span>
                {shortTitle(run) && <>
                  <span className="live-crumb-sep" aria-hidden="true">/</span>
                  <span className="live-crumb-title">{shortTitle(run)}</span>
                </>}
                <span className={`run-status is-${statusKey(verdictOf(run))}`}>{verdictOf(run)}</span>
              </div>
            )}
          </div>
        </header>

        {run && <div className="subbar">
          <nav className="tab-bar" role="tablist" aria-label="Run views">
            <button
              type="button"
              className={`tab-btn${tab === 'pipeline' ? ' is-active' : ''}`}
              data-testid="nav-pipeline"
              role="tab"
              aria-selected={tab === 'pipeline'}
              onClick={() => {
                if (tab === 'pipeline') return;
                lastEvidenceCase.current = detailCaseId;
                setTab('pipeline');
                setCoverageOpen(false);
                setDetailCaseId(null);
                setQuery('');
              }}
            >
              <GitBranch size={16} />
              <span>Pipeline</span>
              {run && (
                <span className="tab-count mono">
                  {doneCount}/{cases.length}
                </span>
              )}
            </button>
            <button
              type="button"
              className={`tab-btn${tab === 'evidence' ? ' is-active' : ''}`}
              data-testid="nav-evidence"
              role="tab"
              aria-selected={tab === 'evidence'}
              onClick={() => {
                if (tab === 'evidence') return;
                setCoverageOpen(false);
                setDetailCaseId(lastEvidenceCase.current);
                setAutoReproduce(false);
                setQuery('');
                setTab('evidence');
              }}
            >
              <ImageIcon size={16} />
              <span>Evidence</span>
              {run && <span className="tab-count mono">{evCount}</span>}
            </button>
          </nav>

          {envUrl && (
            <div className="env-meta">
              <Globe size={15} aria-hidden="true" />
              <a className="mono live-env-url" data-testid="env-url" href={envUrl} title={envUrl} target="_blank" rel="noopener noreferrer">
                {new URL(envUrl).host}
              </a>
              <button
                type="button"
                className="live-account"
                data-testid="profiles-open"
                title="Manage login profiles for this URL"
                onClick={() => setProfilesOpen(true)}
              >
                <User size={15} />
                <span>{accountLabel}</span>
              </button>
            </div>
          )}
        </div>}

        <div className="workspace-body">
          <div className="main-col">
            <main className="main-scroll" id="main-content" tabIndex={-1}>
              {authError ? (
                <div className="live-banner is-error" data-testid="pairing-banner" role="alert">
                  <strong>Could not connect to CaseSnap</strong>
                  <p>{authError}</p>
                  <button type="button" className="live-btn" onClick={() => window.location.reload()}>Retry</button>
                </div>
              ) : loading || (run && !run.cases) ? (
                <div className="live-empty-inline">Loading runs…</div>
              ) : !run ? (
                <div className="live-empty" data-testid="empty-state">
                  <img src="/casesnap.png" width="104" alt="CaseSnap MCP" />
                  <h2>Run your first ticket</h2>
                  {window.caseSnapDesktop?.isDesktop && <p>Connect your agent from the tray menu → Connect AI client.</p>}
                  <p>Send this prompt to your connected AI agent. Replace the ticket ID and URL with yours.</p>
                  <pre className="live-prompt mono" data-testid="sample-prompt">
                    {SAMPLE_PROMPT}
                  </pre>
                  <button
                    type="button"
                    className="live-btn live-btn-primary"
                    onClick={() => {
                      navigator.clipboard.writeText(SAMPLE_PROMPT).then(() => setCopiedPrompt(true))
                        .catch(() => pushToast('Could not copy the prompt. Select the text to copy it.', { isError: true }));
                    }}
                  >
                    <Copy size={13} aria-hidden="true" />
                    {copiedPrompt ? 'Copied' : 'Copy prompt'}
                  </button>
                </div>
              ) : tab === 'pipeline' ? (
                <PipelineView
                  key={run.id}
                  run={run}
                  query={query}
                  expandedGroups={expandedGroups}
                  selectedCaseId={selectedCase?.caseId || null}
                  checkedIds={checkedIds}
                  onQueryChange={setQuery}
                  onToggleGroup={toggleGroup}
                  onSetAllGroups={setAllGroups}
                  onSelectCase={(id, auto) => {
                    setCoverageOpen(false);
                    setDetailCaseId(id);
                    setAutoReproduce(auto);
                  }}
                  onToggleCheck={toggleCheck}
                  onOpenCoverage={() => {
                    setDetailCaseId(null);
                    setCoverageOpen(true);
                  }}
                />
              ) : (
                <EvidenceView
                  key={run.id}
                  run={run}
                  filter={evidenceFilter}
                  query={query}
                  expandedGroups={expandedGroups}
                  selectedCaseId={selectedCase?.caseId || null}
                  checkedIds={checkedIds}
                  onFilterChange={setEvidenceFilter}
                  onQueryChange={setQuery}
                  onToggleGroup={toggleGroup}
                  onSelectCase={(id, auto) => {
                    setCoverageOpen(false);
                    setDetailCaseId(id);
                    setAutoReproduce(auto);
                  }}
                  onToggleCheck={toggleCheck}
                  onEvidenceDeleted={async () => {
                    setCheckedIds(new Set());
                    await loadFullRun(run.id);
                  }}
                  onToast={pushToast}
                />
              )}
            </main>
          </div>

          {(coverageOpen && run?.coverage) && (
            <aside className="detail-panel" data-testid="detail-panel" aria-label="Coverage diff">
              <CoveragePanel run={run} onClose={() => setCoverageOpen(false)} />
            </aside>
          )}

          {!coverageOpen && selectedCase && run && (
            <aside className="detail-panel" data-testid="detail-panel" aria-label="Case details">
              <DetailPanel
                run={run}
                testCase={selectedCase}
                autoReproduce={autoReproduce}
                onClose={() => setDetailCaseId(null)}
                onRefresh={() => void loadFullRun(run.id)}
              />
            </aside>
          )}
        </div>
      </div>

      {profilesOpen && run && (
        <ProfilesDialog
          projectId={run.project}
          url={run.url}
          onClose={() => setProfilesOpen(false)}
          onAccountChanged={(label) => setAccountLabel(label)}
        />
      )}

      {settingsOpen && (
        <SettingsDialog
          themePref={themePref}
          coveragePreference={run?.coveragePreference}
          project={run?.project}
          onThemeChange={handleThemeChange}
          onCoveragePreferenceChange={handleCoveragePrefChange}
          onClose={() => setSettingsOpen(false)}
        />
      )}

      <div className="toast-host" aria-live="polite" aria-atomic="true">
        {toasts.map((t) => (
          <div key={t.id} className={`live-toast${t.isError ? ' is-error' : ''}`} role={t.isError ? 'alert' : 'status'}>
            {t.message}{' '}
            {t.downloadUrl && (
              <a href={t.downloadUrl} download>
                Download
              </a>
            )}
          </div>
        ))}
      </div>
    </div>
  );
}
