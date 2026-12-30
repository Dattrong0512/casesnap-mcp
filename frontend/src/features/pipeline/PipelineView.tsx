import { statusKey } from '../../lib/format';
import { pct } from '../../lib/format';
import type { RunSummary, TestCaseRecord } from '../../lib/types';
import { CaseGroup } from './CaseGroup';

const DONE_STATUSES = new Set(['passed', 'failed', 'blocked', 'cancelled']);

export function filterCasesByQuery(cases: TestCaseRecord[], query: string): TestCaseRecord[] {
  const q = query.trim().toLowerCase();
  if (!q) return cases;
  return cases.filter(
    (c) =>
      c.caseId.toLowerCase().includes(q) ||
      String(c.title || c.name || '').toLowerCase().includes(q) ||
      String(c.status || '').toLowerCase().includes(q)
  );
}

export function groupCases(cases: TestCaseRecord[]): { type: 'browser' | 'unit'; cases: TestCaseRecord[] }[] {
  const browser = cases.filter((c) => statusKey(c.type) === 'browser');
  const unit = cases.filter((c) => statusKey(c.type) !== 'browser');
  const out: { type: 'browser' | 'unit'; cases: TestCaseRecord[] }[] = [];
  if (browser.length) out.push({ type: 'browser', cases: browser });
  if (unit.length) out.push({ type: 'unit', cases: unit });
  return out;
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
  run,
  query,
  expandedGroups,
  selectedCaseId,
  checkedIds,
  onQueryChange,
  onToggleGroup,
  onSetAllGroups,
  onSelectCase,
  onToggleCheck,
  onOpenCoverage,
}: PipelineViewProps) {
  const all = run.cases || [];
  const done = all.filter((c) => DONE_STATUSES.has(statusKey(c.status))).length;
  const passed = all.filter((c) => statusKey(c.status) === 'passed').length;
  const failed = all.filter((c) => statusKey(c.status) === 'failed').length;
  const blocked = all.filter((c) => statusKey(c.status) === 'blocked').length;
  const groups = groupCases(filterCasesByQuery(all, query));
  const cov = run.coverage && run.coveragePreference !== 'skip' ? run.coverage : null;
  const covPct = cov?.lines ? pct(cov.lines.covered, cov.lines.total) : null;

  return (
    <>
      {run.evidenceIncomplete && (
        <div className="live-banner is-warn" data-testid="evidence-incomplete-banner" role="status">
          Evidence incomplete. Some files were deleted. Original test cases and verdict are preserved.
        </div>
      )}
      <div className="live-summary">
        <strong className="live-summary-main">
          {done}/{all.length} completed
        </strong>
        <span className="live-summary-stat passed">✓ {passed} passed</span>
        {failed > 0 && <span className="live-summary-stat failed">× {failed} failed</span>}
        {blocked > 0 && <span className="live-summary-stat blocked">△ {blocked} blocked</span>}
        {covPct !== null && (
          <span className="live-summary-cov">
            <button type="button" className="cov-summary-btn" data-testid="coverage" onClick={onOpenCoverage}>
              {covPct}% coverage
            </button>
          </span>
        )}
      </div>

      <div className="live-toolbar">
        <div className="live-toolbar-group">
          <button type="button" className="live-btn" data-testid="expand-all" onClick={() => onSetAllGroups(true)}>
            Expand all
          </button>
          <button type="button" className="live-btn" data-testid="collapse-all" onClick={() => onSetAllGroups(false)}>
            Collapse all
          </button>
        </div>
        <input
          id="case-search"
          className="live-search"
          type="search"
          value={query}
          placeholder="Filter cases…"
          aria-label="Filter cases"
          onChange={(e) => onQueryChange(e.target.value)}
        />
      </div>

      <div className="live-groups">
        {groups.length === 0 ? (
          <div className="live-empty-inline">No matching test cases.</div>
        ) : (
          groups.map((g) => (
            <CaseGroup
              key={g.type}
              type={g.type}
              cases={g.cases}
              runId={run.id}
              expanded={expandedGroups[g.type]}
              selectedCaseId={selectedCaseId}
              checkedIds={checkedIds}
              onToggleGroup={onToggleGroup}
              onSelectCase={onSelectCase}
              onToggleCheck={onToggleCheck}
            />
          ))
        )}
      </div>
    </>
  );
}
