import {
  AppWindow, ChartNoAxesCombined, ChevronDown, ChevronRight, Circle, CircleCheck, CircleDashed,
  CircleX, FileText, FlaskConical, Image, Play, TriangleAlert, Video,
} from 'lucide-react';
import { formatDuration, statusKey } from '../../lib/format';
import { artifactsOf } from '../../lib/api';
import type { TestCaseRecord } from '../../lib/types';
import './results.css';

export const order = ['failed', 'blocked', 'running', 'pending', 'passed'];

export function phase(status?: string) {
  const key = statusKey(status);
  if (key === 'cancelled') return 'blocked';
  if (key === 'queued') return 'running';
  return order.includes(key) ? key : 'pending';
}

export function StatusIcon({ status }: { status: string }) {
  const Icon = status === 'passed' ? CircleCheck : status === 'failed' ? CircleX :
    status === 'blocked' ? TriangleAlert : status === 'running' ? CircleDashed : Circle;
  return <Icon className={`result-${status}`} size={13} role="img" aria-label={status} />;
}

function duration(c: TestCaseRecord) {
  return c.attempts?.at(-1)?.durationMs ?? c.durationMs ?? 0;
}

export interface CaseGroupProps {
  type: 'browser' | 'unit';
  cases: TestCaseRecord[];
  runId: string;
  expanded: boolean;
  evidence?: boolean;
  selectedCaseId: string | null;
  checkedIds: Set<string>;
  onToggleGroup: (type: 'browser' | 'unit') => void;
  onSelectCase: (caseId: string, autoReproduce: boolean) => void;
  onToggleCheck: (caseId: string, checked: boolean) => void;
}

export function CaseGroup({
  type, cases, runId, expanded, evidence, selectedCaseId, checkedIds,
  onToggleGroup, onSelectCase, onToggleCheck,
}: CaseGroupProps) {
  const BrowserOrUnit = type === 'browser' ? AppWindow : FlaskConical;
  const Chevron = expanded ? ChevronDown : ChevronRight;
  const elapsed = cases.reduce((ms, c) => ms + duration(c), 0);

  return (
    <section className="case-group" data-testid={`group-${type}`} aria-expanded={expanded}>
      <button type="button" className="case-heading" aria-expanded={expanded} onClick={() => onToggleGroup(type)}>
        <Chevron size={13} /><BrowserOrUnit size={14} />
        <strong>{type === 'browser' ? 'Playwright Tests' : 'Unit Tests'}</strong>
        <span>{cases.length} {cases.length === 1 ? 'test' : 'tests'}</span>
        {order.map((key) => {
          const count = cases.filter(c => phase(c.status) === key).length;
          return count > 0 && <span key={key} className={`result-${key}`}>{count} {key}</span>;
        })}
        <span className="case-time mono">{formatDuration(elapsed)}</span>
      </button>

      {expanded && cases.map((c) => {
        const id = c.caseId;
        const state = phase(c.status);
        const selected = selectedCaseId === id;
        const last = c.attempts?.at(-1);
        const reason = (state === 'failed' || state === 'blocked') &&
          (c.error || last?.summary || last?.actual || last?.failedStep);
        const media = evidence ? artifactsOf(c, runId) : [];
        const shot = media.find(a => a.kind?.toLowerCase() === 'screenshot' && a.contentUrl && !a.isSensitive);
        const kinds = [...new Set(media.map(a => a.kind?.toLowerCase()).filter(Boolean))];
        const title = c.title || c.name;
        return (
          <article key={id} className={`case-line is-${state}${selected ? ' is-selected' : ''}`} data-testid={`case-${id}`}>
            {evidence && (
              <input type="checkbox" aria-label={`Select ${id}`} checked={checkedIds.has(id)}
                onChange={(e) => onToggleCheck(id, e.target.checked)} />
            )}
            <button type="button" className="case-open" aria-current={selected} onClick={() => onSelectCase(id, false)}>
              {shot && <img className="case-thumb" loading="lazy" alt="" src={shot.contentUrl} />}
              <StatusIcon status={state} />
              <span className="case-id mono" title={id}>{id}</span>
              <span className="case-copy">
                <span className="case-title">
                  <span title={title}>{title}</span>
                  {!evidence && !!c.acIds?.length && <small className="mono" title={c.acIds.join(', ')}>{c.acIds.join(' · ')}</small>}
                </span>
                {reason && <span className="case-reason" title={reason}>{reason}</span>}
              </span>
              {kinds.map((kind) => {
                const Icon = kind === 'screenshot' ? Image : kind === 'video' ? Video :
                  kind === 'trace' ? ChartNoAxesCombined : FileText;
                return <span className="case-media" key={kind} title={kind}><Icon size={14} role="img" aria-label={kind} /></span>;
              })}
              <span className="case-time mono">{formatDuration(duration(c))}</span>
              {evidence && <ChevronRight className="case-more" size={13} />}
            </button>
            {!evidence && !selectedCaseId && type === 'browser' && state === 'failed' && (
              <button type="button" className="live-btn case-reproduce" data-testid="reproduce" onClick={() => onSelectCase(id, true)}>
                <Play size={12} /> Reproduce
              </button>
            )}
          </article>
        );
      })}
    </section>
  );
}
