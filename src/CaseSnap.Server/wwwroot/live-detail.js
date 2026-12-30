const esc = value => String(value ?? '').replace(/[&<>"']/g, c => ({
  '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;'
})[c]);
const seconds = ms => ((ms || 0) / 1000).toFixed(1) + 's';
const active = status => ['Queued', 'Running', 'Paused', 'Stopping'].includes(status);
const tone = status => ({ Failed: 'red', Blocked: 'amber', Passed: 'green', Running: 'blue' })[status] || '';
const badge = status => `<span class="cs-d-status" data-tone="${tone(status)}"><span class="cs-d-status-dot"></span>${esc(status)}</span>`;

function safeUrl(value) {
  if (!value) return '';
  try {
    const url = new URL(value, location.origin);
    if (url.origin === location.origin && /^\/api\/(?:artifacts\/|runs\/[^/]+\/evidence\/artifacts\/[^/]+\/content$)/.test(url.pathname))
      return url.pathname;
  } catch { /* Ignore malformed artifact references. */ }
  return '';
}

function mediaLinks(artifacts = []) {
  return artifacts.filter(a => !a.isDeleted).map(a => {
    const url = safeUrl(a.url || a.contentUrl);
    return url ? `<a class="cs-d-btn cs-d-btn-sm" href="${esc(url)}" download="${esc(a.fileName)}">${esc(a.fileName || a.kind)}</a>` : '';
  }).join('');
}

function viewShot(src) {
  const dialog = document.createElement('dialog');
  dialog.className = 'cs-d-dialog';
  dialog.setAttribute('aria-label', 'Screenshot viewer');
  dialog.innerHTML = `<header class="cs-d-dlg-head"><strong>Screenshot</strong>
    <div class="cs-d-dlg-tools">${['fit','100','150','200'].map(n =>
      `<button type="button" class="cs-d-btn cs-d-btn-sm" data-zoom-set="${n}">${n === 'fit' ? 'Fit' : n+'%'}</button>`
    ).join('')}<button class="cs-d-icon-btn" aria-label="Close viewer" data-dlg-close>✕</button></div></header>
    <div class="cs-d-dlg-stage"><img class="cs-d-dlg-img" data-zoom="fit" src="${esc(src)}" alt="Full screenshot"></div>`;
  dialog.onclick = e => {
    if (e.target.hasAttribute('data-dlg-close') || e.target === dialog) dialog.close();
    if (e.target.dataset.zoomSet) dialog.querySelector('img').dataset.zoom = e.target.dataset.zoomSet;
  };
  dialog.onclose = () => dialog.remove();
  document.body.append(dialog);
  dialog.showModal();
  return dialog;
}

export function mountLiveDetail({root, run, item, autoReproduce, close, refresh}) {
  const controller = new AbortController();
  const {signal} = controller;
  const browser = item.type.toLowerCase() === 'browser';
  const endpoint = '/api/runs/' + encodeURIComponent(run.id) + '/cases/' + encodeURIComponent(item.id) + '/reproduce';
  const raw = item.raw || {};
  const last = raw.attempts?.at(-1) || raw;
  const artifacts = item.artifacts || last.artifacts || [];
  const find = kind => {
    const file = artifacts.find(a => a.kind === kind && !a.isDeleted);
    return safeUrl(file?.contentUrl || file?.url);
  };
  const image = safeUrl(item.image) || find('screenshot');
  const video = safeUrl(item.video) || find('video');
  const trace = safeUrl(item.trace) || find('trace');
  const steps = [...raw.steps || [], ...raw.assertions || []];
  const failure = item.error || last.failedStep;
  const canReplay = browser && ['Failed','Blocked','Passed','Cancelled','Flaky'].includes(item.status);
  const details = [last.summary, last.failedStep, ...(last.diagnostics || [])].filter(Boolean).join('\n');
  const downloads = mediaLinks(artifacts);
  let timer, viewer, pending = false, wasActive = false, sequence = 0;
  root.innerHTML = `<div class="cs-d">
    <header class="cs-d-head">
      <div class="cs-d-head-top"><div class="cs-d-id-row"><span class="cs-d-id">${esc(item.id)}</span>
        <span class="cs-d-tag">${esc(item.type)}</span>${badge(item.status)}</div>
        <button class="cs-d-icon-btn" data-testid="detail-close" aria-label="Close detail panel">✕</button></div>
      <h2 class="cs-d-title">${esc(item.name)}</h2>
      <div class="cs-d-meta">${[run.ticket, run.url, item.duration].filter(Boolean).map(esc).join(' · ')}</div>
    </header>
    <div class="cs-d-body">
      ${failure ? `<div class="cs-d-reason" data-tone="${tone(item.status)}"><div class="cs-d-reason-body"><div class="cs-d-reason-title">${esc(failure)}</div></div></div>` : ''}
      <div class="cs-d-actions">
        ${canReplay ? '<button class="cs-d-btn cs-d-btn-primary" data-action="start" data-testid="reproduce" title="Watch this case run in a new browser window">▷ Reproduce</button>' : ''}
        ${failure ? '<button class="cs-d-btn" data-copy>Copy error</button>' : ''}
        ${downloads ? `<details class="cs-d-overflow-wrap"><summary class="cs-d-icon-btn" aria-label="Download evidence">•••</summary><div class="cs-d-menu cs-d-menu-right">${downloads}</div></details>` : ''}
      </div>
      <div data-live aria-live="polite" hidden></div>
      ${image || video || trace ? `<section class="cs-d-media" aria-label="Evidence">
        <div class="cs-d-media-bar">
          <div class="cs-d-seg">${image && video ? '<button data-media="image" aria-pressed="true" class="cs-d-seg-btn">Screenshot</button><button data-media="video" aria-pressed="false" class="cs-d-seg-btn">Video</button>' : image ? 'Screenshot' : video ? 'Video' : ''}</div>
          ${trace ? `<a class="cs-d-btn cs-d-btn-sm" download="trace.zip" href="${esc(trace)}">Trace ↗</a>` : ''}
        </div><div data-viewer></div></section>` : ''}
      <div data-history hidden></div>
      <div class="cs-d-diff">
        ${[['Expected',raw.expected || last.expected],['Actual',last.actual || last.summary]].filter(([,v])=>v).map(([label,value])=>
          `<div class="cs-d-diff-row ${label === 'Actual' && failure ? 'cs-d-diff-row-warn' : ''}"><div class="cs-d-diff-label">${label}</div><div class="cs-d-diff-val">${esc(value)}</div></div>`).join('')}
      </div>
      <div class="cs-d-sections">
        ${steps.length || last.reproduction ? `<details class="cs-d-details"><summary>Test steps ▾</summary><div class="cs-d-details-body">
          ${steps.length ? `<ol>${steps.map(s => `<li>${esc(s.title || s.action)} ${esc(s.target || s.locator || s.pageId)}</li>`).join('')}</ol>` : `<pre class="cs-d-pre">${esc(last.reproduction.split(' -> ').join('\n'))}</pre>`}
        </div></details>` : ''}
        <details class="cs-d-details" data-sec="technical"><summary data-testid="technical">Technical details ▾</summary>
          <div class="cs-d-details-body"><pre class="cs-d-pre">${esc([run.id, last.source || raw.source, details].filter(Boolean).join('\n'))}</pre></div>
        </details>
      </div>
    </div></div>`;
  const live = root.querySelector('[data-live]');
  const history = root.querySelector('[data-history]');
  const start = root.querySelector('[data-action=start]');
  function showMedia(mode) {
    root.querySelectorAll('[data-media]').forEach(b => b.setAttribute('aria-pressed', b.dataset.media === mode));
    root.querySelector('[data-viewer]').innerHTML = mode === 'video'
      ? `<div class="cs-d-video-wrap"><video controls playsinline muted preload="metadata" src="${esc(video)}"></video></div>`
      : `<button class="cs-d-shot-btn" data-testid="detail-shot-open" aria-label="Zoom screenshot"><img alt="Case screenshot" src="${esc(image)}"></button>`;
  }
  if (image || video) showMedia(image ? 'image' : 'video');

  function renderReplay(state) {
    const running = active(state.status);
    const paused = state.status === 'Paused';
    const action = paused ? 'resume' : 'pause';
    live.hidden = !running;
    start.disabled = running;
    live.innerHTML = running ? `<section class="cs-d-repro-live" data-testid="repro-live" data-paused="${paused}">
      <div class="cs-d-repro-head"><div class="cs-d-repro-title"><span class="cs-d-pulse"></span>${esc(state.status)} · ${esc(state.step)}/${esc(state.totalSteps)}</div>
      <span class="cs-d-mono">${seconds(state.elapsedMs)}</span></div>
      <div class="cs-d-repro-bar"><div class="cs-d-repro-fill" style="width:${100*state.step/Math.max(1,state.totalSteps)}%"></div></div>
      <div class="cs-d-repro-current">${esc(state.stepLabel)}</div>
      ${state.status === 'Stopping' ? '' : `<div class="cs-d-repro-controls">
        <button class="cs-d-btn cs-d-btn-sm" data-action="${action}" data-testid="repro-${action}">${paused ? 'Resume' : 'Pause'}</button>
        <button class="cs-d-btn cs-d-btn-sm cs-d-btn-danger" data-action="stop" data-testid="repro-stop">Stop</button></div>`}
      </section>` : '';
    history.hidden = !state.history?.length;
    if (!history.hidden) history.innerHTML = `<section class="cs-d-replays">
      <div class="cs-d-replays-head">Diagnostic replays <span class="cs-d-muted">Original verdict preserved</span></div>
      <ul class="cs-d-replay-list">${state.history.map(h => `<li class="cs-d-replay-item">
        <div class="cs-d-replay-row">${badge(h.status)} ${seconds(h.durationMs)} ${mediaLinks(h.artifacts)}</div>
        <div class="cs-d-replay-note">${esc(h.summary)}</div></li>`).join('')}</ul></section>`;
    if (running) timer = setTimeout(() => request(), 600);
    const completed = wasActive && !running;
    wasActive = running;
    if (completed) refresh?.();
  }

  async function request(action) {
    if (signal.aborted || pending) return;
    clearTimeout(timer);
    const key = ++sequence;
    if (action) pending = true;
    start.disabled = true;
    try {
      const response = await fetch(endpoint, action ? {
        method:'POST', headers:{'Content-Type':'application/json','X-CaseSnap':'1'}, body:JSON.stringify({action}), signal
      } : {signal, cache:'no-store'});
      const data = await response.json();
      if (key !== sequence || signal.aborted) return;
      if (response.status === 409 && action === 'start') {
        pending = false;
        await request();
        if (!wasActive && !signal.aborted) throw new Error(data.error);
        return;
      }
      if (!response.ok) throw new Error(data.error || 'Cannot read replay status.');
      renderReplay(data);
    } catch (err) {
      if (key !== sequence || signal.aborted) return;
      live.hidden = false;
      live.textContent = err.message;
      start.disabled = false;
      if (wasActive) timer = setTimeout(() => request(), 1500);
    } finally {
      if (key === sequence) pending = false;
    }
  }
  root.addEventListener('click', e => {
    const b = e.target.closest('button');
    if (!b) return;
    if (b.dataset.action) request(b.dataset.action);
    else if (b.hasAttribute('data-copy')) navigator.clipboard?.writeText(failure);
    else if (b.dataset.media) showMedia(b.dataset.media);
    else if (b.dataset.testid === 'detail-shot-open') viewer = viewShot(image);
    else if (b.dataset.testid === 'detail-close') close();
  }, {signal});
  if (canReplay) request(autoReproduce ? 'start' : null);
  return () => {
    controller.abort();
    clearTimeout(timer);
    viewer?.close();
    root.querySelector('video')?.pause();
  };
}
