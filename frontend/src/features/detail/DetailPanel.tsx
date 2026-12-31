import { useEffect, useRef, useState } from 'react';
import {
  AlertCircle,
  Check,
  ChevronRight,
  ChevronDown,
  ChevronUp,
  Copy,
  Download,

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
import { phase, StatusIcon } from '../pipeline/CaseGroup';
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
  previous?: () => void;
  next?: () => void;
  onClose: () => void;
  onRefresh: () => void;
}

export function DetailPanel({ run, testCase, autoReproduce, previous, next, onClose, onRefresh }: DetailPanelProps) {
  const last = testCase.attempts?.at(-1);
  const [section, setSection] = useState('Overview');
  const [replay, setReplay] = useState<ReplayState | null>(null);
  const [replayId, setReplayId] = useState('');
  const recording = replay?.history?.find(item => item.id === replayId);
  const original = artifactsOf(testCase, run.id).filter(a => a.contentUrl);
  const artifacts = recording ? resolveArtifacts(recording.artifacts, run.id) : original;
  const shotArtifact = findArtifact(artifacts, 'screenshot');
  const videoArtifact = findArtifact(artifacts, 'video');
  const traceArtifact = findArtifact(artifacts, 'trace');

  const image = shotArtifact?.contentUrl || '';
  const video = videoArtifact?.contentUrl || '';
  const trace = traceArtifact?.contentUrl || '';

  const isBrowser = statusKey(testCase.type) === 'browser';
  const canReplay =
    isBrowser && ['failed', 'blocked', 'passed', 'cancelled', 'flaky'].includes(statusKey(testCase.status));
  const rawFailure = testCase.error || last?.summary || last?.failedStep || last?.actual || '';
  const failedNavigation = /ERR_(?:CERT|BLOCKED|CONNECTION|NAME)|chrome-error:|unsafe navigation/i.test(rawFailure);
  const expected = last?.expected || testCase.expected;
  const actual = last?.actual;
  const caseStatus = statusKey(testCase.status);
  const shortFailure = rawFailure ? compactReason(rawFailure) : '';
  const steps = [...(testCase.steps || []), ...(testCase.assertions || [])];
  const details = [
    run.id,
    last?.source || testCase.source,
    testCase.error,
    last?.summary,
    last?.failedStep,
    last?.reproduction,
    ...(last?.diagnostics || []),
  ]
    .filter(Boolean)
    .join('\n');

  const [mediaMode, setMediaMode] = useState<'image' | 'video'>(image ? 'image' : 'video');
  const [lightbox, setLightbox] = useState<{ src: string; title: string } | null>(null);
  const [zoom, setZoom] = useState<'fit' | '100' | '150' | '200'>('fit');
  const [videoErrorSrc, setVideoErrorSrc] = useState('');
  const [imageErrorSrc, setImageErrorSrc] = useState('');
  const [copyLabel, setCopyLabel] = useState('');

  const [replayError, setReplayError] = useState('');
  const [busy, setBusy] = useState(false);

  const wasActiveRef = useRef(false);
  const timerRef = useRef<number | null>(null);
  const abortRef = useRef<AbortController | null>(null);
  const reqSeqRef = useRef(0);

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
      setSection('History');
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
  const metaLine = [run.ticket, isBrowser ? run.url : testCase.acIds?.join(', '), formatDuration(last?.durationMs ?? testCase.durationMs)]
    .filter(Boolean)
    .join(' · ');

  const overflowArtifacts = original.filter(a => a.kind?.toLowerCase() !== 'trace');
  const replayHistory = replay?.history || [];

  function openLightbox(src: string, title: string) {
    setZoom('fit');
    setLightbox({ src, title });
  }

  const tabs = ['Overview', ...(isBrowser || original.length ? ['Media'] : []), isBrowser ? 'History' : 'Test output'];
  function viewMedia(id = '') {
    setReplayId(id);
    setMediaMode('image');
    setImageErrorSrc('');
    setVideoErrorSrc('');
    setSection('Media');
  }

  async function copyResult() {
    try {
      await navigator.clipboard.writeText([testCase.caseId, caseTitle, testCase.status, expected && 'Expected: ' + expected,
        actual && 'Actual: ' + actual, details].filter(Boolean).join('\n'));
      setCopyLabel('Copied');
    } catch {
      setCopyLabel('Clipboard unavailable');
    }
    window.setTimeout(() => setCopyLabel(''), 1800);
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
          <div className="cs-d-nav">
            <button type="button" className="live-btn live-btn-sm" aria-label="Previous test" disabled={!previous} onClick={previous}><ChevronUp size={15} /></button>
            <button type="button" className="live-btn live-btn-sm" aria-label="Next test" disabled={!next} onClick={next}><ChevronDown size={15} /></button>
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
            <button type="button" className="live-btn" onClick={copyResult}>
              {copyLabel === 'Copied' ? <Check size={13} /> : <Copy size={13} />}
              {copyLabel || (caseStatus === 'failed' || caseStatus === 'blocked' ? 'Copy error' : 'Copy result')}
            </button>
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

        <nav role="tablist" className="cs-d-tabs" aria-label="Test details">
          {tabs.map(tab => (
            <button key={tab} type="button" role="tab" aria-selected={section === tab}
              onClick={() => { setReplayId(''); setMediaMode('image'); setSection(tab); }}>
              {tab}
              {tab === 'Media' && <span>{original.length}</span>}
              {tab === 'History' && <span>{replayHistory.length}</span>}
            </button>
          ))}
        </nav>

        {section === 'Overview' && <>
          <div className="cs-d-reason" data-tone={toneOf(testCase.status)}>
            <StatusIcon status={phase(testCase.status)} />
            <span className="cs-d-reason-text">{shortFailure || testCase.status || 'Pending'}</span>
          </div>
          {(expected || actual) && <>
            <h3>Expected vs. actual</h3>
            <table className="cs-d-table">
              <thead><tr><th>Expected</th><th>Actual</th></tr></thead>
              <tbody><tr>
                <td>{expected || 'Not specified'}</td>
                <td className={'result-' + phase(testCase.status)}>{actual || 'Not recorded'}</td>
              </tr></tbody>
            </table>
          </>}
          {(steps.length > 0 || last?.reproduction) && <>
            <h3>Test steps</h3>
            {steps.length > 0 ? (
              <ol className="cs-d-steps">
                {steps.map((s, i) => <li key={i}>
                  {[s.title || s.action, s.target || s.locator || s.pageId || (s.action === 'open' ? s.value : '')].filter(Boolean).join(' ')}
                </li>)}
              </ol>
            ) : <pre className="cs-d-pre">{last?.reproduction?.split(' -> ').join('\n')}</pre>}
          </>}
          <details className="cs-d-details">
            <summary data-testid="technical"><ChevronRight size={13} className="cs-d-chev" />Technical details</summary>
            <pre className="cs-d-pre">{details || 'No technical details recorded.'}</pre>
          </details>
        </>}

        {section === 'Test output' && <pre className="cs-d-pre">{[details, expected, actual].filter(Boolean).join('\n')}</pre>}

        {section === 'History' && (
          <section className="cs-d-replays" aria-label="Diagnostic history">
            <div className="cs-d-replays-head">
              <span className="cs-d-replays-title"><History size={14} /> Diagnostic history</span>
              <span className="cs-d-muted">Original verdict preserved</span>
            </div>
            <ul className="cs-d-replay-list">
              {replayHistory.map((item, i) => {
                const label = 'Replay #' + (replayHistory.length - i);
                return (
                  <li key={item.id || i} className="cs-d-replay-item">
                    <div className="cs-d-replay-row">
                      <strong>{label}</strong>
                      <StatusBadge status={item.status} />
                      <span className="cs-d-muted mono">{formatDuration(item.durationMs)}</span>
                      {item.id && !!resolveArtifacts(item.artifacts, run.id).length && (
                        <button type="button" className="live-btn live-btn-sm" aria-label={label + ' media'}
                          onClick={() => viewMedia(item.id)}><ImageIcon size={13} /> Media</button>
                      )}
                    </div>
                    {item.summary && <div className="cs-d-replay-note">{item.summary}</div>}
                  </li>
                );
              })}
              <li className="cs-d-replay-item cs-d-replay-row">
                <strong>Original run</strong><StatusBadge status={testCase.status} />
                <button type="button" className="live-btn live-btn-sm" onClick={() => setSection('Overview')}>View result</button>
              </li>
            </ul>
          </section>
        )}

        {(section === 'Media' || (section === 'Overview' && isBrowser && image)) && (
          <section className="cs-d-media" aria-label="Recorded evidence">
            {recording && <div className="cs-d-replay-row">
              <strong>Replay #{replayHistory.length - replayHistory.indexOf(recording)}</strong>
              <StatusBadge status={recording.status} />
              <button className="live-btn live-btn-sm" onClick={() => viewMedia()}>Original run</button>
            </div>}
            {!recording && failedNavigation && <p className="cs-d-muted">Navigation failed before the page loaded. The capture may be blank. Check the URL and certificate, then choose Reproduce.</p>}
            {!image && !video && !trace && <p className="cs-d-muted">No capture available for this test.</p>}
            <div className="cs-d-media-bar">
              {(image || video) && <div className="live-seg">
                {image && <button type="button" className="live-seg-btn" data-media="image"
                  aria-pressed={mediaMode === 'image'} onClick={() => setMediaMode('image')}>
                  <ImageIcon size={13} /> Screenshot
                </button>}
                {video && <button type="button" className="live-seg-btn" data-media="video"
                  aria-pressed={mediaMode === 'video'} onClick={() => setMediaMode('video')}>
                  <Film size={13} /> Video
                </button>}
              </div>}
              {trace && <a className="live-btn live-btn-sm" href={trace} download={traceArtifact?.fileName || 'trace.zip'}>
                <Download size={13} /> Trace
              </a>}
            </div>
            {mediaMode === 'video' && video ? (
              videoErrorSrc === video ? (
                <div className="cs-d-video-fallback">
                  Recorded video cannot be decoded inline.
                  <a className="live-btn live-btn-sm" href={video} download={videoArtifact?.fileName || 'video.webm'}>Download video</a>
                </div>
              ) : (
                <div className="cs-d-video-wrap">
                  <video key={video} controls playsInline preload="metadata" src={video} onError={() => setVideoErrorSrc(video)} />
                </div>
              )
            ) : image && (imageErrorSrc === image ? (
              <div className="cs-d-video-fallback">
                Screenshot unavailable.
                <a className="live-btn live-btn-sm" href={image} download={shotArtifact?.fileName || 'screenshot.png'}>Download image</a>
              </div>
            ) : (
              <button type="button" className="cs-d-shot-btn" data-testid="detail-shot-open" aria-label="Zoom screenshot"
                onClick={() => openLightbox(image, testCase.caseId + ' screenshot')}>
                <img key={image} alt="Case screenshot" src={image} onError={() => setImageErrorSrc(image)} />
                <span className="cs-d-shot-zoom"><ZoomIn size={12} />Zoom</span>
              </button>
            ))}
          </section>
        )}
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
