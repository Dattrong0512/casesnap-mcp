import { Fragment, useEffect, useState, type ReactNode } from 'react';
import {
  AlertCircle,
  Check,
  CheckCircle2,
  ChevronDown,
  ChevronRight,
  CircleSlash,
  FileCode2,
  X,
} from 'lucide-react';
import { pct } from '../../lib/format';
import type { CoverageLine, CoverageMetric, RunSummary } from '../../lib/types';
import './CoveragePanel.css';

const TOKEN_RE =
  /(\/\/.*$|\/\*[\s\S]*?\*\/|"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'|`(?:\\.|[^`\\])*`|\b(?:export|import|from|default|function|return|if|else|const|let|var|class|interface|type|async|await|try|catch|finally|throw|new|switch|case|break|continue|for|while|do|in|of|typeof|instanceof|true|false|null|undefined|public|private|protected|readonly|static|void|enum|struct|def|elif|pass|namespace|using)\b|\b\d+(?:\.\d+)?\b|\b[A-Z][A-Za-z0-9_]*\b)/gm;

function highlightCode(text: string): ReactNode {
  if (!text) return ' ';
  const nodes: ReactNode[] = [];
  let last = 0;
  let key = 0;
  TOKEN_RE.lastIndex = 0;

  for (let m = TOKEN_RE.exec(text); m !== null; m = TOKEN_RE.exec(text)) {
    const start = m.index;
    const tok = m[0];
    if (start > last) nodes.push(text.slice(last, start));

    let cls = 'cov-tok-kw';
    if (tok.startsWith('//') || tok.startsWith('/*')) cls = 'cov-tok-comment';
    else if (tok[0] === '"' || tok[0] === "'" || tok[0] === '`') cls = 'cov-tok-str';
    else if (tok[0] >= '0' && tok[0] <= '9') cls = 'cov-tok-num';
    else if (tok[0] >= 'A' && tok[0] <= 'Z') cls = 'cov-tok-type';

    nodes.push(
      <span key={key++} className={cls}>
        {tok}
      </span>
    );
    last = start + tok.length;
  }

  if (last < text.length) nodes.push(text.slice(last));
  return nodes;
}

function splitPath(raw: string): { dir: string; name: string } {
  const idx = raw.lastIndexOf('/');
  return idx === -1 ? { dir: '', name: raw } : { dir: raw.slice(0, idx + 1), name: raw.slice(idx + 1) };
}

function formatScope(raw?: string): string {
  if (!raw) return '';
  if (raw === 'changed_lines') return 'Changed lines';
  return raw;
}

function splitHunks(diff: CoverageLine[] = []) {
  const hunks: CoverageLine[][] = [];
  let current: CoverageLine[] = [];
  let prevOld: number | null = null;
  let prevNew: number | null = null;

  for (const line of diff) {
    const oldNum = typeof line.oldLine === 'number' ? line.oldLine : null;
    const newNum = typeof line.newLine === 'number' ? line.newLine : null;
    const gap =
      (oldNum !== null && prevOld !== null && oldNum > prevOld + 1) ||
      (newNum !== null && prevNew !== null && newNum > prevNew + 1);
    if (current.length > 0 && gap) {
      hunks.push(current);
      current = [];
    }
    current.push(line);
    if (oldNum !== null) prevOld = oldNum;
    if (newNum !== null) prevNew = newNum;
  }
  if (current.length > 0) hunks.push(current);

  return hunks.map((lines) => {
    const oldStart = lines.find((l) => typeof l.oldLine === 'number')?.oldLine ?? 0;
    const newStart = lines.find((l) => typeof l.newLine === 'number')?.newLine ?? 0;
    const oldCount = lines.filter((l) => l.kind !== 'added').length;
    const newCount = lines.filter((l) => l.kind !== 'removed').length;
    return { header: `@@ -${oldStart},${oldCount} +${newStart},${newCount} @@`, lines };
  });
}

function MetricItem({ label, metric }: { label: string; metric: CoverageMetric }) {
  const hasTotal = typeof metric.total === 'number' && metric.total > 0;
  return (
    <span className="cov-metric">
      <span>{label}</span>
      {hasTotal ? (
        <>
          <strong className="mono">{pct(metric.covered, metric.total)}%</strong>
          <span className="cov-metric-count mono">
            {metric.covered}/{metric.total}
          </span>
        </>
      ) : (
        <span className="cov-metric-count mono">—</span>
      )}
    </span>
  );
}

interface TipState {
  lineKey: string;
  covered: boolean;
  testIds: string[];
  top: number;
  left: number;
}

export interface CoveragePanelProps {
  run: RunSummary;
  onClose: () => void;
}

export function CoveragePanel({ run, onClose }: CoveragePanelProps) {
  const data = run.coverage;
  const [collapsed, setCollapsed] = useState<Set<number>>(new Set());
  const [tip, setTip] = useState<TipState | null>(null);

  useEffect(() => {
    document.body.classList.add('cov-diff-open');
    return () => document.body.classList.remove('cov-diff-open');
  }, []);

  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key !== 'Escape') return;
      if (document.querySelector('dialog[open]')) return;
      if (tip) {
        e.preventDefault();
        e.stopPropagation();
        setTip(null);
      } else {
        onClose();
      }
    };
    window.addEventListener('keydown', onKeyDown, true);
    return () => window.removeEventListener('keydown', onKeyDown, true);
  }, [tip, onClose]);

  function showTip(el: HTMLElement, line: CoverageLine, lineKey: string) {
    if (line.covered !== true && line.covered !== false) return;
    const rect = el.getBoundingClientRect();
    const top = Math.max(8, rect.top - 36 < 8 ? rect.bottom + 6 : rect.top - 36);
    const maxLeft = Math.max(8, window.innerWidth - 280);
    const left = Math.min(Math.max(8, rect.left + 64), maxLeft);
    setTip({ lineKey, covered: line.covered, testIds: line.testIds || [], top, left });
  }

  function toggleFile(idx: number) {
    setTip(null);
    setCollapsed((prev) => {
      const next = new Set(prev);
      if (next.has(idx)) next.delete(idx);
      else next.add(idx);
      return next;
    });
  }

  const rev = data?.baseRevision && data?.revision ? `${data.baseRevision}..${data.revision}` : data?.revision || '';
  const scopeText = formatScope(data?.scopeLabel || data?.measurementScope);
  const files = data?.files || [];

  const metrics: { label: string; metric: CoverageMetric }[] = [];
  if (data?.lines) metrics.push({ label: 'Lines', metric: data.lines });
  if (data?.branches) metrics.push({ label: 'Branches', metric: data.branches });
  if (data?.functions) metrics.push({ label: 'Functions', metric: data.functions });

  const metaLabel = `${run.ticket} · ${data?.runId || run.id}`;

  return (
    <div
      className="cov-panel"
      data-testid="coverage-panel"
      onMouseLeave={() => setTip(null)}
      onBlur={(e) => {
        if (!e.currentTarget.contains(e.relatedTarget as Node | null)) setTip(null);
      }}
    >
      <header className="cov-head">
        <div className="cov-head-top">
          <div className="cov-title-group">
            <h2 className="cov-title">Coverage diff</h2>
            <span className="cov-meta-mono" title={metaLabel}>
              {metaLabel}
            </span>
          </div>
          <button
            type="button"
            className="icon-btn"
            data-testid="detail-close"
            aria-label="Close coverage panel"
            title="Close (Esc)"
            onClick={onClose}
          >
            <X size={15} strokeWidth={1.75} />
          </button>
        </div>

        {data && (metrics.length > 0 || scopeText || rev) && (
          <div className="cov-strip" data-testid="cov-metrics">
            {metrics.map((m, i) => (
              <Fragment key={m.label}>
                {i > 0 && (
                  <span className="cov-strip-sep" aria-hidden="true">
                    ·
                  </span>
                )}
                <MetricItem label={m.label} metric={m.metric} />
              </Fragment>
            ))}
            {(scopeText || rev) && (
              <span className="cov-strip-tail">
                {scopeText && <span className="cov-strip-scope">{scopeText}</span>}
                {rev && (
                  <span className="cov-strip-rev" title={rev}>
                    {rev}
                  </span>
                )}
              </span>
            )}
          </div>
        )}
      </header>

      <div className="cov-body">
        {files.length === 0 ? (
          <p className="live-empty-inline">No changed files in this coverage diff.</p>
        ) : (
          files.map((file, idx) => {
            const isCollapsed = collapsed.has(idx);
            const { dir, name } = splitPath(file.path);
            const hunks = splitHunks(file.diff);
            const hasTotal = typeof file.lines?.total === 'number' && file.lines.total > 0;
            const uncovered = hasTotal ? file.lines.total - file.lines.covered : 0;
            const diffLines = new Set((file.diff || []).map((line) => line.newLine).filter((line): line is number => typeof line === 'number'));
            const uncoveredOutsideDiff = (file.uncoveredLines || []).filter((line) => !diffLines.has(line));

            return (
              <section className="cov-file" key={file.path} data-testid="cov-file">
                <button
                  type="button"
                  className="cov-file-head"
                  aria-expanded={!isCollapsed}
                  onClick={() => toggleFile(idx)}
                >
                  {isCollapsed ? (
                    <ChevronRight size={13} strokeWidth={1.75} aria-hidden="true" />
                  ) : (
                    <ChevronDown size={13} strokeWidth={1.75} aria-hidden="true" />
                  )}
                  <FileCode2 size={13} strokeWidth={1.75} className="cov-file-icon" aria-hidden="true" />
                  <span className="cov-file-path" title={file.path}>
                    {dir && <span className="cov-file-dir">{dir}</span>}
                    <span className="cov-file-name">{name}</span>
                  </span>
                  <span className="cov-file-meta">
                    {hasTotal ? (
                      <>
                        {uncovered > 0 && <span>{uncovered} uncovered</span>}
                        <span className={`cov-file-badge ${uncovered > 0 ? 'is-miss' : 'is-hit'}`}>
                          {pct(file.lines.covered, file.lines.total)}%
                        </span>
                      </>
                    ) : (
                      <span className="cov-metric-count">—</span>
                    )}
                  </span>
                </button>
                {!isCollapsed && (
                  <div className="cov-diff-scroll">
                    {uncoveredOutsideDiff.length > 0 && (
                      <div className="cov-uncovered-list" data-testid="cov-uncovered-list">
                        <AlertCircle size={12} strokeWidth={2} aria-hidden="true" />
                        <span>Uncovered lines outside the displayed hunk</span>
                        <span className="mono">{uncoveredOutsideDiff.map((line) => `L${line}`).join(', ')}</span>
                      </div>
                    )}
                    {hunks.length === 0 ? (
                      <div className="live-empty-inline">No changed lines in diff.</div>
                    ) : (
                      hunks.map((hunk) => (
                        <div key={hunk.header} className="cov-hunk-wrap">
                          <div className="cov-hunk">{hunk.header}</div>
                          {hunk.lines.map((line, li) => {
                            const trackable = line.covered === true || line.covered === false;
                            const lineKey = `${file.path}:${hunk.header}:${li}`;
                            const active = tip?.lineKey === lineKey;
                            const sign = line.kind === 'added' ? '+' : line.kind === 'removed' ? '-' : ' ';
                            return (
                              <div
                                key={li}
                                className={`cov-line is-${line.kind}${trackable ? ' is-trackable' : ''}${active ? ' is-tip-active' : ''}`}
                                data-testid="cov-line"
                                data-covered={line.covered === true ? 'true' : line.covered === false ? 'false' : 'null'}
                                tabIndex={trackable ? 0 : undefined}
                                aria-label={
                                  line.covered === true
                                    ? `Line ${line.newLine ?? ''} covered${line.testIds?.length ? ` by ${line.testIds.join(', ')}` : ''}`
                                    : line.covered === false
                                      ? `Line ${line.newLine ?? ''} uncovered`
                                      : undefined
                                }
                                onMouseEnter={trackable ? (e) => showTip(e.currentTarget, line, lineKey) : undefined}
                                onFocus={trackable ? (e) => showTip(e.currentTarget, line, lineKey) : undefined}
                                onClick={trackable ? (e) => showTip(e.currentTarget, line, lineKey) : undefined}
                              >
                                <span className="cov-ln cov-ln-old">{line.oldLine ?? ''}</span>
                                <span className="cov-ln">{line.newLine ?? ''}</span>
                                <span
                                  className={`cov-gutter ${
                                    line.covered === true ? 'is-cov-hit' : line.covered === false ? 'is-cov-miss' : ''
                                  }`}
                                  aria-hidden="true"
                                >
                                  {line.covered === true ? (
                                    <Check size={10} strokeWidth={2.5} />
                                  ) : line.covered === false ? (
                                    <AlertCircle size={10} strokeWidth={2.2} />
                                  ) : null}
                                </span>
                                <span className="cov-sign">{sign}</span>
                                <span className="cov-code">{highlightCode(line.text)}</span>
                              </div>
                            );
                          })}
                        </div>
                      ))
                    )}
                  </div>
                )}
              </section>
            );
          })
        )}
      </div>

      {tip && (
        <div
          className="cov-tooltip"
          role="tooltip"
          data-testid="cov-tooltip"
          style={{ top: tip.top, left: tip.left }}
        >
          {tip.covered ? (
            <CheckCircle2 size={13} strokeWidth={2} className="cov-tip-icon is-hit" aria-hidden="true" />
          ) : (
            <CircleSlash size={13} strokeWidth={2} className="cov-tip-icon is-miss" aria-hidden="true" />
          )}
          {!tip.covered ? (
            <span>Uncovered line</span>
          ) : tip.testIds.length > 0 ? (
            <>
              <span>Covered by</span>
              <span className="cov-tip-ids">
                {tip.testIds.map((t) => (
                  <span key={t} className="cov-tip-id">
                    {t}
                  </span>
                ))}
              </span>
            </>
          ) : (
            <span>Covered · attribution unavailable</span>
          )}
        </div>
      )}
    </div>
  );
}
