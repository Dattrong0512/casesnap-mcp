import type {
  ArtifactRecord,
  CoverageData,
  CoveragePreference,
  DeleteEvidenceResponse,
  ExportReportResponse,
  ProfilesResponse,
  Project,
  ProjectList,
  ReplayState,
  RunSummary,
  TestCaseRecord,
} from './types';

export class ApiError extends Error {
  status: number;
  payload: unknown;
  constructor(message: string, status: number, payload: unknown) {
    super(message);
    this.status = status;
    this.payload = payload;
  }
}

export async function requestJson<T>(path: string, options: RequestInit = {}): Promise<T> {
  const method = String(options.method || 'GET').toUpperCase();
  const isMutation = method !== 'GET' && method !== 'HEAD';
  const headers: Record<string, string> = {
    Accept: 'application/json',
    ...(isMutation ? { 'Content-Type': 'application/json', 'X-CaseSnap': '1' } : {}),
    ...((options.headers as Record<string, string>) || {}),
  };

  const res = await fetch(path, { cache: 'no-store', ...options, headers });
  const text = await res.text();
  let data: Record<string, unknown> | null = null;
  if (text) {
    try {
      data = JSON.parse(text) as Record<string, unknown>;
    } catch {
      data = { raw: text };
    }
  }
  if (!res.ok) {
    const msg = String(data?.error || data?.message || `HTTP ${res.status}`);
    throw new ApiError(msg, res.status, data);
  }
  return data as T;
}

export function safeHttpUrl(value?: string | null): string {
  if (!value) return '';
  try {
    const u = new URL(value.trim());
    return u.protocol === 'http:' || u.protocol === 'https:' ? u.href : '';
  } catch {
    return '';
  }
}

export function safeArtifactUrl(value?: string | null): string {
  if (!value) return '';
  try {
    const u = new URL(value, location.origin);
    if (
      u.origin === location.origin &&
      /^\/api\/(?:artifacts\/|runs\/[^/]+\/evidence\/artifacts\/[^/]+\/content$)/.test(u.pathname)
    ) {
      return u.pathname;
    }
  } catch {
    // Ignore malformed artifact URLs.
  }
  return '';
}

export function safeDownloadUrl(value?: string | null): string {
  if (!value) return '';
  try {
    const u = new URL(value, location.origin);
    if (u.origin === location.origin && u.pathname.startsWith('/api/exports/')) {
      return u.pathname;
    }
  } catch {
    // Ignore malformed export URLs.
  }
  return '';
}

export function artifactContentUrl(a: ArtifactRecord, runId: string): string {
  const direct = safeArtifactUrl(a.contentUrl || a.url);
  if (direct) return direct;
  const aid = a.artifactId || a.id;
  if (aid && runId) {
    return `/api/runs/${encodeURIComponent(runId)}/evidence/artifacts/${encodeURIComponent(aid)}/content`;
  }
  return '';
}

export function artifactsOf(c: TestCaseRecord, runId: string): ArtifactRecord[] {
  return (c.attempts || [])
    .flatMap((a) => a.artifacts || [])
    .filter((a) => !a.isDeleted)
    .map((a) => ({ ...a, contentUrl: artifactContentUrl(a, runId) }));
}

function normalizeCoverage(cov?: CoverageData | null): CoverageData | null {
  if (!cov || typeof cov !== 'object') return null;
  if (cov.measurementScope) return cov;
  const label = String(cov.scopeLabel || '').toLowerCase();
  return { ...cov, measurementScope: label === 'changed lines' ? 'changed_lines' : cov.scopeLabel || 'Coverage' };
}

export function normalizeRun(raw: Partial<RunSummary> & Record<string, unknown>): RunSummary {
  const id = String(raw.runId || raw.id || '');
  const baseUrl = safeHttpUrl(String(raw.environment || raw.url || ''));
  const cases = Array.isArray(raw.cases) ? (raw.cases as TestCaseRecord[]) : undefined;

  let resolvedUrl = safeHttpUrl(String(raw.targetUrl || ''));
  if (!resolvedUrl) {
    const open = cases?.flatMap((c) => c.steps || []).find((s) => s.action === 'open' && s.value);
    try {
      resolvedUrl = open?.value ? safeHttpUrl(new URL(open.value, baseUrl || undefined).href) : baseUrl;
    } catch {
      resolvedUrl = baseUrl;
    }
  }

  return {
    ...(raw as RunSummary),
    id,
    project: String(raw.projectId || raw.project || ''),
    ticket: String(raw.ticketId || raw.ticket || id),
    title: String(raw.title || raw.ticketId || id),
    url: resolvedUrl,
    environment: String(raw.environment || raw.url || ''),
    coverage: normalizeCoverage(raw.coverage as CoverageData | null | undefined),
    cases,
  };
}

export const api = {
  async listRuns(): Promise<RunSummary[]> {
    const data = await requestJson<{ runs?: Record<string, unknown>[] }>('/api/runs');
    return (Array.isArray(data?.runs) ? data.runs : []).map(normalizeRun);
  },

  async getPipeline(runId: string): Promise<RunSummary> {
    const raw = await requestJson<Record<string, unknown>>(
      `/api/runs/${encodeURIComponent(runId)}/pipeline`
    );
    return normalizeRun(raw);
  },

  setCoveragePreference(runId: string, coveragePreference: CoveragePreference) {
    return requestJson(`/api/runs/${encodeURIComponent(runId)}/coverage-preference`, {
      method: 'POST',
      body: JSON.stringify({ coveragePreference }),
    });
  },

  exportReport(
    runId: string,
    payload: { format: 'html' | 'zip'; scope: 'run' | 'failed' | 'case'; caseIds: string[] | null; includeSensitive: boolean }
  ) {
    return requestJson<ExportReportResponse>(`/api/runs/${encodeURIComponent(runId)}/export`, {
      method: 'POST',
      body: JSON.stringify(payload),
    });
  },

  deleteEvidence(runId: string, confirm: boolean) {
    return requestJson<DeleteEvidenceResponse>(
      `/api/runs/${encodeURIComponent(runId)}/evidence?confirm=${confirm ? 'true' : 'false'}`,
      { method: 'DELETE' }
    );
  },

  getProjects() {
    return requestJson<ProjectList>('/api/projects');
  },

  saveProject(project: Project) {
    return requestJson<ProjectList>('/api/projects', { method: 'POST', body: JSON.stringify(project) });
  },

  selectProject(projectId: string, url?: string) {
    return requestJson<ProjectList>('/api/projects/select', { method: 'POST', body: JSON.stringify({ projectId, url }) });
  },

  getProfiles(projectId: string, url: string) {
    return requestJson<ProfilesResponse>(
      '/api/profiles?' + new URLSearchParams({ projectId, url }).toString()
    );
  },

  saveProfile(payload: Record<string, unknown>) {
    return requestJson<ProfilesResponse>('/api/profiles', {
      method: 'POST',
      body: JSON.stringify(payload),
    });
  },

  selectProfile(projectId: string, url: string, id: string) {
    return requestJson<ProfilesResponse>('/api/profiles/select', {
      method: 'POST',
      body: JSON.stringify({ projectId, url, id }),
    });
  },

  deleteProfile(projectId: string, url: string, id: string) {
    return requestJson<ProfilesResponse>('/api/profiles/delete', {
      method: 'POST',
      body: JSON.stringify({ projectId, url, id }),
    });
  },

  getReplay(runId: string, caseId: string, signal?: AbortSignal) {
    return requestJson<ReplayState>(
      `/api/runs/${encodeURIComponent(runId)}/cases/${encodeURIComponent(caseId)}/reproduce`,
      { signal }
    );
  },

  postReplay(runId: string, caseId: string, action: string, signal?: AbortSignal) {
    return requestJson<ReplayState>(
      `/api/runs/${encodeURIComponent(runId)}/cases/${encodeURIComponent(caseId)}/reproduce`,
      { method: 'POST', body: JSON.stringify({ action }), signal }
    );
  },
};
