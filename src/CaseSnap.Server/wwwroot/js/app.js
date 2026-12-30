(function () {
  "use strict";

  const Api = window.CaseSnapApi;
  const POLL_INTERVAL_MS = 2000;
  const SAMPLE_PROMPT = "Use casesnap-mcp to test ticket AUTH-123 on http://localhost:5173, generate test cases, and collect evidence.";

  const state = {
    embedded: detectEmbedded(),
    online: false,
    runs: [],
    activeRunId: "",
    activeRun: null,
    screen: "pipeline", // "pipeline" | "evidence"
    selectedStageKey: "",
    selectedCaseId: "",
    selectedAttemptNum: null,
    sidebarFilter: "",
    pipelineFilters: {
      search: "",
      type: "",
      status: "",
      ac: ""
    },
    evidenceSearch: "",
    savedPipelineScrollTop: 0,
    wrappedArtifacts: new Set(),
    update: null,
    updateClaimed: false,
    tabId: Api.makeRequestId("ui-tab"),
    agentPromptText: "",
    pollTimer: null,
    pollInFlight: false,
    confirmAcceptHandler: null
  };

  const els = {};
  const $ = (id) => document.getElementById(id);

  function detectEmbedded() {
    try {
      const params = new URLSearchParams(window.location.search);
      if (params.get("embed") === "1" || params.get("embedded") === "1") return true;
      if (window.location.protocol === "ui:") return true;
      return window.self !== window.top;
    } catch (_) {
      return true;
    }
  }

  function escapeHtml(val) {
    return String(val ?? "")
      .replace(/&/g, "&amp;")
      .replace(/</g, "&lt;")
      .replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;")
      .replace(/'/g, "&#39;");
  }

  function formatDuration(ms) {
    const n = Number(ms || 0);
    if (!Number.isFinite(n) || n <= 0) return "—";
    if (n < 1000) return `${Math.round(n)} ms`;
    if (n < 60000) return `${(n / 1000).toFixed(2)} s`;
    const m = Math.floor(n / 60000);
    const s = Math.round((n % 60000) / 1000);
    return `${m}m ${s}s`;
  }

  function formatBytes(bytes) {
    const n = Number(bytes || 0);
    if (!Number.isFinite(n) || n <= 0) return "0 B";
    if (n < 1024) return `${n} B`;
    if (n < 1024 * 1024) return `${(n / 1024).toFixed(1)} KB`;
    return `${(n / (1024 * 1024)).toFixed(2)} MB`;
  }

  function formatTime(iso) {
    if (!iso) return "—";
    const ts = Date.parse(iso);
    if (Number.isNaN(ts)) return String(iso);
    const sec = Math.round((Date.now() - ts) / 1000);
    if (sec < 10) return "just now";
    if (sec < 60) return `${sec}s ago`;
    const min = Math.round(sec / 60);
    if (min < 60) return `${min}m ago`;
    const hr = Math.round(min / 60);
    if (hr < 24) return `${hr}h ago`;
    return `${Math.round(hr / 24)}d ago`;
  }

  function statusBadgeHtml(normStatus, label) {
    return `<span class="status-badge status-${escapeHtml(normStatus || "pending")}">${escapeHtml(label || normStatus || "Pending")}</span>`;
  }

  function showToast(message, variant) {
    const node = document.createElement("div");
    node.className = `toast${variant ? ` is-${variant}` : ""}`;
    node.textContent = message;
    els.toastRegion.appendChild(node);
    window.setTimeout(() => node.remove(), 4000);
  }

  async function copyText(text) {
    if (navigator.clipboard && navigator.clipboard.writeText) {
      await navigator.clipboard.writeText(text);
      return;
    }
    const ta = document.createElement("textarea");
    ta.value = text;
    ta.style.position = "fixed";
    ta.style.opacity = "0";
    document.body.appendChild(ta);
    ta.select();
    document.execCommand("copy");
    ta.remove();
  }

  function formatBrowserStep(step) {
    if (typeof step === "string") return step;
    if (!step || typeof step !== "object") return String(step ?? "");
    const parts = [step.action || "step"];
    if (step.pageId) parts.push(`page:${step.pageId}`);
    if (step.role) parts.push(`role:${step.role}`);
    if (step.locator) parts.push(step.locator);
    if (step.secretRef) parts.push(`[secret:${step.secretRef}]`);
    else if (step.value !== undefined && step.value !== null && step.value !== "") parts.push(`"${step.value}"`);
    if (step.count !== undefined && step.count !== null) parts.push(`count=${step.count}`);
    return parts.join(" ");
  }

  /* Deep URL Routing */
  function parseRouteFromLocation() {
    const url = new URL(window.location.href);
    const params = url.searchParams;
    const path = url.pathname.replace(/\/+$/, "") || "/";

    let ticketId = "";
    let runId = params.get("runId") || "";
    let screen = params.get("view") || params.get("screen") || "";
    const projectId = params.get("projectId") || "";
    const caseId = params.get("case") || params.get("caseId") || "";
    const attemptRaw = params.get("attempt");
    const attemptNum = attemptRaw && /^\d+$/.test(attemptRaw) ? Number(attemptRaw) : null;
    const attemptId = attemptRaw && !/^\d+$/.test(attemptRaw) ? attemptRaw : "";

    const fullEv = path.match(/^\/runs\/([^/]+)\/([^/]+)\/evidence$/i);
    const fullRun = path.match(/^\/runs\/([^/]+)\/([^/]+)(?:\/pipeline)?$/i);
    const shortTicket = path.match(/^\/runs\/([^/]+)$/i);

    if (fullEv) {
      ticketId = decodeURIComponent(fullEv[1]);
      runId = decodeURIComponent(fullEv[2]);
      screen = "evidence";
    } else if (fullRun) {
      ticketId = decodeURIComponent(fullRun[1]);
      runId = decodeURIComponent(fullRun[2]);
      if (!screen) screen = "pipeline";
    } else if (shortTicket) {
      ticketId = decodeURIComponent(shortTicket[1]);
      if (!screen) screen = "pipeline";
    }

    return {
      ticketId,
      runId,
      projectId,
      screen: screen === "evidence" ? "evidence" : "pipeline",
      caseId,
      attemptNum,
      attemptId,
      openUpdate: url.hash === "#update" || params.get("update") === "1"
    };
  }

  function buildDeepPath(run, screen, caseId, attemptNum, includeEmbed) {
    if (!run) return "/";
    const ticket = encodeURIComponent(run.ticketId || "run");
    const rid = encodeURIComponent(run.runId);
    const params = new URLSearchParams();
    if (screen === "evidence") {
      if (caseId) params.set("case", caseId);
      if (attemptNum) params.set("attempt", String(attemptNum));
    }
    if (includeEmbed && state.embedded) {
      params.set("embed", "1");
    }
    const basePath = screen === "evidence" ? `/runs/${ticket}/${rid}/evidence` : `/runs/${ticket}/${rid}`;
    const qs = params.toString();
    return qs ? `${basePath}?${qs}` : basePath;
  }

  function syncBrowserUrl(replace) {
    if (!state.activeRun || window.location.protocol === "ui:") return;
    const nextPath = buildDeepPath(
      state.activeRun,
      state.screen,
      state.selectedCaseId,
      state.selectedAttemptNum,
      true
    );
    try {
      const current = `${window.location.pathname}${window.location.search}`;
      if (current !== nextPath) {
        if (replace) window.history.replaceState({}, "", nextPath);
        else window.history.pushState({}, "", nextPath);
      }
    } catch (_) {}
    updateEmbedLocalLink();
  }

  function updateEmbedLocalLink() {
    if (!state.embedded) {
      els.embedOpenLocal.hidden = true;
      return;
    }
    els.embedOpenLocal.hidden = false;
    const localPath = buildDeepPath(
      state.activeRun,
      state.screen,
      state.selectedCaseId,
      state.selectedAttemptNum,
      false
    );
    const origin = Api.API_BASE || window.location.origin;
    els.embedOpenLocal.href = `${origin}${localPath}`;
  }

  /* Theme */
  function toggleTheme() {
    const current = document.documentElement.getAttribute("data-theme") === "light" ? "light" : "dark";
    const next = current === "dark" ? "light" : "dark";
    document.documentElement.setAttribute("data-theme", next);
    try {
      localStorage.setItem("casesnap-theme", next);
    } catch (_) {}
  }

  /* Helpers */
  function activeArtifactCount(run) {
    if (!run) return 0;
    return run.cases.reduce(
      (sum, c) => sum + c.attempts.reduce((aSum, att) => aSum + att.artifacts.filter((a) => !a.isDeleted).length, 0),
      0
    );
  }

  function findDefaultCaseId(run) {
    if (!run || run.cases.length === 0) return "";
    if (run.defaultCaseId && run.cases.some((c) => c.caseId === run.defaultCaseId)) {
      return run.defaultCaseId;
    }
    const firstFail = run.cases.find((c) => c.status === "failed");
    return (firstFail || run.cases[0]).caseId;
  }

  function resolveAttemptForCase(caseItem, preferredNum, preferredId) {
    const attempts = caseItem && Array.isArray(caseItem.attempts) ? caseItem.attempts : [];
    if (attempts.length === 0) return null;
    if (preferredId) {
      const byId = attempts.find((a) => a.attemptId === preferredId);
      if (byId) return byId;
    }
    if (Number.isFinite(preferredNum)) {
      const byNum = attempts.find((a) => a.attemptNumber === preferredNum);
      if (byNum) return byNum;
    }
    return attempts[attempts.length - 1];
  }

  function getFilteredPipelineCases(run) {
    if (!run) return [];
    const search = state.pipelineFilters.search.trim().toLowerCase();
    const typeFilter = state.pipelineFilters.type;
    const statusFilter = state.pipelineFilters.status;
    const acFilter = state.pipelineFilters.ac;

    return run.cases.filter((c) => {
      if (typeFilter && c.type !== typeFilter) return false;
      if (statusFilter && c.status !== statusFilter) return false;
      if (acFilter && !(c.acIds || []).includes(acFilter)) return false;
      if (search) {
        const hay = [
          c.caseId, c.title, c.expected, c.summary, c.pageId, c.externalTestId, ...(c.acIds || [])
        ].join(" ").toLowerCase();
        if (!hay.includes(search)) return false;
      }
      return true;
    });
  }

  /* Navigation & Scroll Restoration */
  function setScreen(nextScreen, options) {
    const opts = options || {};
    const target = nextScreen === "evidence" ? "evidence" : "pipeline";

    if (state.screen === "pipeline" && target === "evidence") {
      state.savedPipelineScrollTop = els.mainContent.scrollTop;
    }

    state.screen = target;
    const isPipeline = target === "pipeline";

    els.navPipeline.classList.toggle("is-active", isPipeline);
    els.navEvidence.classList.toggle("is-active", !isPipeline);
    if (isPipeline) {
      els.navPipeline.setAttribute("aria-current", "page");
      els.navEvidence.removeAttribute("aria-current");
    } else {
      els.navEvidence.setAttribute("aria-current", "page");
      els.navPipeline.removeAttribute("aria-current");
    }
    document.querySelectorAll("[data-embed-screen]").forEach((btn) => {
      btn.classList.toggle("is-active", btn.dataset.embedScreen === target);
    });

    if (!isPipeline && state.activeRun) {
      if (opts.caseId) {
        state.selectedCaseId = opts.caseId;
      } else if (!state.selectedCaseId || !state.activeRun.cases.some((c) => c.caseId === state.selectedCaseId)) {
        state.selectedCaseId = findDefaultCaseId(state.activeRun);
      }
      const c = state.activeRun.cases.find((item) => item.caseId === state.selectedCaseId);
      const att = resolveAttemptForCase(c, opts.attemptNum ?? state.selectedAttemptNum, opts.attemptId);
      state.selectedAttemptNum = att ? att.attemptNumber : null;
    }

    renderActiveView();
    if (!opts.skipUrlSync) {
      syncBrowserUrl(Boolean(opts.replaceUrl));
    }

    if (isPipeline && opts.restoreScroll) {
      window.requestAnimationFrame(() => {
        els.mainContent.scrollTop = state.savedPipelineScrollTop || 0;
      });
    } else if (!isPipeline) {
      els.mainContent.scrollTop = 0;
    }

    closeMobileSidebar();
  }

  function openCaseEvidence(caseId, attemptNum) {
    const c = state.activeRun && state.activeRun.cases.find((item) => item.caseId === caseId);
    const att = resolveAttemptForCase(c, attemptNum, null);
    setScreen("evidence", {
      caseId,
      attemptNum: att ? att.attemptNumber : null
    });
  }

  /* Agent Action Banner (Honest Unit Stop / Retry) */
  function showAgentActionBanner(tag, message, promptText) {
    state.agentPromptText = promptText || message;
    els.agentActionTag.textContent = tag;
    els.agentActionText.textContent = message;
    els.agentActionBanner.hidden = false;
  }

  function hideAgentActionBanner() {
    els.agentActionBanner.hidden = true;
    state.agentPromptText = "";
  }

  /* Rendering */
  function renderConnectionStatus() {
    els.connectionDot.className = `status-dot ${state.online ? "is-online" : "is-failed"}`;
    els.connectionLabel.textContent = state.online ? "Connected" : "Offline";
    els.btnReconnect.hidden = state.online;
    els.offlineBanner.hidden = state.online;
  }

  function renderSidebarRuns() {
    const query = state.sidebarFilter.trim().toLowerCase();
    const filtered = state.runs.filter((r) => {
      if (!query) return true;
      return `${r.ticketId} ${r.runId} ${r.title} ${r.projectId}`.toLowerCase().includes(query);
    });

    els.sidebarRunList.innerHTML = "";
    if (filtered.length === 0) {
      els.sidebarRunList.innerHTML = `<div class="run-list-empty">${state.runs.length === 0 ? "No runs recorded" : "No matching runs"}</div>`;
    } else {
      filtered.forEach((run) => {
        const selected = run.runId === state.activeRunId;
        const norm = Api.normalizeStatus(run.verdict && run.verdict !== "Pending" ? run.verdict : run.status);
        const btn = document.createElement("button");
        btn.type = "button";
        btn.className = `run-item${selected ? " is-selected" : ""}`;
        btn.setAttribute("role", "option");
        btn.setAttribute("aria-selected", String(selected));
        btn.innerHTML = `
          <div class="run-item-top">
            <span class="status-dot is-${escapeHtml(norm)}" aria-hidden="true"></span>
            <span class="run-item-ticket">${escapeHtml(run.ticketId || run.runId)}</span>
            <span class="run-item-id">${escapeHtml(run.runId)}</span>
            <span class="run-item-counts">
              <span class="c-pass">${Number(run.passedCases ?? 0)}P</span>
              <span class="c-fail">${Number(run.failedCases ?? 0)}F</span>
            </span>
          </div>
          <div class="run-item-title">${escapeHtml(run.title || run.runId)}</div>
        `;
        btn.addEventListener("click", () => selectRun(run.runId, { screen: state.screen }));
        els.sidebarRunList.appendChild(btn);
      });
    }

    els.topbarRunSelect.innerHTML = "";
    if (state.runs.length === 0) {
      const opt = document.createElement("option");
      opt.value = "";
      opt.textContent = "No runs";
      els.topbarRunSelect.appendChild(opt);
      els.topbarRunSelect.disabled = true;
    } else {
      els.topbarRunSelect.disabled = false;
      state.runs.forEach((run) => {
        const opt = document.createElement("option");
        opt.value = run.runId;
        opt.textContent = `${run.ticketId || "RUN"} · ${run.runId} — ${run.title || ""}`;
        if (run.runId === state.activeRunId) opt.selected = true;
        els.topbarRunSelect.appendChild(opt);
      });
    }
  }

  function renderTopbarRunState() {
    const run = state.activeRun;
    if (!run) {
      els.activeRunBadge.hidden = true;
      els.livePollIndicator.hidden = true;
      els.btnStopRun.hidden = true;
      els.btnFinishRun.hidden = true;
      els.evidenceIncompleteBanner.hidden = true;
      els.navPipelineCount.textContent = "0";
      els.navEvidenceCount.textContent = "0";
      updateEmbedLocalLink();
      return;
    }

    els.activeRunBadge.hidden = false;
    els.activeRunBadge.className = `status-badge status-${run.status}`;
    els.activeRunBadge.textContent = run.verdictRaw && run.verdictRaw !== "Pending"
      ? `${run.statusRaw} · ${run.verdictRaw}`
      : run.statusRaw;

    const active = !run.isTerminal;
    els.livePollIndicator.hidden = !active;
    els.btnStopRun.hidden = !active;
    els.btnFinishRun.hidden = !active;
    els.evidenceIncompleteBanner.hidden = !run.evidenceIncomplete;

    els.navPipelineCount.textContent = String(run.cases.length);
    els.navEvidenceCount.textContent = String(activeArtifactCount(run));
    updateEmbedLocalLink();
  }

  function renderActiveView() {
    renderTopbarRunState();

    if (!state.activeRun) {
      els.emptyState.hidden = false;
      els.screenPipeline.hidden = true;
      els.screenEvidence.hidden = true;
      return;
    }

    els.emptyState.hidden = true;
    if (state.screen === "pipeline") {
      els.screenPipeline.hidden = false;
      els.screenEvidence.hidden = true;
      renderPipelineView(state.activeRun);
    } else {
      els.screenPipeline.hidden = true;
      els.screenEvidence.hidden = false;
      renderEvidenceView(state.activeRun);
    }
  }

  function renderPipelineView(run) {
    els.runIdPill.textContent = run.runId;
    els.pipelineHeading.textContent = run.ticketId ? `${run.ticketId} · ${run.title}` : run.title;

    const metaBits = [];
    if (run.projectId) metaBits.push(`<span class="meta-item">Project <code>${escapeHtml(run.projectId)}</code></span>`);
    if (run.environment) metaBits.push(`<span class="meta-item">Env <code>${escapeHtml(run.environment)}</code></span>`);
    if (run.revision) metaBits.push(`<span class="meta-item">Rev <code>${escapeHtml(run.revision)}</code></span>`);
    metaBits.push(`<span class="meta-item">Duration <code>${escapeHtml(formatDuration(run.durationMs))}</code></span>`);
    metaBits.push(`<span class="meta-item">Updated <code>${escapeHtml(formatTime(run.updatedAt))}</code></span>`);
    els.runMetaRow.innerHTML = metaBits.join("");

    // Real progress & AC counts
    const p = run.progress;
    if (!run.planLocked) {
      const currentStage = run.steps.find((s) => s.status === "running") || run.steps[0];
      els.metricProgressValue.textContent = currentStage ? currentStage.label : run.statusRaw;
      els.metricProgressBar.innerHTML = `<span class="seg-running" style="width:35%"></span>`;
      els.metricProgressSub.textContent = "Planning test cases — totals lock when plan is registered";
    } else {
      const total = Math.max(0, p.totalCases);
      const pct = (n) => (total > 0 ? (n / total) * 100 : 0);
      els.metricProgressValue.innerHTML = `${p.completedCases}/${total} completed ${statusBadgeHtml(run.status, run.verdictRaw !== "Pending" ? run.verdictRaw : run.statusRaw)}`;
      els.metricProgressBar.innerHTML = `
        <span class="seg-passed" style="width:${pct(p.passedCases)}%"></span>
        <span class="seg-failed" style="width:${pct(p.failedCases)}%"></span>
        <span class="seg-blocked" style="width:${pct(p.blockedCases)}%"></span>
        <span class="seg-running" style="width:${pct(p.pendingCases)}%"></span>
      `;
      els.metricProgressSub.textContent = p.failedCases > 0
        ? `${p.failedCases} failed — completed runs with failures stay Failed`
        : (run.isTerminal ? `Run ${run.statusRaw}` : `${p.pendingCases} remaining`);
    }

    els.metricAcValue.textContent = `${p.acPassed}/${p.acTotal} AC passed`;
    els.metricAcSub.textContent = p.uncoveredAcIds && p.uncoveredAcIds.length > 0
      ? `Uncovered: ${p.uncoveredAcIds.join(", ")}`
      : (p.acTotal > 0 ? "All acceptance criteria mapped" : "No ACs attached");

    els.metricResultCounts.innerHTML = `
      <span class="c-pass">${p.passedCases} pass</span>
      <span class="c-fail">${p.failedCases} fail</span>
      <span>${p.blockedCases} blocked</span>
      <span>${p.pendingCases} open</span>
    `;
    els.metricTypeCounts.textContent = `${p.browserCases} browser · ${p.unitCases} unit`;

    // 7 Pipeline stages
    els.stagesMeta.textContent = `seq #${run.seq}`;
    els.stagesGrid.innerHTML = "";
    run.steps.forEach((stage, i) => {
      const selected = state.selectedStageKey === stage.key;
      const btn = document.createElement("button");
      btn.type = "button";
      btn.className = `stage-card${selected ? " is-selected" : ""}`;
      btn.setAttribute("role", "listitem");
      btn.setAttribute("data-testid", "stage-item");
      btn.setAttribute("aria-pressed", String(selected));
      btn.innerHTML = `
        <div class="stage-top">
          <span class="stage-num">0${i + 1}</span>
          <span class="status-dot is-${escapeHtml(stage.status)}" aria-hidden="true"></span>
        </div>
        <div class="stage-label">${escapeHtml(stage.label)}</div>
        <div class="stage-summary">${escapeHtml(stage.summary || stage.statusRaw)}</div>
      `;
      btn.addEventListener("click", () => {
        state.selectedStageKey = selected ? "" : stage.key;
        renderPipelineView(run);
      });
      els.stagesGrid.appendChild(btn);
    });

    if (state.selectedStageKey) {
      const stage = run.steps.find((s) => s.key === state.selectedStageKey);
      els.acDrawer.hidden = false;
      const acItems = (run.acceptanceCriteria || [])
        .map((ac) => `<li><span class="tag-pill">${escapeHtml(ac.id)}</span><span>${escapeHtml(ac.description)}</span></li>`)
        .join("");
      els.acDrawer.innerHTML = `
        <div class="panel-head-left">
          <strong>${escapeHtml(stage ? stage.label : "")}</strong>
          ${stage ? statusBadgeHtml(stage.status, stage.statusRaw) : ""}
          <span class="panel-meta">${escapeHtml(stage ? stage.summary : "")}</span>
        </div>
        ${acItems ? `<ul class="ac-list">${acItems}</ul>` : ""}
      `;
    } else {
      els.acDrawer.hidden = true;
    }

    // Populate AC filter options preserving current selection
    const acIds = Array.from(new Set([
      ...(run.acceptanceCriteria || []).map((a) => a.id),
      ...run.cases.flatMap((c) => c.acIds || [])
    ]));
    const prevAc = state.pipelineFilters.ac;
    els.filterAc.innerHTML = `<option value="">All ACs</option>` + acIds
      .map((id) => `<option value="${escapeHtml(id)}"${id === prevAc ? " selected" : ""}>${escapeHtml(id)}</option>`)
      .join("");
    els.filterSearch.value = state.pipelineFilters.search;
    els.filterType.value = state.pipelineFilters.type;
    els.filterStatus.value = state.pipelineFilters.status;

    const hasFilters = Boolean(
      state.pipelineFilters.search || state.pipelineFilters.type || state.pipelineFilters.status || state.pipelineFilters.ac
    );
    els.btnResetFilters.hidden = !hasFilters;

    const filteredCases = getFilteredPipelineCases(run);
    els.casesCountMeta.textContent = `${filteredCases.length} of ${run.cases.length}`;
    els.casesTbody.innerHTML = "";

    if (filteredCases.length === 0) {
      els.casesEmpty.hidden = false;
      return;
    }
    els.casesEmpty.hidden = true;

    filteredCases.forEach((c) => {
      const latest = resolveAttemptForCase(c, null, null);
      const artCount = c.attempts.reduce((sum, a) => sum + a.artifacts.filter((x) => !x.isDeleted).length, 0);
      const tr = document.createElement("tr");
      tr.setAttribute("data-case-row", c.caseId);

      const actionBtnHtml = c.type === "browser"
        ? `<button type="button" class="btn btn-xs btn-secondary" data-retry-case="${escapeHtml(c.caseId)}">Retry</button>`
        : `<button type="button" class="btn btn-xs btn-ghost" data-ask-agent-retry="${escapeHtml(c.caseId)}">Ask agent</button>`;

      tr.innerHTML = `
        <td>${statusBadgeHtml(c.status, c.statusRaw)}</td>
        <td>
          <div class="case-main">
            <div class="case-headline">
              <span class="case-id">${escapeHtml(c.caseId)}</span>
              <span class="case-title">${escapeHtml(c.title)}</span>
            </div>
            <div class="case-snippet">${escapeHtml((latest && (latest.failedStep || latest.summary)) || c.expected)}</div>
          </div>
        </td>
        <td>
          <div class="cell-pills">
            <span class="type-pill is-${c.type === "browser" ? "browser" : "unit"}">${escapeHtml(c.type)}</span>
            <span class="source-pill${c.type === "unit" ? " is-agent" : ""}">${escapeHtml(c.source)}</span>
          </div>
        </td>
        <td>
          <div class="cell-pills">
            ${(c.acIds || []).map((id) => `<span class="tag-pill">${escapeHtml(id)}</span>`).join("") || '<span class="panel-meta">—</span>'}
          </div>
        </td>
        <td class="mono-cell">#${c.attempts.length || 1} &middot; ${artCount}f</td>
        <td class="mono-cell">${escapeHtml(formatDuration(c.durationMs))}</td>
        <td class="col-right">${actionBtnHtml}</td>
      `;

      tr.addEventListener("click", (e) => {
        if (e.target.closest("button")) return;
        openCaseEvidence(c.caseId, latest ? latest.attemptNumber : null);
      });

      const retryBtn = tr.querySelector("[data-retry-case]");
      if (retryBtn) {
        retryBtn.addEventListener("click", (e) => {
          e.stopPropagation();
          handleRetryBrowserCase(c.caseId);
        });
      }

      const askBtn = tr.querySelector("[data-ask-agent-retry]");
      if (askBtn) {
        askBtn.addEventListener("click", (e) => {
          e.stopPropagation();
          promptAgentUnitRetry(run, c);
        });
      }

      els.casesTbody.appendChild(tr);
    });
  }

  function renderEvidenceView(run) {
    els.evidenceRunPill.textContent = `${run.ticketId || "RUN"} · ${run.runId}`;
    const activeFiles = activeArtifactCount(run);
    els.evidenceSummaryMeta.textContent = `${activeFiles} active ${activeFiles === 1 ? "file" : "files"} · ${run.cases.length} cases`;
    els.btnDeleteEvidence.disabled = activeFiles === 0;

    // Sort cases fail-first for quick triage while preserving relative order
    const orderWeight = { failed: 0, blocked: 1, running: 2, pending: 3, cancelled: 4, passed: 5 };
    const sortedCases = [...run.cases].sort((a, b) => (orderWeight[a.status] ?? 9) - (orderWeight[b.status] ?? 9));

    const query = state.evidenceSearch.trim().toLowerCase();
    const visibleCases = sortedCases.filter((c) => {
      if (!query) return true;
      return `${c.caseId} ${c.title} ${c.summary} ${(c.acIds || []).join(" ")}`.toLowerCase().includes(query);
    });

    if (!state.selectedCaseId || !run.cases.some((c) => c.caseId === state.selectedCaseId)) {
      state.selectedCaseId = findDefaultCaseId(run);
    }

    // Populate compact select (for narrow & embedded views)
    els.evidenceCaseSelect.innerHTML = sortedCases.map((c) => `
      <option value="${escapeHtml(c.caseId)}"${c.caseId === state.selectedCaseId ? " selected" : ""}>
        ${escapeHtml(c.caseId)} [${escapeHtml(c.statusRaw)}] — ${escapeHtml(c.title)}
      </option>
    `).join("");

    // Populate left case rail
    els.evidenceCaseList.innerHTML = "";
    visibleCases.forEach((c) => {
      const selected = c.caseId === state.selectedCaseId;
      const artCount = c.attempts.reduce((sum, a) => sum + a.artifacts.filter((x) => !x.isDeleted).length, 0);
      const btn = document.createElement("button");
      btn.type = "button";
      btn.className = `ev-case-btn${c.status === "failed" ? " is-failed" : ""}${selected ? " is-selected" : ""}`;
      btn.setAttribute("role", "option");
      btn.setAttribute("aria-selected", String(selected));
      btn.setAttribute("data-evidence-case", c.caseId);
      btn.innerHTML = `
        <div class="ev-case-top">
          <span class="case-id">${escapeHtml(c.caseId)}</span>
          ${statusBadgeHtml(c.status, c.statusRaw)}
        </div>
        <div class="ev-case-title">${escapeHtml(c.title)}</div>
        <div class="ev-case-foot">
          <span>${escapeHtml(c.type.toUpperCase())} · ${c.attempts.length} att</span>
          <span>${artCount}f</span>
        </div>
      `;
      btn.addEventListener("click", () => {
        state.selectedCaseId = c.caseId;
        const att = resolveAttemptForCase(c, null, null);
        state.selectedAttemptNum = att ? att.attemptNumber : null;
        syncBrowserUrl(false);
        renderEvidenceView(run);
      });
      els.evidenceCaseList.appendChild(btn);
    });

    const activeCase = run.cases.find((c) => c.caseId === state.selectedCaseId) || sortedCases[0];
    if (!activeCase) {
      els.evidenceDetail.innerHTML = `<div class="detail-card"><p class="panel-meta">No cases in this run yet.</p></div>`;
      return;
    }

    const activeAttempt = resolveAttemptForCase(activeCase, state.selectedAttemptNum, null);
    if (activeAttempt) {
      state.selectedAttemptNum = activeAttempt.attemptNumber;
    }

    renderEvidenceDetail(run, activeCase, activeAttempt);
  }

  function renderEvidenceDetail(run, c, att) {
    const attempts = c.attempts || [];
    const artifacts = att ? att.artifacts : [];
    const sourceLabel = (att && att.source) || c.source || (c.type === "unit" ? "Agent reported" : "Playwright");
    const isUnit = c.type === "unit";

    const attemptButtons = attempts.map((a) => {
      const pressed = att && a.attemptNumber === att.attemptNumber;
      return `
        <button type="button"
          class="attempt-pill"
          data-testid="attempt-pill-${a.attemptNumber}"
          data-select-attempt="${a.attemptNumber}"
          aria-pressed="${pressed}">
          <span class="status-dot is-${escapeHtml(a.status)}" aria-hidden="true"></span>
          <span>Attempt #${a.attemptNumber} · ${escapeHtml(a.statusRaw)}</span>
        </button>
      `;
    }).join("");

    const stepItems = [
      ...(c.steps || []).map((s, i) => `<li><span class="step-badge">Step ${i + 1}</span><span>${escapeHtml(formatBrowserStep(s))}</span></li>`),
      ...(c.assertions || []).map((a, i) => `<li><span class="step-badge">Assert ${i + 1}</span><span>${escapeHtml(formatBrowserStep(a))}</span></li>`)
    ].join("");

    const diagLines = (att && att.diagnostics && att.diagnostics.length > 0)
      ? `<pre class="code-block is-wrapped" data-testid="evidence-diagnostics">${escapeHtml(att.diagnostics.join("\n"))}</pre>`
      : `<p class="panel-meta" data-testid="evidence-diagnostics">No filtered diagnostics recorded for this attempt.</p>`;

    const artifactsHtml = artifacts.length === 0
      ? `<p class="panel-meta">${att && att.evidenceState === "Missing"
          ? "Required evidence is missing (browser exited before capture completed)."
          : "No artifacts attached for this attempt."}</p>`
      : `<div class="artifact-list">${artifacts.map((art) => renderArtifactCard(art)).join("")}</div>`;

    const actionBtn = isUnit
      ? `<button type="button" class="btn btn-xs btn-secondary" id="btn-detail-ask-agent">Ask agent to retry</button>`
      : `<button type="button" class="btn btn-xs btn-secondary" id="btn-detail-retry-browser">Retry browser case</button>`;

    els.evidenceDetail.innerHTML = `
      <div class="detail-card">
        <div class="detail-head">
          <div>
            <div class="detail-badges">
              <span class="mono-pill" data-testid="evidence-case-id">${escapeHtml(c.caseId)}</span>
              ${statusBadgeHtml(att ? att.status : c.status, att ? att.statusRaw : c.statusRaw)}
              <span class="type-pill is-${isUnit ? "unit" : "browser"}">${escapeHtml(c.type)}</span>
              <span class="source-pill${isUnit ? " is-agent" : ""}" data-testid="evidence-source-badge">${escapeHtml(sourceLabel)}</span>
              ${(c.acIds || []).map((id) => `<span class="tag-pill">${escapeHtml(id)}</span>`).join("")}
            </div>
            <h2 class="detail-title" data-testid="evidence-case-title">${escapeHtml(c.title)}</h2>
            <div class="run-meta-row">
              ${c.pageId ? `<span class="meta-item">Page <code>${escapeHtml(c.pageId)}</code></span>` : ""}
              ${c.role ? `<span class="meta-item">Role <code>${escapeHtml(c.role)}</code></span>` : ""}
              ${c.externalTestId ? `<span class="meta-item">Test <code>${escapeHtml(c.externalTestId)}</code></span>` : ""}
              <span class="meta-item">Duration <code>${escapeHtml(formatDuration(att ? att.durationMs : c.durationMs))}</code></span>
              <span class="meta-item">Evidence <code>${escapeHtml((att && att.evidenceState) || c.evidenceState)}</code></span>
            </div>
          </div>
          <div>${actionBtn}</div>
        </div>

        ${attempts.length > 0 ? `<div class="attempt-bar" role="group" aria-label="Attempts">${attemptButtons}</div>` : ""}

        <div class="compare-grid">
          <div class="compare-box" data-testid="evidence-expected">
            <span class="section-kicker">Expected</span>
            <p>${escapeHtml((att && att.expected) || c.expected || "—")}</p>
          </div>
          <div class="compare-box${att && att.status === "failed" ? " is-failed" : ""}" data-testid="evidence-actual">
            <span class="section-kicker">Actual</span>
            <p>${escapeHtml((att && (att.actual || att.summary)) || "No outcome recorded yet.")}</p>
          </div>
        </div>

        ${att && att.failedStep ? `<div class="failed-step-box" data-testid="evidence-failed-step"><strong>Failed step:</strong> ${escapeHtml(att.failedStep)}</div>` : ""}
      </div>

      ${(stepItems || (att && att.reproduction)) ? `
        <div class="detail-card" data-testid="evidence-steps">
          <span class="section-kicker">Reproduction &amp; steps</span>
          ${att && att.reproduction ? `<p class="confirm-copy">${escapeHtml(att.reproduction)}</p>` : ""}
          ${stepItems ? `<ul class="steps-list">${stepItems}</ul>` : ""}
        </div>
      ` : ""}

      <div class="detail-card">
        <span class="section-kicker">Diagnostics &amp; logs</span>
        ${diagLines}
      </div>

      <div class="detail-card">
        <div class="detail-head">
          <span class="section-kicker">Artifacts (${artifacts.length})</span>
        </div>
        ${artifactsHtml}
      </div>
    `;

    els.evidenceDetail.querySelectorAll("[data-select-attempt]").forEach((btn) => {
      btn.addEventListener("click", () => {
        state.selectedAttemptNum = Number(btn.dataset.selectAttempt);
        syncBrowserUrl(false);
        renderEvidenceView(run);
      });
    });

    const retryBrowserBtn = $("btn-detail-retry-browser");
    if (retryBrowserBtn) {
      retryBrowserBtn.addEventListener("click", () => handleRetryBrowserCase(c.caseId));
    }

    const askAgentBtn = $("btn-detail-ask-agent");
    if (askAgentBtn) {
      askAgentBtn.addEventListener("click", () => promptAgentUnitRetry(run, c));
    }

    els.evidenceDetail.querySelectorAll("[data-lightbox-id]").forEach((btn) => {
      btn.addEventListener("click", () => {
        const art = artifacts.find((a) => a.artifactId === btn.dataset.lightboxId);
        if (art) openLightbox(art.contentUrl, `${c.caseId} · ${art.fileName}`);
      });
    });

    els.evidenceDetail.querySelectorAll("[data-wrap-artifact]").forEach((btn) => {
      btn.addEventListener("click", () => {
        const id = btn.dataset.wrapArtifact;
        if (state.wrappedArtifacts.has(id)) state.wrappedArtifacts.delete(id);
        else state.wrappedArtifacts.add(id);
        renderEvidenceDetail(run, c, att);
      });
    });

    els.evidenceDetail.querySelectorAll("[data-copy-artifact]").forEach((btn) => {
      btn.addEventListener("click", async () => {
        const art = artifacts.find((a) => a.artifactId === btn.dataset.copyArtifact);
        if (!art) return;
        try {
          await copyText(art.preview || "");
          showToast(`Copied ${art.fileName}`, "success");
        } catch (_) {
          showToast("Clipboard unavailable", "error");
        }
      });
    });
  }

  function renderArtifactCard(art) {
    const wrapped = state.wrappedArtifacts.has(art.artifactId);
    const badges = [
      `<span class="tag-pill">${escapeHtml(art.kind)}</span>`,
      art.isSensitive ? `<span class="tag-pill is-warn">Sensitive</span>` : "",
      art.redacted ? `<span class="tag-pill">Redacted</span>` : "",
      art.isDeleted ? `<span class="tag-pill is-danger">Deleted</span>` : ""
    ].join("");

    let body = "";
    if (art.isDeleted) {
      body = `<div class="artifact-deleted-msg">Artifact file deleted${art.deletedAt ? ` (${escapeHtml(formatTime(art.deletedAt))})` : ""}. Case history and metadata preserved.</div>`;
    } else if (art.isImage && art.contentUrl) {
      body = `
        <button type="button" class="artifact-img-btn" data-lightbox-id="${escapeHtml(art.artifactId)}" aria-label="Expand ${escapeHtml(art.fileName)}">
          <img src="${escapeHtml(art.contentUrl)}" alt="${escapeHtml(art.fileName)}" loading="lazy">
        </button>
      `;
    } else if (art.isVideo && art.contentUrl) {
      body = `<video class="artifact-video" controls preload="metadata" src="${escapeHtml(art.contentUrl)}"></video>`;
    } else if (art.preview) {
      body = `<pre class="code-block${wrapped ? " is-wrapped" : ""}">${escapeHtml(art.preview)}</pre>`;
    } else {
      body = `<p class="panel-meta">Binary artifact (${escapeHtml(art.contentType)}). Download to inspect locally.</p>`;
    }

    const actions = art.isDeleted
      ? ""
      : `
        <div class="artifact-actions">
          ${!art.isImage && !art.isVideo && art.preview ? `<button type="button" class="btn btn-xs btn-ghost" data-wrap-artifact="${escapeHtml(art.artifactId)}">${wrapped ? "No wrap" : "Wrap"}</button>` : ""}
          ${art.preview ? `<button type="button" class="btn btn-xs btn-ghost" data-copy-artifact="${escapeHtml(art.artifactId)}">Copy</button>` : ""}
          ${art.contentUrl ? `<a class="btn btn-xs btn-secondary" href="${escapeHtml(art.contentUrl)}" target="_blank" rel="noopener">Open</a>` : ""}
        </div>
      `;

    return `
      <article class="artifact-card${art.isDeleted ? " is-deleted" : ""}" data-artifact-id="${escapeHtml(art.artifactId)}">
        <div class="artifact-head">
          <div class="artifact-meta-group">
            ${badges}
            <span class="artifact-name">${escapeHtml(art.fileName)}</span>
            <span class="artifact-size">${escapeHtml(formatBytes(art.sizeBytes))}</span>
          </div>
          ${actions}
        </div>
        <div class="artifact-body">${body}</div>
      </article>
    `;
  }

  /* Run Control Actions (Stop, Finish, Retry, Export, Delete) */
  async function handleStopRun() {
    const run = state.activeRun;
    if (!run) return;
    try {
      const res = await Api.cancelRun(run.runId);
      if (Array.isArray(res.unitCasesRequiringAgentStop) && res.unitCasesRequiringAgentStop.length > 0) {
        const list = res.unitCasesRequiringAgentStop.join(", ");
        const prompt = `Stop running unit tests for run ${run.runId} (${list}) — browser queue has already been stopped in casesnap-mcp.`;
        showAgentActionBanner(
          "Ask agent to stop",
          `Browser queue stopped. Server cannot terminate external unit CLIs — ask agent to stop: ${list}.`,
          prompt
        );
      } else {
        showToast(res.message || "Run stopped", "success");
      }
      await refreshActiveRun(true);
    } catch (err) {
      showToast(`Stop failed: ${err.message}`, "error");
    }
  }

  async function handleFinishRun() {
    const run = state.activeRun;
    if (!run) return;
    try {
      const res = await Api.finishRun(run.runId);
      showToast(res.message || "Run finished", "success");
      await refreshActiveRun(true);
    } catch (err) {
      showToast(`Finish failed: ${err.message}`, "error");
    }
  }

  async function handleRetryBrowserCase(caseId) {
    const run = state.activeRun;
    if (!run) return;
    try {
      const res = await Api.retryRun(run.runId, [caseId]);
      if (Array.isArray(res.unitCasesRequiringAgentRetry) && res.unitCasesRequiringAgentRetry.length > 0) {
        const list = res.unitCasesRequiringAgentRetry.join(", ");
        showAgentActionBanner(
          "Ask agent to retry",
          `Ask agent to re-run unit cases: ${list}.`,
          `Re-run unit cases ${list} for run ${run.runId} and submit results with update_result (createNewAttempt: true).`
        );
      } else {
        showToast(res.message || `Queued clean-fixture retry for ${caseId}`, "success");
      }
      await refreshActiveRun(true);
    } catch (err) {
      showToast(`Retry failed: ${err.message}`, "error");
    }
  }

  function promptAgentUnitRetry(run, c) {
    const testRef = c.externalTestId ? ` (${c.externalTestId})` : "";
    const prompt = `Re-run unit test ${c.caseId}${testRef} for run ${run.runId} (${run.ticketId}) and submit the new attempt via update_result with createNewAttempt: true.`;
    showAgentActionBanner(
      "Ask agent to retry",
      `casesnap-mcp does not run external unit CLIs. Ask your agent to re-run ${c.caseId}${testRef}.`,
      prompt
    );
  }

  /* Export Dialog */
  function openExportDialog() {
    const run = state.activeRun;
    if (!run) return;
    els.exportScope.value = state.screen === "evidence" && state.selectedCaseId ? "case" : "run";
    els.exportFormat.value = "html";
    els.exportIncludeSensitive.checked = false;
    updateExportScopeHint();
    els.exportBackdrop.hidden = false;
    els.exportScope.focus();
  }

  function closeExportDialog() {
    els.exportBackdrop.hidden = true;
  }

  function resolveExportCaseIds(scope) {
    const run = state.activeRun;
    if (!run) return null;
    if (scope === "case") return state.selectedCaseId ? [state.selectedCaseId] : null;
    if (scope === "filtered") return getFilteredPipelineCases(run).map((c) => c.caseId);
    if (scope === "failed") return run.cases.filter((c) => c.status === "failed").map((c) => c.caseId);
    return null;
  }

  function updateExportScopeHint() {
    const scope = els.exportScope.value;
    const ids = resolveExportCaseIds(scope);
    if (scope === "run") {
      els.exportScopeHint.textContent = `Exports all ${state.activeRun ? state.activeRun.cases.length : 0} cases in this run.`;
    } else if (ids && ids.length > 0) {
      els.exportScopeHint.textContent = `Includes ${ids.length} case${ids.length === 1 ? "" : "s"}: ${ids.slice(0, 6).join(", ")}${ids.length > 6 ? "…" : ""}`;
    } else {
      els.exportScopeHint.textContent = "No cases match this scope.";
    }
  }

  async function submitExport(e) {
    e.preventDefault();
    const run = state.activeRun;
    if (!run) return;
    const scope = els.exportScope.value;
    const format = els.exportFormat.value;
    const includeSensitive = els.exportIncludeSensitive.checked;
    const caseIds = resolveExportCaseIds(scope);

    try {
      const res = await Api.exportRun(run.runId, { scope, caseIds, format, includeSensitive });
      closeExportDialog();
      const dlUrl = res.downloadUrl
        ? (res.downloadUrl.startsWith("/") ? `${Api.API_BASE}${res.downloadUrl}` : res.downloadUrl)
        : "";
      if (dlUrl) {
        const a = document.createElement("a");
        a.href = dlUrl;
        a.download = "";
        document.body.appendChild(a);
        a.click();
        a.remove();
      }
      const warnSuffix = Array.isArray(res.warnings) && res.warnings.length > 0
        ? ` (${res.warnings.join(" ")})`
        : "";
      showToast(`Exported ${format.toUpperCase()} (${scope})${warnSuffix}`, "success");
    } catch (err) {
      showToast(`Export failed: ${err.message}`, "error");
    }
  }

  /* Delete Evidence Preview -> Confirm */
  async function requestDeleteEvidence() {
    const run = state.activeRun;
    if (!run) return;
    try {
      const preview = await Api.deleteEvidence(run.runId, false);
      const count = Number(preview.fileCount ?? 0);
      const bytes = Number(preview.totalBytes ?? 0);
      if (count === 0) {
        showToast("No active evidence files to delete.");
        return;
      }
      openConfirmDialog(
        `Delete ${count} evidence ${count === 1 ? "file" : "files"} (${formatBytes(bytes)}) for ${run.ticketId || run.runId}? Case outcomes, attempts, and deletion timestamps remain preserved, and the run will be marked Evidence incomplete.`,
        async () => {
          try {
            await Api.deleteEvidence(run.runId, true);
            showToast(`Deleted ${count} evidence ${count === 1 ? "file" : "files"}`, "success");
            await refreshActiveRun(true);
          } catch (err) {
            showToast(`Delete failed: ${err.message}`, "error");
          }
        }
      );
    } catch (err) {
      showToast(`Could not preview delete: ${err.message}`, "error");
    }
  }

  function openConfirmDialog(message, onAccept) {
    els.confirmMessage.textContent = message;
    state.confirmAcceptHandler = onAccept;
    els.confirmBackdrop.hidden = false;
    els.confirmCancel.focus();
  }

  function closeConfirmDialog() {
    els.confirmBackdrop.hidden = true;
    state.confirmAcceptHandler = null;
  }

  /* Update Dialog & Header Button */
  function renderUpdateButton() {
    const u = state.update;
    if (u && u.currentVersion) {
      els.brandVersion.textContent = `v${u.currentVersion}`;
    }
    if (u && u.available && u.version) {
      els.btnUpdate.classList.add("has-update");
      els.updateDot.hidden = false;
      els.btnUpdateLabel.textContent = u.scheduled
        ? `Update · Scheduled`
        : `Update · v${u.version}`;
    } else {
      els.btnUpdate.classList.remove("has-update");
      els.updateDot.hidden = true;
      els.btnUpdateLabel.textContent = "Update";
    }
  }

  function renderUpdateDialog() {
    const u = state.update || {
      currentVersion: "1.0.0",
      version: null,
      available: false,
      busy: false,
      scheduled: false,
      message: "Unable to check update status.",
      notes: "",
      url: "",
      showPopup: false
    };

    els.updateTitle.textContent = u.available && u.version
      ? `CaseSnap v${u.version} available`
      : "Software update";

    els.updateCurrentVersion.textContent = `Current v${u.currentVersion || "1.0.0"}`;
    if (u.available && u.version) {
      els.updateArrow.hidden = false;
      els.updateNextVersion.hidden = false;
      els.updateNextVersion.textContent = `v${u.version}`;
    } else {
      els.updateArrow.hidden = true;
      els.updateNextVersion.hidden = true;
    }

    els.updateMessage.textContent = u.message || (u.available
      ? `Version v${u.version} is ready to install.`
      : "You are running the latest version.");

    if (u.notes) {
      els.updateNotes.textContent = u.notes;
      els.updateNotes.hidden = false;
    } else {
      els.updateNotes.hidden = true;
    }

    els.updateReassurance.hidden = !u.available;

    if (u.url) {
      els.updateLink.href = u.url;
      els.updateLink.hidden = false;
    } else {
      els.updateLink.hidden = true;
    }

    els.btnUpdateDefer.hidden = !(u.available && !u.scheduled);
    els.btnUpdateRecheck.hidden = Boolean(u.available);
    els.btnUpdateCancel.hidden = !u.scheduled;
    els.btnUpdateApply.hidden = !(u.available && !u.scheduled);
    els.btnUpdateApply.textContent = u.busy ? "Update when done" : "Update now";
  }

  function openUpdateDialog() {
    renderUpdateDialog();
    els.updateBackdrop.hidden = false;
    if (!els.btnUpdateApply.hidden) els.btnUpdateApply.focus();
    else els.updateClose.focus();
  }

  async function dismissUpdateDialog(shouldDefer) {
    const u = state.update;
    els.updateBackdrop.hidden = true;
    if (shouldDefer && u && u.available && !u.scheduled) {
      try {
        state.update = await Api.updateAction("defer", { version: u.version });
        renderUpdateButton();
      } catch (_) {}
    }
  }

  async function loadInitialUpdateState(forceOpen) {
    try {
      state.update = await Api.getUpdate();
      renderUpdateButton();
      if (forceOpen) {
        openUpdateDialog();
        return;
      }
      if (!state.embedded && state.update.showPopup && !state.updateClaimed) {
        state.updateClaimed = true;
        const claimed = await Api.updateAction("claim", { tabId: state.tabId });
        state.update = claimed;
        renderUpdateButton();
        if (claimed.showPopup || claimed.available) {
          openUpdateDialog();
        }
      }
    } catch (_) {
      renderUpdateButton();
    }
  }

  async function handleUpdateButtonClick() {
    if (state.embedded) {
      const origin = Api.API_BASE || window.location.origin;
      const localPath = buildDeepPath(state.activeRun, state.screen, state.selectedCaseId, state.selectedAttemptNum, false);
      window.open(`${origin}${localPath}#update`, "_blank", "noopener");
      return;
    }
    try {
      state.update = await Api.updateAction("check");
      renderUpdateButton();
      openUpdateDialog();
    } catch (err) {
      state.update = Object.assign({}, state.update || {}, {
        available: false,
        message: `Update check failed: ${err.message}`
      });
      renderUpdateButton();
      openUpdateDialog();
    }
  }

  /* Lightbox */
  function openLightbox(src, caption) {
    els.lightboxImg.src = src;
    els.lightboxImg.alt = caption;
    els.lightboxCaption.textContent = caption;
    els.lightboxBackdrop.hidden = false;
    els.lightboxClose.focus();
  }

  function closeLightbox() {
    els.lightboxBackdrop.hidden = true;
    els.lightboxImg.src = "";
  }

  /* Mobile Sidebar */
  function openMobileSidebar() {
    els.sidebar.classList.add("is-open");
    els.sidebarBackdrop.hidden = false;
    els.btnOpenSidebar.setAttribute("aria-expanded", "true");
  }

  function closeMobileSidebar() {
    els.sidebar.classList.remove("is-open");
    els.sidebarBackdrop.hidden = true;
    els.btnOpenSidebar.setAttribute("aria-expanded", "false");
  }

  /* Polling afterSeq when visible & run active */
  function stopPolling() {
    if (state.pollTimer) {
      window.clearTimeout(state.pollTimer);
      state.pollTimer = null;
    }
  }

  function schedulePoll() {
    stopPolling();
    if (!state.activeRun || state.activeRun.isTerminal) return;
    if (document.visibilityState !== "visible") return;

    state.pollTimer = window.setTimeout(async () => {
      await pollActiveRun();
      schedulePoll();
    }, POLL_INTERVAL_MS);
  }

  async function pollActiveRun() {
    if (state.pollInFlight || !state.activeRun || state.activeRun.isTerminal) return;
    if (document.visibilityState !== "visible") return;

    state.pollInFlight = true;
    const runId = state.activeRun.runId;
    const lastSeq = state.activeRun.seq;

    try {
      const pipeline = await Api.getPipeline(runId, lastSeq);
      // If seq regressed or snapshot mismatch, fetch full snapshot
      if (pipeline.seq < lastSeq) {
        await refreshActiveRun(true);
        return;
      }
      if (pipeline.seq > lastSeq || pipeline.status !== state.activeRun.statusRaw) {
        const evidence = await Api.getEvidence(runId).catch(() => null);
        const summary = state.runs.find((r) => r.runId === runId);
        state.activeRun = Api.mergeRunData(summary, pipeline, evidence);
        // Sync run list summary counts
        if (summary) {
          summary.status = state.activeRun.statusRaw;
          summary.verdict = state.activeRun.verdictRaw;
          summary.passedCases = state.activeRun.progress.passedCases;
          summary.failedCases = state.activeRun.progress.failedCases;
          summary.seq = state.activeRun.seq;
        }
        renderSidebarRuns();
        renderActiveView();
      }
      if (state.activeRun.isTerminal) {
        stopPolling();
      }
    } catch (_) {
      // Transient poll failure does not disrupt viewing
    } finally {
      state.pollInFlight = false;
    }
  }

  /* Data Loading */
  async function selectRun(runId, opts) {
    const options = opts || {};
    stopPolling();
    state.activeRunId = runId || "";
    state.selectedStageKey = "";

    if (!runId) {
      state.activeRun = null;
      renderSidebarRuns();
      renderActiveView();
      return;
    }

    const summary = state.runs.find((r) => r.runId === runId);
    try {
      const [pipeline, evidence] = await Promise.all([
        Api.getPipeline(runId),
        Api.getEvidence(runId).catch(() => null)
      ]);
      state.activeRun = Api.mergeRunData(summary, pipeline, evidence);
      state.selectedCaseId = options.caseId || findDefaultCaseId(state.activeRun);
      const selectedCase = state.activeRun.cases.find((c) => c.caseId === state.selectedCaseId);
      const att = resolveAttemptForCase(selectedCase, options.attemptNum, options.attemptId);
      state.selectedAttemptNum = att ? att.attemptNumber : null;

      renderSidebarRuns();
      setScreen(options.screen || state.screen, {
        caseId: state.selectedCaseId,
        attemptNum: state.selectedAttemptNum,
        replaceUrl: Boolean(options.replaceUrl),
        skipUrlSync: Boolean(options.skipUrlSync)
      });
      schedulePoll();
    } catch (err) {
      showToast(`Failed to load run ${runId}: ${err.message}`, "error");
    }
  }

  async function refreshActiveRun(silentList) {
    try {
      const runs = await Api.listRuns();
      state.online = true;
      state.runs = runs;
      renderConnectionStatus();
      const target = runs.find((r) => r.runId === state.activeRunId) || runs[0];
      if (target) {
        await selectRun(target.runId, {
          screen: state.screen,
          caseId: state.selectedCaseId,
          attemptNum: state.selectedAttemptNum,
          replaceUrl: true
        });
      } else {
        state.activeRunId = "";
        state.activeRun = null;
        renderSidebarRuns();
        renderActiveView();
      }
    } catch (err) {
      if (!silentList) {
        state.online = false;
        renderConnectionStatus();
        showToast(`Refresh failed: ${err.message}`, "error");
      }
    }
  }

  function resolveInitialRun(runs, route) {
    if (!runs || runs.length === 0) return null;
    if (route.runId) {
      const exact = runs.find((r) => r.runId.toLowerCase() === route.runId.toLowerCase());
      if (exact) return exact;
    }
    if (route.ticketId) {
      const matching = runs.filter((r) => {
        const ticketMatch = (r.ticketId || "").toLowerCase() === route.ticketId.toLowerCase();
        const projMatch = !route.projectId || (r.projectId || "").toLowerCase() === route.projectId.toLowerCase();
        return ticketMatch && projMatch;
      });
      if (matching.length > 0) return matching[0];
    }
    return runs[0];
  }

  async function bootstrap() {
    const route = parseRouteFromLocation();
    try {
      await Api.checkHealth();
      state.online = true;
      renderConnectionStatus();

      const runs = await Api.listRuns();
      state.runs = runs;
      renderSidebarRuns();

      const target = resolveInitialRun(runs, route);
      if (target) {
        await selectRun(target.runId, {
          screen: route.screen,
          caseId: route.caseId,
          attemptNum: route.attemptNum,
          attemptId: route.attemptId,
          replaceUrl: true
        });
      } else {
        renderActiveView();
      }

      await loadInitialUpdateState(route.openUpdate);
    } catch (err) {
      state.online = false;
      renderConnectionStatus();
      els.offlineBannerText.textContent = `Cannot reach CaseSnap server: ${err.message}`;
      renderSidebarRuns();
      renderActiveView();
    }
  }

  function bindEvents() {
    els.navPipeline.addEventListener("click", () => setScreen("pipeline", { restoreScroll: true }));
    els.navEvidence.addEventListener("click", () => setScreen("evidence"));
    els.btnBackPipeline.addEventListener("click", () => setScreen("pipeline", { restoreScroll: true }));

    document.querySelectorAll("[data-embed-screen]").forEach((btn) => {
      btn.addEventListener("click", () => {
        setScreen(btn.dataset.embedScreen, { restoreScroll: btn.dataset.embedScreen === "pipeline" });
      });
    });

    els.btnOpenSidebar.addEventListener("click", openMobileSidebar);
    els.btnCloseSidebar.addEventListener("click", closeMobileSidebar);
    els.sidebarBackdrop.addEventListener("click", closeMobileSidebar);

    els.sidebarRunFilter.addEventListener("input", (e) => {
      state.sidebarFilter = e.target.value;
      renderSidebarRuns();
    });

    els.topbarRunSelect.addEventListener("change", (e) => {
      if (e.target.value) selectRun(e.target.value, { screen: state.screen });
    });

    els.btnSidebarRefresh.addEventListener("click", () => refreshActiveRun(false));
    els.btnRefreshEmpty.addEventListener("click", () => bootstrap());
    els.btnReconnect.addEventListener("click", () => bootstrap());
    els.btnRetryConnection.addEventListener("click", () => bootstrap());

    els.btnThemeToggle.addEventListener("click", toggleTheme);

    els.btnCopyPrompt.addEventListener("click", async () => {
      try {
        await copyText(SAMPLE_PROMPT);
        els.btnCopyPrompt.textContent = "Copied";
        showToast("Prompt copied to clipboard", "success");
        window.setTimeout(() => { els.btnCopyPrompt.textContent = "Copy prompt"; }, 2200);
      } catch (_) {
        showToast("Clipboard unavailable", "error");
      }
    });

    els.btnCopyAgentPrompt.addEventListener("click", async () => {
      try {
        await copyText(state.agentPromptText);
        showToast("Agent prompt copied", "success");
      } catch (_) {
        showToast("Clipboard unavailable", "error");
      }
    });
    els.btnDismissAgentBanner.addEventListener("click", hideAgentActionBanner);

    els.btnStopRun.addEventListener("click", handleStopRun);
    els.btnFinishRun.addEventListener("click", handleFinishRun);

    // Pipeline filters
    els.filterSearch.addEventListener("input", (e) => {
      state.pipelineFilters.search = e.target.value;
      if (state.activeRun) renderPipelineView(state.activeRun);
    });
    els.filterType.addEventListener("change", (e) => {
      state.pipelineFilters.type = e.target.value;
      if (state.activeRun) renderPipelineView(state.activeRun);
    });
    els.filterStatus.addEventListener("change", (e) => {
      state.pipelineFilters.status = e.target.value;
      if (state.activeRun) renderPipelineView(state.activeRun);
    });
    els.filterAc.addEventListener("change", (e) => {
      state.pipelineFilters.ac = e.target.value;
      if (state.activeRun) renderPipelineView(state.activeRun);
    });
    const resetFilters = () => {
      state.pipelineFilters = { search: "", type: "", status: "", ac: "" };
      if (state.activeRun) renderPipelineView(state.activeRun);
    };
    els.btnResetFilters.addEventListener("click", resetFilters);
    els.btnClearTableFilters.addEventListener("click", resetFilters);

    // Evidence controls
    els.evidenceSearch.addEventListener("input", (e) => {
      state.evidenceSearch = e.target.value;
      if (state.activeRun) renderEvidenceView(state.activeRun);
    });
    els.evidenceCaseSelect.addEventListener("change", (e) => {
      const cid = e.target.value;
      if (!cid || !state.activeRun) return;
      state.selectedCaseId = cid;
      const c = state.activeRun.cases.find((item) => item.caseId === cid);
      const att = resolveAttemptForCase(c, null, null);
      state.selectedAttemptNum = att ? att.attemptNumber : null;
      syncBrowserUrl(false);
      renderEvidenceView(state.activeRun);
    });

    // Export dialog
    els.btnExportOpen.addEventListener("click", openExportDialog);
    els.exportScope.addEventListener("change", updateExportScopeHint);
    els.exportForm.addEventListener("submit", submitExport);
    els.exportClose.addEventListener("click", closeExportDialog);
    els.exportCancel.addEventListener("click", closeExportDialog);
    els.exportBackdrop.addEventListener("click", (e) => { if (e.target === els.exportBackdrop) closeExportDialog(); });

    // Confirm delete dialog
    els.btnDeleteEvidence.addEventListener("click", requestDeleteEvidence);
    els.confirmClose.addEventListener("click", closeConfirmDialog);
    els.confirmCancel.addEventListener("click", closeConfirmDialog);
    els.confirmBackdrop.addEventListener("click", (e) => { if (e.target === els.confirmBackdrop) closeConfirmDialog(); });
    els.confirmAccept.addEventListener("click", async () => {
      const handler = state.confirmAcceptHandler;
      closeConfirmDialog();
      if (handler) await handler();
    });

    // Update dialog
    els.btnUpdate.addEventListener("click", handleUpdateButtonClick);
    els.updateClose.addEventListener("click", () => dismissUpdateDialog(true));
    els.btnUpdateDefer.addEventListener("click", () => dismissUpdateDialog(true));
    els.updateBackdrop.addEventListener("click", (e) => {
      if (e.target === els.updateBackdrop) dismissUpdateDialog(true);
    });
    els.btnUpdateRecheck.addEventListener("click", async () => {
      try {
        state.update = await Api.updateAction("check");
        renderUpdateButton();
        renderUpdateDialog();
      } catch (err) {
        showToast(`Check failed: ${err.message}`, "error");
      }
    });
    els.btnUpdateApply.addEventListener("click", async () => {
      try {
        state.update = await Api.updateAction("apply", {
          confirm: true,
          version: state.update && state.update.version
        });
        renderUpdateButton();
        renderUpdateDialog();
        showToast(state.update.message || "Update requested", "success");
      } catch (err) {
        showToast(`Update failed: ${err.message}`, "error");
      }
    });
    els.btnUpdateCancel.addEventListener("click", async () => {
      try {
        state.update = await Api.updateAction("cancel");
        renderUpdateButton();
        renderUpdateDialog();
        showToast(state.update.message || "Scheduled update cancelled", "success");
      } catch (err) {
        showToast(`Cancel failed: ${err.message}`, "error");
      }
    });

    // Lightbox
    els.lightboxClose.addEventListener("click", closeLightbox);
    els.lightboxBackdrop.addEventListener("click", (e) => { if (e.target === els.lightboxBackdrop) closeLightbox(); });

    // Visibility-aware polling
    document.addEventListener("visibilitychange", () => {
      if (document.visibilityState === "visible") {
        pollActiveRun().then(schedulePoll);
      } else {
        stopPolling();
      }
    });

    // Browser back/forward navigation
    window.addEventListener("popstate", () => {
      const route = parseRouteFromLocation();
      const target = resolveInitialRun(state.runs, route);
      if (target && target.runId !== state.activeRunId) {
        selectRun(target.runId, {
          screen: route.screen,
          caseId: route.caseId,
          attemptNum: route.attemptNum,
          attemptId: route.attemptId,
          skipUrlSync: true
        });
      } else {
        setScreen(route.screen, {
          caseId: route.caseId || state.selectedCaseId,
          attemptNum: route.attemptNum,
          attemptId: route.attemptId,
          skipUrlSync: true,
          restoreScroll: route.screen === "pipeline"
        });
      }
    });

    // Keyboard shortcuts & Esc
    document.addEventListener("keydown", (e) => {
      if (e.key === "Escape") {
        if (!els.lightboxBackdrop.hidden) return closeLightbox();
        if (!els.updateBackdrop.hidden) return dismissUpdateDialog(true);
        if (!els.exportBackdrop.hidden) return closeExportDialog();
        if (!els.confirmBackdrop.hidden) return closeConfirmDialog();
        closeMobileSidebar();
        return;
      }

      const tag = document.activeElement && document.activeElement.tagName;
      if (tag === "INPUT" || tag === "TEXTAREA" || tag === "SELECT") return;
      if (e.metaKey || e.ctrlKey || e.altKey) return;

      if (e.key === "1") setScreen("pipeline", { restoreScroll: true });
      else if (e.key === "2") setScreen("evidence");
      else if (e.key === "/") {
        e.preventDefault();
        if (state.screen === "pipeline") els.filterSearch.focus();
        else els.evidenceSearch.focus();
      } else if (e.key.toLowerCase() === "r") {
        refreshActiveRun(false);
      }
    });
  }

  function cacheElements() {
    Object.assign(els, {
      sidebar: $("sidebar"),
      sidebarBackdrop: $("sidebar-backdrop"),
      btnOpenSidebar: $("btn-open-sidebar"),
      btnCloseSidebar: $("btn-close-sidebar"),
      brandVersion: $("brand-version"),
      navPipeline: $("nav-pipeline"),
      navEvidence: $("nav-evidence"),
      navPipelineCount: $("nav-pipeline-count"),
      navEvidenceCount: $("nav-evidence-count"),
      btnSidebarRefresh: $("btn-sidebar-refresh"),
      sidebarRunFilter: $("sidebar-run-filter"),
      sidebarRunList: $("sidebar-run-list"),
      connectionDot: $("connection-dot"),
      connectionLabel: $("connection-label"),
      btnReconnect: $("btn-reconnect"),
      embedTabs: $("embed-tabs"),
      embedOpenLocal: $("embed-open-local"),
      topbarRunSelect: $("topbar-run-select"),
      activeRunBadge: $("active-run-badge"),
      livePollIndicator: $("live-poll-indicator"),
      btnStopRun: $("btn-stop-run"),
      btnFinishRun: $("btn-finish-run"),
      btnThemeToggle: $("btn-theme-toggle"),
      btnUpdate: $("btn-update"),
      updateDot: $("update-dot"),
      btnUpdateLabel: $("btn-update-label"),
      offlineBanner: $("offline-banner"),
      offlineBannerText: $("offline-banner-text"),
      btnRetryConnection: $("btn-retry-connection"),
      evidenceIncompleteBanner: $("evidence-incomplete-banner"),
      agentActionBanner: $("agent-action-banner"),
      agentActionTag: $("agent-action-tag"),
      agentActionText: $("agent-action-text"),
      btnCopyAgentPrompt: $("btn-copy-agent-prompt"),
      btnDismissAgentBanner: $("btn-dismiss-agent-banner"),
      mainContent: $("main-content"),
      emptyState: $("empty-state"),
      btnCopyPrompt: $("btn-copy-prompt"),
      btnRefreshEmpty: $("btn-refresh-empty"),
      screenPipeline: $("screen-pipeline"),
      runIdPill: $("run-id-pill"),
      pipelineHeading: $("pipeline-heading"),
      runMetaRow: $("run-meta-row"),
      metricProgressValue: $("metric-progress-value"),
      metricProgressBar: $("metric-progress-bar"),
      metricProgressSub: $("metric-progress-sub"),
      metricAcValue: $("metric-ac-value"),
      metricAcSub: $("metric-ac-sub"),
      metricResultCounts: $("metric-result-counts"),
      metricTypeCounts: $("metric-type-counts"),
      stagesMeta: $("stages-meta"),
      stagesGrid: $("stages-grid"),
      acDrawer: $("ac-drawer"),
      casesCountMeta: $("cases-count-meta"),
      filterSearch: $("filter-search"),
      filterType: $("filter-type"),
      filterStatus: $("filter-status"),
      filterAc: $("filter-ac"),
      btnResetFilters: $("btn-reset-filters"),
      btnClearTableFilters: $("btn-clear-table-filters"),
      casesTbody: $("cases-tbody"),
      casesEmpty: $("cases-empty"),
      screenEvidence: $("screen-evidence"),
      btnBackPipeline: $("btn-back-pipeline"),
      evidenceRunPill: $("evidence-run-pill"),
      evidenceSummaryMeta: $("evidence-summary-meta"),
      btnExportOpen: $("btn-export-open"),
      btnDeleteEvidence: $("btn-delete-evidence"),
      evidenceCaseSelect: $("evidence-case-select"),
      evidenceSearch: $("evidence-search"),
      evidenceCaseList: $("evidence-case-list"),
      evidenceDetail: $("evidence-detail"),
      exportBackdrop: $("export-backdrop"),
      exportForm: $("export-form"),
      exportScope: $("export-scope"),
      exportFormat: $("export-format"),
      exportIncludeSensitive: $("export-include-sensitive"),
      exportScopeHint: $("export-scope-hint"),
      exportClose: $("export-close"),
      exportCancel: $("export-cancel"),
      confirmBackdrop: $("confirm-backdrop"),
      confirmMessage: $("confirm-message"),
      confirmClose: $("confirm-close"),
      confirmCancel: $("confirm-cancel"),
      confirmAccept: $("confirm-accept"),
      updateBackdrop: $("update-backdrop"),
      updateTitle: $("update-title"),
      updateCurrentVersion: $("update-current-version"),
      updateArrow: $("update-arrow"),
      updateNextVersion: $("update-next-version"),
      updateMessage: $("update-message"),
      updateNotes: $("update-notes"),
      updateReassurance: $("update-reassurance"),
      updateLink: $("update-link"),
      updateClose: $("update-close"),
      btnUpdateDefer: $("btn-update-defer"),
      btnUpdateRecheck: $("btn-update-recheck"),
      btnUpdateCancel: $("btn-update-cancel"),
      btnUpdateApply: $("btn-update-apply"),
      lightboxBackdrop: $("lightbox-backdrop"),
      lightboxCaption: $("lightbox-caption"),
      lightboxImg: $("lightbox-img"),
      lightboxClose: $("lightbox-close"),
      toastRegion: $("toast-region")
    });
  }

  document.addEventListener("DOMContentLoaded", () => {
    if (state.embedded) {
      document.body.classList.add("is-embedded");
    }
    cacheElements();
    if (state.embedded) {
      els.embedTabs.hidden = false;
    }
    bindEvents();
    bootstrap();
  });
})();
