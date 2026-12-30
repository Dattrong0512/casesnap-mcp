import { ChevronDown, ChevronRight } from 'lucide-react';
import { statusKey } from '../../lib/format';
import { artifactsOf } from '../../lib/api';
import type { TestCaseRecord } from '../../lib/types';

function statusGlyph(s: string): string {
  if (s === 'passed') return '✓';
  if (s === 'failed') return '×';
  if (s === 'blocked') return '△';
  if (s === 'running') return '●';
  return '○';
}

export interface CaseGroupProps {
  type: 'browser' | 'unit';
  cases: TestCaseRecord[];
  runId: string;
  expanded: boolean;
  selectedCaseId: string | null;
  checkedIds: Set<string>;
  onToggleGroup: (type: 'browser' | 'unit') => void;
  onSelectCase: (caseId: string, autoReproduce: boolean) => void;
  onToggleCheck: (caseId: string, checked: boolean) => void;
}

export function CaseGroup({
  type,
  cases,
  runId,
  expanded,
  selectedCaseId,
  checkedIds,
  onToggleGroup,
  onSelectCase,
  onToggleCheck,
}: CaseGroupProps) {
  const label = type === 'browser' ? 'Playwright Tests' : 'Unit Tests';
  const failed = cases.filter((c) => statusKey(c.status) === 'failed').length;
  const blocked = cases.filter((c) => statusKey(c.status) === 'blocked').length;
  const passed = cases.filter((c) => statusKey(c.status) === 'passed').length;

  return (
    <section
      className="live-group"
      data-testid={`group-${type}`}
      aria-expanded={expanded ? 'true' : 'false'}
    >
      <button
        type="button"
        className="live-group-head"
        aria-expanded={expanded ? 'true' : 'false'}
        onClick={() => onToggleGroup(type)}
      >
        <span className="live-group-chev" aria-hidden="true">
          {expanded ? <ChevronDown size={14} /> : <ChevronRight size={14} />}
        </span>
        <strong className="live-group-title">{label}</strong>
        <span className="live-group-count mono">
          {cases.length} {cases.length === 1 ? 'test' : 'tests'}
        </span>
        <span className="live-group-badges">
          {failed > 0 && <span className="live-badge is-failed">{failed} failed</span>}
          {blocked > 0 && <span className="live-badge is-blocked">{blocked} blocked</span>}
          {passed > 0 && <span className="live-badge is-passed">{passed} passed</span>}
        </span>
      </button>

      {expanded && (
        <div className="live-group-rows">
          {cases.map((c) => {
            const id = c.caseId;
            const sk = statusKey(c.status);
            const kinds = [...new Set(artifactsOf(c, runId).map((a) => String(a.kind || '').toLowerCase()).filter(Boolean))];
            const canRepro = type === 'browser' && (sk === 'failed' || sk === 'blocked');
            return (
              <article
                key={id}
                className={`live-row is-${sk}${selectedCaseId === id ? ' is-selected' : ''}`}
                data-testid={`case-${id}`}
                tabIndex={0}
                onClick={(e) => {
                  if ((e.target as HTMLElement).closest('button, input, label, a')) return;
                  onSelectCase(id, false);
                }}
                onKeyDown={(e) => {
                  if (e.key === 'Enter' || e.key === ' ') {
                    if ((e.target as HTMLElement).closest('button, input')) return;
                    e.preventDefault();
                    onSelectCase(id, false);
                  }
                }}
              >
                <input
                  type="checkbox"
                  className="live-check"
                  aria-label={`Select ${id}`}
                  checked={checkedIds.has(id)}
                  onChange={(e) => onToggleCheck(id, e.target.checked)}
                />
                <span className="live-status" aria-hidden="true">
                  {statusGlyph(sk)}
                </span>
                <span className="live-case-id mono">{id}</span>
                <span className="live-row-title">{c.title || c.name || id}</span>
                {kinds.length > 0 && (
                  <span className="live-artifacts mono">
                    {kinds.map((k) => (
                      <span key={k} className="live-art-pill">
                        {k}
                      </span>
                    ))}
                  </span>
                )}
                {canRepro && (
                  <button
                    type="button"
                    className="live-repro"
                    data-testid="reproduce"
                    onClick={(e) => {
                      e.stopPropagation();
                      onSelectCase(id, true);
                    }}
                  >
                    Reproduce
                  </button>
                )}
              </article>
            );
          })}
        </div>
      )}
    </section>
  );
}
