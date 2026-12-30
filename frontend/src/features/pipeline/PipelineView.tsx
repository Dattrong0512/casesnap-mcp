import { useState } from 'react';
import { Search, X } from 'lucide-react';
import { pct, statusKey } from '../../lib/format';
import type { PipelineStep, RunSummary, TestCaseRecord } from '../../lib/types';
import { CaseGroup, order, phase, StatusIcon } from './CaseGroup';

export function filterCasesByQuery(cases: TestCaseRecord[], query: string): TestCaseRecord[] {
  const q = query.trim().toLowerCase();
  return !q ? cases : cases.filter(c => [c.caseId, c.title, c.name, c.status, ...c.acIds || []]
    .some(field => field?.toLowerCase().includes(q)));
}

export function groupCases(cases: TestCaseRecord[]) {
  const rank = (c: TestCaseRecord) => order.indexOf(phase(c.status));
  const sorted = [...cases].sort((a, b) => rank(a) - rank(b));
  return (['browser', 'unit'] as const)
    .map(type => ({ type, cases: sorted.filter(c => statusKey(c.type) === type) }))
    .filter(group => group.cases.length)
    .sort((a, b) => rank(a.cases[0]) - rank(b.cases[0]));
}

function StageRail({ steps }: { steps: PipelineStep[] }) {
  const [open, setOpen] = useState('');
  const tests = steps.filter(s => s.key === 'unit' || s.key === 'browser');
  const stages = steps.flatMap(s => {
    if (s.key === 'evidence' || (s.key === 'context' && s.summary === 'Awaiting context')) return [];
    if (!tests.includes(s)) return [{ ...s, label: s.key === 'context' ? 'Context' : s.key === 'plan' ? 'Plan' : s.label }];
    if (s !== tests[0]) return [];
    return [{
      key: 'tests',
      label: 'Tests',
      status: order.find(key => tests.some(t => phase(t.status) === key)) || 'pending',
      summary: tests.map(t => `${t.key === 'browser' ? 'Playwright' : 'Unit'} ${t.summary}`).join(' · '),
    }];
  });
  const active = stages.find(s => s.key === open);
  if (!stages.length) return null;
  return (
    <>
      <div className="stage-rail" data-testid="stage-rail" role="group" aria-label="Pipeline stages">
        {stages.map(s => (
          <button type="button" key={s.key} aria-expanded={open === s.key} onClick={() => setOpen(open === s.key ? '' : s.key)}>
            <StatusIcon status={phase(s.status)} />{s.label}
          </button>
        ))}
      </div>
      {active && (
        <div className="stage-info">
          <strong>{active.label}</strong> {active.summary}
          <button type="button" className="icon-btn" aria-label="Close stage" onClick={() => setOpen('')}><X size={14} /></button>
        </div>
      )}
    </>
  );
}

export interface PipelineViewProps {
  run: RunSummary;
  query: string;
  expandedGroups: Record<'browser' | 'unit', boolean>;
  selectedCaseId: string | null;
  checkedIds: Set<string>;
  onQueryChange: (q: string) => void;
  onToggleGroup: (type: 'browser' | 'unit') => void;
  onSetAllGroups: (expanded: boolean) => void;
  onSelectCase: (caseId: string, autoReproduce: boolean) => void;
  onToggleCheck: (caseId: string, checked: boolean) => void;
  onOpenCoverage: () => void;
}

export function PipelineView({
  run, query, expandedGroups, selectedCaseId, checkedIds, onQueryChange, onToggleGroup,
  onSetAllGroups, onSelectCase, onToggleCheck, onOpenCoverage,
}: PipelineViewProps) {
  const [filter, setFilter] = useState('all');
  const [folded, setFolded] = useState({ browser: false, unit: false });
  const all = run.cases || [];
  const counts = order.map(key => ({ key, count: all.filter(c => phase(c.status) === key).length }))
    .filter(item => item.count);
  const active = counts.some(item => item.key === filter) ? filter : 'all';
  const filtered = active !== 'all';
  const matches = filtered ? all.filter(c => phase(c.status) === active) : all;
  const groups = groupCases(filterCasesByQuery(matches, query));
  const done = all.filter(c => ['passed', 'failed', 'blocked'].includes(phase(c.status))).length;
  const lines = run.coveragePreference !== 'skip' && run.coverage?.lines;
  const { progress } = run;

  function setAll(expand: boolean) {
    if (filtered) setFolded({ browser: !expand, unit: !expand });
    else onSetAllGroups(expand);
  }

  return (
    <div className="result-view">
      {run.evidenceIncomplete && (
        <div className="live-banner is-warn" data-testid="evidence-incomplete-banner" role="status">
          Evidence incomplete. Some files were deleted. Original test cases and verdict are preserved.
        </div>
      )}
      <div className="run-summary">
        <strong className="mono">{done}/{all.length} completed</strong>
        {[...counts].reverse().map(({ key, count }) => (
          <span key={key}><StatusIcon status={key} />{count} {key}</span>
        ))}
        {lines && lines.total > 0 && (
          <button type="button" className="coverage-link mono" data-testid="coverage" onClick={onOpenCoverage}>
            {pct(lines.covered, lines.total)}% coverage
          </button>
        )}
        {progress && progress.acTotal > 0 && (
          <span className="case-time mono">{progress.acPassed}/{progress.acTotal} AC verified</span>
        )}
      </div>
      <div className="run-progress" data-testid="run-progress" role="progressbar" aria-label="Completed cases"
        aria-valuemax={all.length || 1} aria-valuenow={done}>
        {[...counts].reverse().map(({ key, count }) => (
          <span key={key} className={`result-${key}`} style={{ flexGrow: count }} />
        ))}
      </div>
      {run.steps && <StageRail steps={run.steps} />}

      <div className="result-toolbar">
        <div className="result-filters" role="group" aria-label="Case status">
          {[{ key: 'all', count: all.length }, ...counts].map(({ key, count }) => (
            <button key={key} type="button" data-testid={`filter-${key}`} aria-pressed={key === active}
              onClick={() => { setFilter(key); setFolded({ browser: false, unit: false }); }}>
              {key !== 'all' && key !== 'passed' && <i className={`result-${key}`} />}
              {key[0].toUpperCase() + key.slice(1)} <span className="mono">{count}</span>
            </button>
          ))}
        </div>
        <div className="result-tools">
          <button type="button" data-testid="expand-all" onClick={() => setAll(true)}>Expand all</button>
          <button type="button" data-testid="collapse-all" onClick={() => setAll(false)}>Collapse all</button>
          <label className="result-search">
            <Search size={13} />
            <input id="case-search" className="live-search" type="search" value={query} placeholder="Filter cases…"
              aria-label="Filter cases" onChange={(e) => onQueryChange(e.target.value)} />
          </label>
        </div>
      </div>

      {groups.length === 0 ? (
        <div className="live-empty-inline">{all.length ? 'No matching test cases.' : 'Waiting for the test plan.'}</div>
      ) : groups.map((g) => (
        <CaseGroup
          key={g.type}
          type={g.type}
          cases={g.cases}
          runId={run.id}
          expanded={filtered ? !folded[g.type] || !!query.trim() : expandedGroups[g.type]}
          selectedCaseId={selectedCaseId}
          checkedIds={checkedIds}
          onToggleGroup={filtered ? type => setFolded({ ...folded, [type]: !folded[type] }) : onToggleGroup}
          onSelectCase={onSelectCase}
          onToggleCheck={onToggleCheck}
        />
      ))}
    </div>
  );
}
