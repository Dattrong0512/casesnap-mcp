import { useEffect, useRef, useState } from 'react';
import {
  AlertCircle,
  Check,
  ChevronRight,
  Copy,
  Download,
  ExternalLink,
  Film,
  History,
  Image as ImageIcon,
  MoreHorizontal,
  Pause,
  Play,
  Square,
  X,
  ZoomIn,
} from 'lucide-react';
import { api, artifactContentUrl, artifactsOf } from '../../lib/api';
import { formatDuration, statusKey } from '../../lib/format';
import type { ArtifactRecord, ReplayState, RunSummary, TestCaseRecord } from '../../lib/types';
import './DetailPanel.css';

const ACTIVE_REPLAY = new Set(['queued', 'running', 'paused', 'stopping']);

function toneOf(status?: string): string {
  const s = statusKey(status);
  if (s === 'failed') return 'red';
  if (s === 'blocked') return 'amber';
  if (s === 'passed') return 'green';
  if (s === 'running' || s === 'queued' || s === 'paused') return 'blue';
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

function resolveArtifacts(list: ArtifactRecord[] | undefined, runId: string): ArtifactRecord[] {
  return (list || [])
    .filter((a) => !a.isDeleted)
    .map((a) => ({ ...a, contentUrl: artifactContentUrl(a, runId) }))
    .filter((a) => Boolean(a.contentUrl));
}

function findArtifact(list: ArtifactRecord[], kind: string): ArtifactRecord | undefined {
  return list.find((a) => String(a.kind || '').toLowerCase() === kind && Boolean(a.contentUrl));
}

function compactReason(raw: string): string {
  const firstLine = raw
    .split(/\r?\n/)
    .map((line) => line.trim())
    .find(Boolean);
  return firstLine || raw.trim();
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
  const artifacts = artifactsOf(testCase, run.id).filter((a) => Boolean(a.contentUrl));
  const shotArtifact = findArtifact(artifacts, 'screenshot');
  const videoArtifact = findArtifact(artifacts, 'video');
  const traceArtifact = findArtifact(artifacts, 'trace');

  const image = shotArtifact?.contentUrl || '';
  const video = videoArtifact?.contentUrl || '';
  const trace = traceArtifact?.contentUrl || '';

  const isBrowser = statusKey(testCase.type) === 'browser';
  const canReplay =
    isBrowser && ['failed', 'blocked', 'passed', 'cancelled', 'flaky'].includes(statusKey(testCase.status));
  const rawFailure = testCase.error || last?.summary || last?.failedStep || '';
  const shortFailure = rawFailure ? compactReason(rawFailure) : '';
  const steps = [...(testCase.steps || []), ...(testCase.assertions || [])];
  const details = [
    run.id,
    last?.source || testCase.source,
    testCase.error,
    last?.summary,
    last?.failedStep,
    ...(last?.diagnostics || []),
  ]
    .filter(Boolean)
    .join('\n');

  const [mediaMode, setMediaMode] = useState<'image' | 'video'>(image ? 'image' : 'video');
  const [lightbox, setLightbox] = useState<{ src: string; title: string } | null>(null);
  const [zoom, setZoom] = useState<'fit' | '100' | '150' | '200'>('fit');
  const [videoErrorSrc, setVideoErrorSrc] = useState('');
  const [expandedReplayVideos, setExpandedReplayVideos] = useState<Set<string>>(new Set());
  const [copiedError, setCopiedError] = useState(false);

  const [replay, setReplay] = useState<ReplayState | null>(null);
  const [replayError, setReplayError] = useState('');
  const [busy, setBusy] = useState(false);

  const wasActiveRef = useRef(false);
  const timerRef = useRef<number | null>(null);
  const abortRef = useRef<AbortController | null>(null);
  const reqSeqRef = useRef(0);

  // Reset per-case state only when switching run or case (never on refresh/image updates).
  useEffect(() => {
    setMediaMode(image ? 'image' : 'video');
    setLightbox(null);
    setVideoErrorSrc('');
    setExpandedReplayVideos(new Set());
    setCopiedError(false);
    setReplay(null);
    setReplayError('');
    wasActiveRef.current = false;
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [run.id, testCase.caseId]);

  // If current media tab disappears on refresh, fall back to the available one.
  useEffect(() => {
    if (mediaMode === 'image' && !image && video) setMediaMode('video');
    else if (mediaMode === 'video' && !video && image) setMediaMode('image');
  }, [mediaMode, image, video]);

  // Escape closes lightbox without closing the detail panel.
  useEffect(() => {
    if (!lightbox) return;
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') {
        e.preventDefault();
        e.stopPropagation();
        setLightbox(null);
      }
    };
    window.addEventListener('keydown', onKeyDown, true);
    return () => window.removeEventListener('keydown', onKeyDown, true);
  }, [lightbox]);

  async function callReplay(action?: string) {
    if (!canReplay) return;
    if (timerRef.current !== null) {
      window.clearTimeout(timerRef.current);
      timerRef.current = null;
    }
    abortRef.current?.abort();
    const ac = new AbortController();
    abortRef.current = ac;
    const seq = ++reqSeqRef.current;

    if (action) setBusy(true);
    setReplayError('');

    try {
      const data = action
        ? await api.postReplay(run.id, testCase.caseId, action, ac.signal)
        : await api.getReplay(run.id, testCase.caseId, ac.signal);
      if (ac.signal.aborted || seq !== reqSeqRef.current) return;
      applyReplay(data);
    } catch (err) {
      if (ac.signal.aborted || seq !== reqSeqRef.current) return;
      const status = (err as { status?: number })?.status;
      if (status === 409 && action === 'start') {
        try {
          const current = await api.getReplay(run.id, testCase.caseId, ac.signal);
          if (!ac.signal.aborted && seq === reqSeqRef.current) applyReplay(current);
          return;
        } catch {
          // Fall through to showing error.
        }
      }
      setReplayError(err instanceof Error ? err.message : 'Cannot read replay status.');
    } finally {
      if (!ac.signal.aborted && seq === reqSeqRef.current) setBusy(false);
    }
  }

  function applyReplay(data: ReplayState) {
    setReplay(data);
    const active = ACTIVE_REPLAY.has(statusKey(data.status));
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

  const replayStatusKey = statusKey(replay?.status);
  const running = Boolean(replay && ACTIVE_REPLAY.has(replayStatusKey));
  const paused = replayStatusKey === 'paused';
  const stopping = replayStatusKey === 'stopping';

  const caseTitle = testCase.title || testCase.name || testCase.caseId;
  const metaLine = [run.ticket, run.url, formatDuration(last?.durationMs ?? testCase.durationMs)]
    .filter(Boolean)
    .join(' · ');

  // Exclude trace from overflow when it's already linked in the media bar, unless there are other artifacts.
  const overflowArtifacts = artifacts.filter((a) => !(trace && a.contentUrl === trace));
  const replayHistory = replay?.history || [];

  function openLightbox(src: string, title: string) {
    setZoom('fit');
    setLightbox({ src, title });
  }

  function toggleReplayVideo(key: string) {
    setExpandedReplayVideos((prev) => {
      const next = new Set(prev);
      if (next.has(key)) next.delete(key);
      else next.add(key);
      return next;
    });
  }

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
          <button
            type="button"
            className="icon-btn"
            data-testid="detail-close"
            aria-label="Close detail panel"
            title="Close (Esc)"
            onClick={onClose}
          >
            <X size={15} strokeWidth={1.75} />
          </button>
        </div>
        <h2 className="cs-d-title" title={caseTitle}>
          {caseTitle}
        </h2>
        {metaLine && (
          <div className="cs-d-meta" title={metaLine}>
            {metaLine}
          </div>
        )}
      </header>

      <div className="cs-d-body">
        {shortFailure && (
          <div className="cs-d-reason" data-tone={toneOf(testCase.status)} title={rawFailure}>
            <AlertCircle size={14} strokeWidth={1.75} aria-hidden="true" />
            <span className="cs-d-reason-text">{shortFailure}</span>
          </div>
        )}

        {(canReplay || rawFailure || overflowArtifacts.length > 0) && (
          <div className="cs-d-actions">
            {canReplay && (
              <button
                type="button"
                className="live-btn live-btn-primary"
                data-testid="reproduce"
                disabled={running || busy}
                onClick={() => void callReplay('start')}
                title="Watch this case run in a browser window"
              >
                <Play size={13} strokeWidth={2} aria-hidden="true" />
                <span>Reproduce</span>
              </button>
            )}
            {rawFailure && (
              <button
                type="button"
                className="live-btn"
                onClick={() => {
                  navigator.clipboard?.writeText(rawFailure);
                  setCopiedError(true);
                  window.setTimeout(() => setCopiedError(false), 1800);
                }}
              >
                {copiedError ? (
                  <Check size={13} strokeWidth={2} aria-hidden="true" />
                ) : (
                  <Copy size={13} strokeWidth={1.75} aria-hidden="true" />
                )}
                <span>{copiedError ? 'Copied' : 'Copy error'}</span>
              </button>
            )}
            {overflowArtifacts.length > 0 && (
              <details className="cs-d-overflow-wrap">
                <summary className="icon-btn" aria-label="Download evidence" title="Download evidence">
                  <MoreHorizontal size={15} strokeWidth={1.75} />
                </summary>
                <div className="cs-d-menu">
                  {overflowArtifacts.map((a) => (
                    <a
                      key={a.artifactId || a.fileName || a.contentUrl}
                      className="cs-d-menu-link"
                      href={a.contentUrl}
                      download={a.fileName || a.kind}
                      title={a.fileName || a.kind}
                    >
                      <Download size={12} strokeWidth={1.75} aria-hidden="true" />
                      <span>{a.fileName || a.kind}</span>
                    </a>
                  ))}
                </div>
              </details>
            )}
          </div>
        )}

        {replayError && (
          <div className="cs-d-error" role="alert">
            <AlertCircle size={13} strokeWidth={1.75} aria-hidden="true" />
            <span>{replayError}</span>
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
                style={{ width: `${Math.min(100, (100 * replay.step) / Math.max(1, replay.totalSteps))}%` }}
              />
            </div>
            {replay.stepLabel && (
              <div className="cs-d-repro-step" title={replay.stepLabel}>
                {replay.stepLabel}
              </div>
            )}
            {!stopping && (
              <div className="cs-d-repro-controls">
                <button
                  type="button"
                  className="live-btn live-btn-sm"
                  data-testid={paused ? 'repro-resume' : 'repro-pause'}
                  disabled={busy}
                  onClick={() => void callReplay(paused ? 'resume' : 'pause')}
                >
                  {paused ? (
                    <Play size={12} strokeWidth={2} aria-hidden="true" />
                  ) : (
                    <Pause size={12} strokeWidth={2} aria-hidden="true" />
                  )}
                  <span>{paused ? 'Resume' : 'Pause'}</span>
                </button>
                <button
                  type="button"
                  className="live-btn live-btn-sm live-btn-danger"
                  data-testid="repro-stop"
                  disabled={busy}
                  onClick={() => void callReplay('stop')}
                >
                  <Square size={11} strokeWidth={2} aria-hidden="true" />
                  <span>Stop</span>
                </button>
              </div>
            )}
          </section>
        )}

        {(image || video || trace) && (
          <section className="cs-d-media" aria-label="Recorded evidence">
            <div className="cs-d-media-bar">
              {image && video ? (
                <div className="live-seg">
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
                </div>
              ) : (
                <span className="cs-d-media-label">
                  {image ? (
                    <>
                      <ImageIcon size={13} strokeWidth={1.75} aria-hidden="true" />
                      <span>Screenshot</span>
                    </>
                  ) : video ? (
                    <>
                      <Film size={13} strokeWidth={1.75} aria-hidden="true" />
                      <span>Video</span>
                    </>
                  ) : (
                    <span>Trace</span>
                  )}
                </span>
              )}
              {trace && (
                <a
                  className="live-btn live-btn-sm"
                  download={traceArtifact?.fileName || 'trace.zip'}
                  href={trace}
                  title={traceArtifact?.fileName || 'Download trace'}
                >
                  <span>Trace</span>
                  <ExternalLink size={11} strokeWidth={1.75} aria-hidden="true" />
                </a>
              )}
            </div>

            {mediaMode === 'video' && video ? (
              videoErrorSrc === video ? (
                <div className="cs-d-video-fallback">
                  <span>Recorded video cannot be decoded inline.</span>
                  <a className="live-btn live-btn-sm" href={video} download={videoArtifact?.fileName || 'video.webm'}>
                    <Download size={12} strokeWidth={1.75} aria-hidden="true" />
                    <span>Download</span>
                  </a>
                </div>
              ) : (
                <div className="cs-d-video-wrap">
                  <video
                    key={video}
                    controls
                    playsInline
                    preload="metadata"
                    src={video}
                    onError={() => setVideoErrorSrc(video)}
                  />
                </div>
              )
            ) : image ? (
              <button
                type="button"
                className="cs-d-shot-btn"
                data-testid="detail-shot-open"
                aria-label="Zoom screenshot"
                onClick={() => openLightbox(image, `${testCase.caseId} screenshot`)}
              >
                <img alt="Case screenshot" src={image} />
                <span className="cs-d-shot-zoom" aria-hidden="true">
                  <ZoomIn size={12} strokeWidth={1.75} />
                  <span>Zoom</span>
                </span>
              </button>
            ) : null}
          </section>
        )}

        {replayHistory.length > 0 && (
          <section className="cs-d-replays" aria-label="Diagnostic history">
            <div className="cs-d-replays-head">
              <span className="cs-d-replays-title">
                <History size={13} strokeWidth={1.75} aria-hidden="true" />
                <span>Diagnostic history</span>
              </span>
              <span className="cs-d-muted">Original verdict preserved</span>
            </div>
            <ul className="cs-d-replay-list">
              {replayHistory.map((h, i) => {
                const key = h.id || `replay-${i}`;
                const hArtifacts = resolveArtifacts(h.artifacts, run.id);
                const hShot = findArtifact(hArtifacts, 'screenshot');
                const hVideo = findArtifact(hArtifacts, 'video');
                const hTrace = findArtifact(hArtifacts, 'trace');
                const videoOpen = expandedReplayVideos.has(key);

                return (
                  <li key={key} className="cs-d-replay-item">
                    <div className="cs-d-replay-row">
                      <span className="cs-d-replay-label">Replay #{replayHistory.length - i}</span>
                      <StatusBadge status={h.status} />
                      {h.durationMs ? <span className="cs-d-muted mono">{formatDuration(h.durationMs)}</span> : null}
                      {(hShot || hVideo || hTrace) && (
                        <div className="cs-d-replay-media-btns">
                          {hShot?.contentUrl && (
                            <button
                              type="button"
                              className="live-btn live-btn-sm"
                              onClick={() => openLightbox(hShot.contentUrl!, `${testCase.caseId} replay screenshot`)}
                            >
                              <ImageIcon size={11} strokeWidth={1.75} aria-hidden="true" />
                              <span>Shot</span>
                            </button>
                          )}
                          {hVideo?.contentUrl && (
                            <button
                              type="button"
                              className="live-btn live-btn-sm"
                              aria-expanded={videoOpen}
                              onClick={() => toggleReplayVideo(key)}
                            >
                              <Film size={11} strokeWidth={1.75} aria-hidden="true" />
                              <span>{videoOpen ? 'Hide' : 'Video'}</span>
                            </button>
                          )}
                          {hTrace?.contentUrl && (
                            <a
                              className="live-btn live-btn-sm"
                              href={hTrace.contentUrl}
                              download={hTrace.fileName || 'replay-trace.zip'}
                            >
                              <Download size={11} strokeWidth={1.75} aria-hidden="true" />
                              <span>Trace</span>
                            </a>
                          )}
                        </div>
                      )}
                    </div>
                    {h.summary && <div className="cs-d-replay-note">{h.summary}</div>}
                    {videoOpen && hVideo?.contentUrl && (
                      <div className="cs-d-replay-video">
                        <video key={hVideo.contentUrl} controls playsInline preload="metadata" src={hVideo.contentUrl} />
                      </div>
                    )}
                  </li>
                );
              })}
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

        <div className="cs-d-sections">
          {(steps.length > 0 || last?.reproduction) && (
            <details className="cs-d-details">
              <summary>
                <ChevronRight size={13} strokeWidth={1.75} className="cs-d-chev" aria-hidden="true" />
                <span>Test steps</span>
              </summary>
              <div className="cs-d-details-body">
                {steps.length > 0 ? (
                  <ol>
                    {steps.map((s, idx) => (
                      <li key={idx}>
                        {[s.title || s.action, s.target || s.locator || s.pageId || s.value]
                          .filter(Boolean)
                          .join(' ')}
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
            <summary data-testid="technical">
              <ChevronRight size={13} strokeWidth={1.75} className="cs-d-chev" aria-hidden="true" />
              <span>Technical details</span>
            </summary>
            <div className="cs-d-details-body">
              <pre className="cs-d-pre">{details || 'No technical details recorded.'}</pre>
            </div>
          </details>
        </div>
      </div>

      {lightbox && (
        <div
          className="cs-d-lightbox-backdrop"
          onMouseDown={(e) => {
            if (e.target === e.currentTarget) setLightbox(null);
          }}
        >
          <dialog className="cs-d-dialog" aria-label="Screenshot viewer" aria-modal="true" open>
            <header className="cs-d-dlg-head">
              <strong className="cs-d-dlg-title" title={lightbox.title}>
                {lightbox.title}
              </strong>
              <div className="cs-d-dlg-tools">
                {(['fit', '100', '150', '200'] as const).map((n) => (
                  <button
                    key={n}
                    type="button"
                    className={`live-btn live-btn-sm${zoom === n ? ' live-btn-primary' : ''}`}
                    aria-pressed={zoom === n}
                    onClick={() => setZoom(n)}
                  >
                    {n === 'fit' ? 'Fit' : `${n}%`}
                  </button>
                ))}
                <button
                  type="button"
                  className="icon-btn"
                  aria-label="Close viewer"
                  title="Close (Esc)"
                  onClick={() => setLightbox(null)}
                >
                  <X size={15} strokeWidth={1.75} />
                </button>
              </div>
            </header>
            <div className="cs-d-dlg-stage">
              <img className="cs-d-dlg-img" data-zoom={zoom} src={lightbox.src} alt="Full screenshot" />
            </div>
          </dialog>
        </div>
      )}
    </div>
  );
}
