import { useEffect, useRef, useState } from 'react';
import { X } from 'lucide-react';
import { api, artifactsOf, safeArtifactUrl } from '../../lib/api';
import { formatDuration, statusKey } from '../../lib/format';
import type { ArtifactRecord, ReplayState, RunSummary, TestCaseRecord } from '../../lib/types';

const ACTIVE_REPLAY = new Set(['Queued', 'Running', 'Paused', 'Stopping']);

function toneOf(status?: string): string {
  const s = statusKey(status);
  if (s === 'failed') return 'red';
  if (s === 'blocked') return 'amber';
  if (s === 'passed') return 'green';
  if (s === 'running') return 'blue';
  return '';
}

function StatusBadge({ status }: { status?: string }) {
  return (
    <span className="cs-d-status" data-tone={toneOf(status)}>
      <span className="cs-d-status-dot" />
      {status || 'Pending'}
    </span>
  );
}

function MediaLinks({ artifacts, runId }: { artifacts: ArtifactRecord[]; runId: string }) {
  return (
    <>
      {artifacts
        .filter((a) => !a.isDeleted)
        .map((a) => {
          const direct = safeArtifactUrl(a.contentUrl || a.url);
          const url = direct || (a.artifactId ? `/api/runs/${encodeURIComponent(runId)}/evidence/artifacts/${encodeURIComponent(a.artifactId)}/content` : '');
          if (!url) return null;
          return (
            <a key={a.artifactId || a.fileName || url} className="live-btn live-btn-sm" href={url} download={a.fileName || a.kind}>
              {a.fileName || a.kind}
            </a>
          );
        })}
    </>
  );
}

export interface DetailPanelProps {
  run: RunSummary;
  testCase: TestCaseRecord;
  autoReproduce: boolean;
  onClose: () => void;
  onRefresh: () => void;
}

export function DetailPanel({ run, testCase, autoReproduce, onClose, onRefresh }: DetailPanelProps) {
  const last = testCase.attempts?.at(-1);
  const artifacts = artifactsOf(testCase, run.id);
  const findKind = (k: string) =>
    artifacts.find((a) => String(a.kind || '').toLowerCase() === k)?.contentUrl || '';

  const image = findKind('screenshot');
  const video = findKind('video');
  const trace = findKind('trace');
  const isBrowser = statusKey(testCase.type) === 'browser';
  const canReplay =
    isBrowser && ['Failed', 'Blocked', 'Passed', 'Cancelled', 'Flaky'].includes(testCase.status || '');
  const failure = testCase.error || last?.summary || last?.failedStep || '';
  const steps = [...(testCase.steps || []), ...(testCase.assertions || [])];
  const details = [run.id, last?.source || testCase.source, last?.summary, last?.failedStep, ...(last?.diagnostics || [])]
    .filter(Boolean)
    .join('\n');

  const [mediaMode, setMediaMode] = useState<'image' | 'video'>(image ? 'image' : 'video');
  const [lightboxOpen, setLightboxOpen] = useState(false);
  const [zoom, setZoom] = useState<'fit' | '100' | '150' | '200'>('fit');
  const [replay, setReplay] = useState<ReplayState | null>(null);
  const [replayError, setReplayError] = useState('');
  const [busy, setBusy] = useState(false);

  const wasActiveRef = useRef(false);
  const timerRef = useRef<number | null>(null);
  const abortRef = useRef<AbortController | null>(null);

  useEffect(() => {
    setMediaMode(image ? 'image' : 'video');
    setLightboxOpen(false);
    setReplay(null);
    setReplayError('');
    wasActiveRef.current = false;
  }, [run.id, testCase.caseId, image]);

  async function callReplay(action?: string) {
    if (!canReplay) return;
    if (timerRef.current !== null) {
      window.clearTimeout(timerRef.current);
      timerRef.current = null;
    }
    abortRef.current?.abort();
    const ac = new AbortController();
    abortRef.current = ac;
    if (action) setBusy(true);
    setReplayError('');

    try {
      const data = action
        ? await api.postReplay(run.id, testCase.caseId, action, ac.signal)
        : await api.getReplay(run.id, testCase.caseId, ac.signal);
      if (ac.signal.aborted) return;
      applyReplay(data);
    } catch (err) {
      if (ac.signal.aborted) return;
      const status = (err as { status?: number })?.status;
      if (status === 409 && action === 'start') {
        try {
          const current = await api.getReplay(run.id, testCase.caseId, ac.signal);
          if (!ac.signal.aborted) applyReplay(current);
          return;
        } catch {
          // Fall through to showing error.
        }
      }
      setReplayError(err instanceof Error ? err.message : 'Cannot read replay status.');
    } finally {
      if (!ac.signal.aborted) setBusy(false);
    }
  }

  function applyReplay(data: ReplayState) {
    setReplay(data);
    const active = ACTIVE_REPLAY.has(data.status);
    if (wasActiveRef.current && !active) {
      onRefresh();
    }
    wasActiveRef.current = active;
    if (active) {
      timerRef.current = window.setTimeout(() => void callReplay(), 700);
    }
  }

  useEffect(() => {
    if (!canReplay) return;
    void callReplay(autoReproduce ? 'start' : undefined);
    return () => {
      abortRef.current?.abort();
      if (timerRef.current !== null) window.clearTimeout(timerRef.current);
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [run.id, testCase.caseId, autoReproduce, canReplay]);

  const running = Boolean(replay && ACTIVE_REPLAY.has(replay.status));
  const paused = replay?.status === 'Paused';

  return (
    <div className="cs-d" data-testid="live-detail-mounted">
      <header className="cs-d-head">
        <div className="cs-d-head-top">
          <div className="cs-d-id-row">
            <span className="cs-d-id" data-testid="detail-case-id">
              {testCase.caseId}
            </span>
            <span className="cs-d-tag">{isBrowser ? 'Browser' : 'Unit'}</span>
            <span data-testid="detail-case-status">
              <StatusBadge status={testCase.status} />
            </span>
          </div>
          <button type="button" className="icon-btn" data-testid="detail-close" aria-label="Close detail panel" onClick={onClose}>
            <X size={15} />
          </button>
        </div>
        <h2 className="cs-d-title">{testCase.title || testCase.name || testCase.caseId}</h2>
        <div className="cs-d-meta">
          {[run.ticket, run.url, formatDuration(last?.durationMs ?? testCase.durationMs)].filter(Boolean).join(' · ')}
        </div>
      </header>

      <div className="cs-d-body">
        {failure && (
          <div className="cs-d-reason" data-tone={toneOf(testCase.status)}>
            {failure}
          </div>
        )}

        <div className="cs-d-actions">
          {canReplay && (
            <button
              type="button"
              className="live-btn live-btn-primary"
              data-testid="reproduce"
              disabled={running || busy}
              onClick={() => void callReplay('start')}
              title="Watch this case run in a new browser window"
            >
              ▷ Reproduce
            </button>
          )}
          {failure && (
            <button
              type="button"
              className="live-btn"
              onClick={() => navigator.clipboard?.writeText(failure)}
            >
              Copy error
            </button>
          )}
          {artifacts.length > 0 && (
            <details className="cs-d-overflow-wrap">
              <summary className="icon-btn" aria-label="Download evidence">
                •••
              </summary>
              <div className="cs-d-menu">
                <MediaLinks artifacts={artifacts} runId={run.id} />
              </div>
            </details>
          )}
        </div>

        {replayError && (
          <div className="live-dialog-error" role="alert">
            {replayError}
          </div>
        )}

        {running && replay && (
          <section className="cs-d-repro-live" data-testid="repro-live" data-paused={paused ? 'true' : 'false'}>
            <div className="cs-d-repro-head">
              <span>
                {replay.status} · {replay.step}/{replay.totalSteps}
              </span>
              <span className="mono">{formatDuration(replay.elapsedMs) || '0.0s'}</span>
            </div>
            <div className="cs-d-repro-bar">
              <div
                className="cs-d-repro-fill"
                style={{ width: `${(100 * replay.step) / Math.max(1, replay.totalSteps)}%` }}
              />
            </div>
            {replay.stepLabel && <div>{replay.stepLabel}</div>}
            {replay.status !== 'Stopping' && (
              <div className="cs-d-repro-controls">
                <button
                  type="button"
                  className="live-btn live-btn-sm"
                  data-testid={paused ? 'repro-resume' : 'repro-pause'}
                  disabled={busy}
                  onClick={() => void callReplay(paused ? 'resume' : 'pause')}
                >
                  {paused ? 'Resume' : 'Pause'}
                </button>
                <button
                  type="button"
                  className="live-btn live-btn-sm live-btn-danger"
                  data-testid="repro-stop"
                  disabled={busy}
                  onClick={() => void callReplay('stop')}
                >
                  Stop
                </button>
              </div>
            )}
          </section>
        )}

        {(image || video || trace) && (
          <section className="cs-d-media" aria-label="Evidence">
            <div className="cs-d-media-bar">
              <div className="live-seg">
                {image && video ? (
                  <>
                    <button
                      type="button"
                      className="live-seg-btn"
                      data-media="image"
                      aria-pressed={mediaMode === 'image'}
                      onClick={() => setMediaMode('image')}
                    >
                      Screenshot
                    </button>
                    <button
                      type="button"
                      className="live-seg-btn"
                      data-media="video"
                      aria-pressed={mediaMode === 'video'}
                      onClick={() => setMediaMode('video')}
                    >
                      Video
                    </button>
                  </>
                ) : (
                  <span style={{ padding: '0 6px', fontSize: 12 }}>{image ? 'Screenshot' : 'Video'}</span>
                )}
              </div>
              {trace && (
                <a className="live-btn live-btn-sm" download="trace.zip" href={trace}>
                  Trace ↗
                </a>
              )}
            </div>
            {mediaMode === 'video' && video ? (
              <div className="cs-d-video-wrap">
                <video controls playsInline muted preload="metadata" src={video} />
              </div>
            ) : image ? (
              <button
                type="button"
                className="cs-d-shot-btn"
                data-testid="detail-shot-open"
                aria-label="Zoom screenshot"
                onClick={() => {
                  setZoom('fit');
                  setLightboxOpen(true);
                }}
              >
                <img alt="Case screenshot" src={image} />
              </button>
            ) : null}
          </section>
        )}

        {Boolean(replay?.history?.length) && (
          <section className="cs-d-replays">
            <div className="cs-d-replays-head">
              <span>Diagnostic replays</span>
              <span className="cs-d-muted">Original verdict preserved</span>
            </div>
            <ul className="cs-d-replay-list">
              {replay?.history?.map((h, i) => (
                <li key={h.id || i}>
                  <div className="cs-d-replay-row">
                    <StatusBadge status={h.status} />
                    <span>{formatDuration(h.durationMs)}</span>
                    {h.artifacts && <MediaLinks artifacts={h.artifacts} runId={run.id} />}
                  </div>
                  {h.summary && <div className="cs-d-replay-note">{h.summary}</div>}
                </li>
              ))}
            </ul>
          </section>
        )}

        {(testCase.expected || last?.expected || last?.actual || last?.summary) && (
          <div className="cs-d-diff">
            {(testCase.expected || last?.expected) && (
              <div className="cs-d-diff-row">
                <div className="cs-d-diff-label">Expected</div>
                <div className="cs-d-diff-val">{testCase.expected || last?.expected}</div>
              </div>
            )}
            {(last?.actual || last?.summary) && (
              <div className="cs-d-diff-row">
                <div className="cs-d-diff-label">Actual</div>
                <div className="cs-d-diff-val">{last?.actual || last?.summary}</div>
              </div>
            )}
          </div>
        )}

        <div>
          {(steps.length > 0 || last?.reproduction) && (
            <details className="cs-d-details">
              <summary>Test steps</summary>
              <div className="cs-d-details-body">
                {steps.length > 0 ? (
                  <ol>
                    {steps.map((s, idx) => (
                      <li key={idx}>
                        {[s.title || s.action, s.target || s.locator || s.pageId].filter(Boolean).join(' ')}
                      </li>
                    ))}
                  </ol>
                ) : (
                  <pre className="cs-d-pre">{last?.reproduction?.split(' -> ').join('\n')}</pre>
                )}
              </div>
            </details>
          )}
          <details className="cs-d-details">
            <summary data-testid="technical">Technical details</summary>
            <div className="cs-d-details-body">
              <pre className="cs-d-pre">{details}</pre>
            </div>
          </details>
        </div>
      </div>

      {lightboxOpen && image && (
        <dialog className="cs-d-dialog" aria-label="Screenshot viewer" open>
          <header className="live-dialog-head">
            <strong>Screenshot</strong>
            <div className="pf-row">
              {(['fit', '100', '150', '200'] as const).map((n) => (
                <button
                  key={n}
                  type="button"
                  className="live-btn live-btn-sm"
                  onClick={() => setZoom(n)}
                >
                  {n === 'fit' ? 'Fit' : `${n}%`}
                </button>
              ))}
              <button type="button" className="icon-btn" aria-label="Close viewer" onClick={() => setLightboxOpen(false)}>
                <X size={15} />
              </button>
            </div>
          </header>
          <div className="cs-d-dlg-stage">
            <img className="cs-d-dlg-img" data-zoom={zoom} src={image} alt="Full screenshot" />
          </div>
        </dialog>
      )}
    </div>
  );
}
