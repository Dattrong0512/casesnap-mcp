(function () {
  "use strict";

  function resolveApiBase() {
    if (typeof window.__CASESNAP_BASE_URL__ === "string" && window.__CASESNAP_BASE_URL__) {
      return window.__CASESNAP_BASE_URL__.replace(/\/+$/, "");
    }
    try {
      const params = new URLSearchParams(window.location.search);
      const paramBase = params.get("apiBase") || params.get("baseUrl") || "";
      if (paramBase && /^https?:\/\/(127\.0\.0\.1|localhost)(:\d+)?$/i.test(paramBase)) {
        return paramBase.replace(/\/+$/, "");
      }
    } catch (_) {}
    return "";
  }

  const API_BASE = resolveApiBase();

  function makeRequestId(prefix) {
    const rand = Math.random().toString(36).slice(2, 10);
    return `${prefix}-${Date.now()}-${rand}`;
  }

  function normalizeStatus(raw) {
    const val = String(raw || "pending").trim().toLowerCase();
    if (["passed", "pass", "ok", "succeeded", "success", "completed", "complete"].includes(val)) return "passed";
    if (["failed", "fail", "error", "errored"].includes(val)) return "failed";
    if (["running", "inprogress", "in_progress", "in-progress", "active", "executing", "queued", "planning", "waitingforagent"].includes(val)) return "running";
    if (["blocked", "warning", "incomplete", "flaky", "needsverification"].includes(val)) return "blocked";
    if (["cancelled", "canceled", "interrupted"].includes(val)) return "cancelled";
    return "pending";
  }

  function isTerminalRunStatus(raw) {
    const val = String(raw || "").trim().toLowerCase();
    return ["completed", "cancelled", "canceled", "interrupted"].includes(val);
  }

  async function requestJson(path, options) {
    const opts = Object.assign({ method: "GET" }, options || {});
    const method = String(opts.method || "GET").toUpperCase();
    const isMutation = method !== "GET" && method !== "HEAD";

    const headers = Object.assign(
      { Accept: "application/json" },
      isMutation ? { "Content-Type": "application/json", "X-CaseSnap": "1" } : {},
      opts.headers || {}
    );

    const res = await fetch(`${API_BASE}${path}`, Object.assign({}, opts, { headers }));
    const text = await res.text();
    let data = null;
    if (text) {
      try {
        data = JSON.parse(text);
      } catch (_) {
        data = { raw: text };
      }
    }

    if (!res.ok) {
      const msg = (data && (data.error || data.message || data.title || data.detail)) || `HTTP ${res.status}`;
      const err = new Error(msg);
      err.status = res.status;
      err.payload = data;
      throw err;
    }
    return data;
  }

  function normalizeArtifact(art, runId) {
    const artifactId = art.artifactId || art.id || "";
    const kind = String(art.kind || art.type || "log").toLowerCase();
    const contentType = art.contentType || "";
    const isImage = kind === "screenshot" || kind === "image" || contentType.startsWith("image/");
    const isVideo = kind === "video" || contentType.startsWith("video/");
    const isDeleted = Boolean(art.isDeleted || art.deleted);
    const rawUrl = art.contentUrl || (artifactId && runId
      ? `/api/runs/${encodeURIComponent(runId)}/evidence/artifacts/${encodeURIComponent(artifactId)}/content`
      : "");
    const contentUrl = rawUrl && rawUrl.startsWith("/") ? `${API_BASE}${rawUrl}` : rawUrl;

    return {
      artifactId,
      kind,
      fileName: art.fileName || art.name || artifactId || "artifact",
      contentType: contentType || (isImage ? "image/png" : "text/plain"),
      sizeBytes: Number(art.sizeBytes ?? art.size ?? 0),
      sha256: art.sha256 || "",
      isSensitive: Boolean(art.isSensitive || art.sensitive),
      redacted: Boolean(art.redacted),
      isDeleted,
      createdAt: art.createdAt || null,
      deletedAt: art.deletedAt || null,
      isImage,
      isVideo,
      preview: typeof art.preview === "string" ? art.preview : "",
      contentUrl
    };
  }

  function normalizeAttempt(att, runId, fallbackCase) {
    const artifacts = Array.isArray(att.artifacts)
      ? att.artifacts.map((a) => normalizeArtifact(a, runId))
      : [];
    const statusRaw = String(att.status || fallbackCase?.status || "Pending");
    return {
      attemptId: att.attemptId || "",
      attemptNumber: Number(att.attemptNumber ?? 1),
      statusRaw,
      status: normalizeStatus(statusRaw),
      source: att.source || fallbackCase?.source || (fallbackCase?.type === "unit" ? "Agent reported" : "Playwright"),
      evidenceState: att.evidenceState || (artifacts.some((a) => a.isDeleted) ? "Deleted" : artifacts.length > 0 ? "Complete" : "None"),
      summary: att.summary || "",
      expected: att.expected || fallbackCase?.expected || "",
      actual: att.actual || "",
      failedStep: att.failedStep || "",
      reproduction: att.reproduction || "",
      diagnostics: Array.isArray(att.diagnostics) ? att.diagnostics : [],
      durationMs: Number(att.durationMs ?? 0),
      createdAt: att.createdAt || null,
      completedAt: att.completedAt || null,
      artifacts
    };
  }

  function normalizeCase(rawCase, runId) {
    const type = String(rawCase.type || "unit").toLowerCase();
    const rawAttempts = Array.isArray(rawCase.attempts) ? rawCase.attempts : [];
    const attempts = rawAttempts.map((a) => normalizeAttempt(a, runId, rawCase));
    const latest = attempts.length > 0 ? attempts[attempts.length - 1] : null;
    const statusRaw = String(rawCase.status || (latest && latest.statusRaw) || "Pending");

    return {
      caseId: rawCase.caseId || "CASE",
      type,
      acIds: Array.isArray(rawCase.acIds) ? rawCase.acIds : [],
      title: rawCase.title || rawCase.caseId || "Untitled case",
      expected: rawCase.expected || "",
      expectedSource: rawCase.expectedSource || "",
      pageId: rawCase.pageId || "",
      role: rawCase.role || "",
      externalTestId: rawCase.externalTestId || "",
      source: rawCase.source || (latest && latest.source) || (type === "unit" ? "Agent reported" : "Playwright"),
      steps: Array.isArray(rawCase.steps) ? rawCase.steps : [],
      assertions: Array.isArray(rawCase.assertions) ? rawCase.assertions : [],
      statusRaw,
      status: normalizeStatus(statusRaw),
      evidenceState: rawCase.evidenceState || (latest && latest.evidenceState) || "None",
      summary: (latest && latest.summary) || "",
      durationMs: (latest && latest.durationMs) || 0,
      attempts
    };
  }

  function normalizeStep(rawStep, idx) {
    const statusRaw = String(rawStep.status || "Pending");
    return {
      key: rawStep.key || rawStep.stepId || `stage-${idx + 1}`,
      label: rawStep.label || rawStep.name || `Stage ${idx + 1}`,
      statusRaw,
      status: normalizeStatus(statusRaw),
      summary: rawStep.summary || ""
    };
  }

  function mergeRunData(summary, pipelineData, evidenceData) {
    const base = Object.assign({}, summary || {}, pipelineData || {});
    const runId = base.runId || "";
    const pipelineCases = Array.isArray(base.cases) ? base.cases : [];
    const evidenceCases = Array.isArray(evidenceData && evidenceData.cases) ? evidenceData.cases : [];

    const byId = new Map();
    pipelineCases.forEach((c) => byId.set(c.caseId, Object.assign({}, c)));
    evidenceCases.forEach((ec) => {
      const existing = byId.get(ec.caseId) || {};
      const merged = Object.assign({}, existing, ec);
      if (Array.isArray(existing.attempts) && Array.isArray(ec.attempts)) {
        const attMap = new Map();
        existing.attempts.forEach((a) => attMap.set(a.attemptId || a.attemptNumber, Object.assign({}, a)));
        ec.attempts.forEach((a) => {
          const k = a.attemptId || a.attemptNumber;
          attMap.set(k, Object.assign({}, attMap.get(k) || {}, a));
        });
        merged.attempts = Array.from(attMap.values()).sort((a, b) => (a.attemptNumber || 0) - (b.attemptNumber || 0));
      }
      byId.set(ec.caseId, merged);
    });

    const cases = Array.from(byId.values()).map((c) => normalizeCase(c, runId));
    const steps = Array.isArray(base.steps) ? base.steps.map(normalizeStep) : [];
    const progress = Object.assign(
      {
        totalCases: cases.length,
        completedCases: cases.filter((c) => ["passed", "failed", "blocked", "cancelled"].includes(c.status)).length,
        passedCases: cases.filter((c) => c.status === "passed").length,
        failedCases: cases.filter((c) => c.status === "failed").length,
        blockedCases: cases.filter((c) => c.status === "blocked").length,
        pendingCases: cases.filter((c) => ["pending", "running"].includes(c.status)).length,
        browserCases: cases.filter((c) => c.type === "browser").length,
        unitCases: cases.filter((c) => c.type === "unit").length,
        acTotal: Array.isArray(base.acceptanceCriteria) ? base.acceptanceCriteria.length : 0,
        acPassed: 0,
        uncoveredAcIds: []
      },
      base.progress || {}
    );

    const statusRaw = String(base.status || "Planning");
    const verdictRaw = String(base.verdict || "Pending");
    const displayStatusSource = verdictRaw.toLowerCase() !== "pending" ? verdictRaw : statusRaw;

    return {
      runId,
      projectId: base.projectId || "",
      ticketId: base.ticketId || "",
      title: base.title || base.ticketId || runId,
      environment: base.environment || "",
      revision: base.revision || "",
      statusRaw,
      verdictRaw,
      status: normalizeStatus(displayStatusSource),
      isTerminal: isTerminalRunStatus(statusRaw),
      seq: Number(base.seq ?? 0),
      planLocked: Boolean(base.planLocked),
      evidenceIncomplete: Boolean((evidenceData && evidenceData.evidenceIncomplete) || base.evidenceIncomplete),
      durationMs: Number(base.durationMs ?? 0),
      createdAt: base.createdAt || null,
      updatedAt: base.updatedAt || null,
      completedAt: base.completedAt || null,
      defaultCaseId: (evidenceData && evidenceData.defaultCaseId) || null,
      warning: (evidenceData && evidenceData.warning) || null,
      acceptanceCriteria: Array.isArray(base.acceptanceCriteria) ? base.acceptanceCriteria : [],
      steps,
      progress,
      cases,
      events: Array.isArray(base.events) ? base.events : []
    };
  }

  window.CaseSnapApi = {
    API_BASE,
    makeRequestId,
    normalizeStatus,
    isTerminalRunStatus,
    mergeRunData,

    checkHealth() {
      return requestJson("/health", { method: "GET" });
    },

    async listRuns() {
      const data = await requestJson("/api/runs", { method: "GET" });
      return Array.isArray(data) ? data : (Array.isArray(data && data.runs) ? data.runs : []);
    },

    getPipeline(runId, afterSeq) {
      const qs = Number.isFinite(afterSeq) ? `?afterSeq=${encodeURIComponent(afterSeq)}` : "";
      return requestJson(`/api/runs/${encodeURIComponent(runId)}/pipeline${qs}`, { method: "GET" });
    },

    getEvidence(runId) {
      return requestJson(`/api/runs/${encodeURIComponent(runId)}/evidence`, { method: "GET" });
    },

    cancelRun(runId) {
      return requestJson(`/api/runs/${encodeURIComponent(runId)}/cancel`, {
        method: "POST",
        body: JSON.stringify({ requestId: makeRequestId("ui-cancel") })
      });
    },

    finishRun(runId) {
      return requestJson(`/api/runs/${encodeURIComponent(runId)}/finish`, {
        method: "POST",
        body: JSON.stringify({ requestId: makeRequestId("ui-finish") })
      });
    },

    retryRun(runId, caseIds) {
      return requestJson(`/api/runs/${encodeURIComponent(runId)}/retry`, {
        method: "POST",
        body: JSON.stringify({
          caseIds: Array.isArray(caseIds) ? caseIds : [],
          requestId: makeRequestId("ui-retry")
        })
      });
    },

    exportRun(runId, payload) {
      return requestJson(`/api/runs/${encodeURIComponent(runId)}/export`, {
        method: "POST",
        body: JSON.stringify({
          scope: payload.scope || "run",
          caseIds: payload.caseIds || null,
          format: payload.format || "html",
          includeSensitive: Boolean(payload.includeSensitive)
        })
      });
    },

    deleteEvidence(runId, confirm) {
      return requestJson(`/api/runs/${encodeURIComponent(runId)}/evidence?confirm=${confirm ? "true" : "false"}`, {
        method: "DELETE"
      });
    },

    getUpdate() {
      return requestJson("/api/update", { method: "GET" });
    },

    // Bodies match Services/UpdateService.cs: claim {tabId}, defer {version}, apply {confirm:true,version}
    updateAction(action, body) {
      return requestJson(`/api/update/${encodeURIComponent(action)}`, {
        method: "POST",
        body: JSON.stringify(body || {})
      });
    }
  };
})();
