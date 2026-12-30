import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { ChevronDown, GitBranch, Image as ImageIcon, PanelLeft, Settings, User } from 'lucide-react';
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
  }
}

const SAMPLE_PROMPT =
  'Use casesnap-mcp to test this ticket on http://localhost:5173, create the test cases, and collect evidence.';
const ACTIVE_RUN_STATUSES = new Set(['planning', 'queued', 'running', 'waitingforagent']);
const DONE_CASE_STATUSES = new Set(['passed', 'failed', 'blocked', 'cancelled']);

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
  const [groupState, setGroupState] = useState<Record<string, Record<'browser' | 'unit', boolean>>>({});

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
  const accountSeqRef = useRef(0);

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

  const syncAccount = useCallback(async (targetProject: string, targetUrl: string) => {
    const seq = ++accountSeqRef.current;
    if (!targetProject || !targetUrl) {
      setAccountLabel('Choose account');
      return;
    }
    try {
      const data = await api.getProfiles(targetProject, targetUrl);
      if (seq !== accountSeqRef.current) return;
      const active = data.profiles.find((p) => p.id === data.activeId);
      setAccountLabel(active?.name || 'Choose account');
    } catch {
      if (seq === accountSeqRef.current) setAccountLabel('Choose account');
    }
  }, []);

  const loadFullRun = useCallback(
    async (runId: string, refreshAccount = false) => {
      const full = await api.getPipeline(runId);
      setRun(full);
      setRuns((prev) => prev.map((r) => (r.id === full.id ? { ...r, ...full } : r)));
      if (refreshAccount) {
        await syncAccount(full.project, full.url);
      }
      return full;
    },
    [syncAccount]
  );

  useEffect(() => {
    let alive = true;
    (async () => {
      try {
        const list = await api.listRuns();
        if (!alive) return;
        setRuns(list);
        if (!list.length) {
          setLoading(false);
          return;
        }
        const url = new URL(location.href);
        const m = url.pathname.match(/^\/runs\/([^/]+)(?:\/([^/]+))?(?:\/(pipeline|evidence))?/);
        const runIdFromPath = m?.[2];
        const ticketFromPath = m?.[1] ? decodeURIComponent(m[1]) : null;
        const selected =
          (runIdFromPath && list.find((r) => r.id === runIdFromPath)) ||
          (ticketFromPath && list.find((r) => r.ticket === ticketFromPath)) ||
          list[0];

        setProject(selected.project);
        const full = await api.getPipeline(selected.id);
        if (!alive) return;
        setRun(full);
        await syncAccount(full.project, full.url);

        const caseParam = url.searchParams.get('case');
        if (m?.[3] === 'evidence' || caseParam) {
          setTab('evidence');
          if (caseParam) {
            setDetailCaseId(caseParam);
            setEvidenceAutoOpened(true);
          }
        }
      } catch (err) {
        if (!alive) return;
        const msg =
          err instanceof Error
            ? err.message
            : 'Run CaseSnap.Server pair to generate a one-time pairing link.';
        setAuthError(err instanceof ApiError && err.status === 401 ? msg : msg);
      } finally {
        if (alive) setLoading(false);
      }
    })();
    return () => {
      alive = false;
    };
  }, [syncAccount]);

  // Poll active runs automatically.
  useEffect(() => {
    if (!run || !ACTIVE_RUN_STATUSES.has(statusKey(run.status))) return;
    const timer = window.setTimeout(() => {
      void loadFullRun(run.id).catch((err) => {
        if (err instanceof ApiError && err.status === 401) {
          setAuthError(err.message);
        }
      });
    }, 2500);
    return () => window.clearTimeout(timer);
  }, [run, loadFullRun]);

  // Auto-open first failure/blocked case once when switching to Evidence view.
  useEffect(() => {
    if (tab !== 'evidence' || evidenceAutoOpened || !run) return;
    const all = run.cases || [];
    const first =
      all.find((c) => {
        const s = statusKey(c.status);
        return s === 'failed' || s === 'blocked';
      })?.caseId || all[0]?.caseId;
    if (first) {
      setDetailCaseId(first);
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

  const scopeKey = `${run?.id || ''}:${tab}`;
  const expandedGroups = groupState[scopeKey] || { browser: true, unit: true };

  const toggleGroup = (type: 'browser' | 'unit') => {
    setGroupState((prev) => {
      const cur = prev[scopeKey] || { browser: true, unit: true };
      return { ...prev, [scopeKey]: { ...cur, [type]: !cur[type] } };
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
    setEvidenceAutoOpened(false);
    setRun(next);
    await loadFullRun(next.id, true);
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
    try {
      await api.setCoveragePreference(run.id, pref);
      await loadFullRun(run.id);
    } catch (err) {
      pushToast(err instanceof Error ? err.message : 'Could not save coverage preference.', { isError: true });
    }
  };

  const cases = run?.cases || [];
  const doneCount = cases.filter((c) => DONE_CASE_STATUSES.has(statusKey(c.status))).length;
  const evCount = run ? cases.filter((c) => artifactsOf(c, run.id).length > 0).length : 0;
  const selectedCase = detailCaseId ? cases.find((c) => c.caseId === detailCaseId) || null : null;
  const envUrl = safeHttpUrl(run?.url);

  return (
    <div className={`app-shell${sidebarCollapsed ? ' is-collapsed' : ''}${drawerOpen ? ' is-drawer-open' : ''}`} id="app-shell">
      <div className="sidebar-backdrop" onClick={() => setDrawerOpen(false)} />

      <aside className="sidebar" aria-label="Workspace navigation">
        <div className="sidebar-head">
          <a href="/" className="brand" aria-label="CaseSnap home">
            <span className="brand-mark">
              <svg data-testid="brand-logo" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.9">
                <path d="M4 8V4H8M16 4H20V8M4 16V20H8M16 20H20V16" />
                <circle cx="12" cy="12" r="2.4" fill="currentColor" stroke="none" />
              </svg>
            </span>
            <span className="rail-hide">CaseSnap</span>
          </a>
        </div>

        <div className="sidebar-section rail-hide">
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
              <ChevronDown size={13} />
            </span>
          </div>
        </div>

        <nav className="sidebar-runs" id="sidebar-runs" aria-label="Tickets">
          {tickets.map((t) => {
            const verdict = t.verdict && t.verdict !== 'Pending' ? t.verdict : t.status || 'Pending';
            const selected = t.id === run?.id;
            return (
              <button
                key={t.id}
                type="button"
                className={`live-ticket${selected ? ' is-selected' : ''}`}
                aria-current={selected ? 'page' : 'false'}
                onClick={() => void selectRun(t)}
              >
                <span className="live-ticket-top">
                  <span className="live-ticket-id mono">{t.ticket}</span>
                  <span className={`live-ticket-status rail-hide is-${statusKey(verdict)}`}>{verdict}</span>
                </span>
                <span className="live-ticket-title rail-hide">{t.title}</span>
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
            <Settings size={14} />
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
              aria-expanded={!sidebarCollapsed}
              title="Toggle sidebar"
              onClick={() => {
                if (window.matchMedia?.('(max-width: 780px)').matches) setDrawerOpen((v) => !v);
                else setSidebarCollapsed((v) => !v);
              }}
            >
              <PanelLeft size={15} />
            </button>
            <span className="topbar-divider" aria-hidden="true" />
            {run && (
              <div className="breadcrumb">
                <span className="live-crumb-ticket mono">{run.ticket}</span>
                <span className="live-crumb-sep" aria-hidden="true">
                  /
                </span>
                <span className="live-crumb-title">{run.title}</span>
              </div>
            )}
          </div>
        </header>

        <div className="subbar">
          <nav className="tab-bar" role="tablist" aria-label="Run views">
            <button
              type="button"
              className={`tab-btn${tab === 'pipeline' ? ' is-active' : ''}`}
              data-testid="nav-pipeline"
              role="tab"
              aria-selected={tab === 'pipeline'}
              onClick={() => {
                setTab('pipeline');
                setCoverageOpen(false);
                setDetailCaseId(null);
              }}
            >
              <GitBranch size={14} />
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
                setDetailCaseId(null);
                setEvidenceAutoOpened(false);
                setTab('evidence');
              }}
            >
              <ImageIcon size={14} />
              <span>Evidence</span>
              {run && <span className="tab-count mono">{evCount}</span>}
            </button>
          </nav>

          {run && (
            <div className="env-meta">
              {envUrl && (
                <a className="mono live-env-url" data-testid="env-url" href={envUrl} target="_blank" rel="noopener noreferrer">
                  {envUrl.replace(/\/$/, '')}
                </a>
              )}
              <button
                type="button"
                className="live-account"
                data-testid="profiles-open"
                title="Manage login profiles for this URL"
                onClick={() => setProfilesOpen(true)}
              >
                <User size={12} />
                <span>{accountLabel}</span>
              </button>
            </div>
          )}
        </div>

        <div className="workspace-body">
          <div className="main-col">
            <main className="main-scroll" id="main-content" tabIndex={-1}>
              {authError ? (
                <div className="live-banner is-error" data-testid="pairing-banner" role="alert">
                  <strong>Browser session is not paired.</strong>
                  <p>{authError}</p>
                  <code className="mono">CaseSnap.Server pair</code>
                </div>
              ) : loading ? (
                <div className="live-empty-inline">Loading runs…</div>
              ) : !run ? (
                <div className="live-empty" data-testid="empty-state">
                  <h2>No test runs yet</h2>
                  <p>Ask your AI agent to run a ticket through CaseSnap MCP.</p>
                  <pre className="live-prompt mono" data-testid="sample-prompt">
                    {SAMPLE_PROMPT}
                  </pre>
                  <button
                    type="button"
                    className="live-btn"
                    onClick={() => {
                      navigator.clipboard?.writeText(SAMPLE_PROMPT).then(() => setCopiedPrompt(true));
                    }}
                  >
                    {copiedPrompt ? 'Copied' : 'Copy prompt'}
                  </button>
                </div>
              ) : tab === 'pipeline' ? (
                <PipelineView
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
          hasActiveRun={Boolean(run)}
          onThemeChange={handleThemeChange}
          onCoveragePreferenceChange={(pref) => void handleCoveragePrefChange(pref)}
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
