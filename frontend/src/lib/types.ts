export type CoveragePreference = 'ask' | 'isolated' | 'dependency' | 'skip';
export type ThemePref = 'light' | 'dark' | 'system';
export type RunTab = 'pipeline' | 'evidence';
export type EvidenceFilter = 'issues' | 'media' | 'all';

export interface ArtifactRecord {
  artifactId?: string;
  id?: string;
  kind?: string;
  fileName?: string;
  contentType?: string;
  sizeBytes?: number;
  isDeleted?: boolean;
  isSensitive?: boolean;
  contentUrl?: string;
  url?: string;
}

export interface AttemptRecord {
  attemptId?: string;
  attemptNumber?: number;
  status?: string;
  source?: string;
  summary?: string;
  expected?: string;
  actual?: string;
  failedStep?: string;
  reproduction?: string;
  diagnostics?: string[];
  durationMs?: number;
  artifacts?: ArtifactRecord[];
}

export interface StepRecord {
  action?: string;
  title?: string;
  value?: string;
  target?: string;
  locator?: string;
  pageId?: string;
}

export interface TestCaseRecord {
  caseId: string;
  type?: string;
  acIds?: string[];
  title?: string;
  name?: string;
  expected?: string;
  source?: string;
  status?: string;
  error?: string;
  durationMs?: number;
  steps?: StepRecord[];
  assertions?: StepRecord[];
  attempts?: AttemptRecord[];
}

export interface CoverageMetric {
  covered: number;
  total: number;
  pct?: number | null;
}

export interface CoverageLine {
  kind: 'added' | 'removed' | 'context';
  text: string;
  oldLine?: number | null;
  newLine?: number | null;
  covered?: boolean | null;
  testIds?: string[];
}

export interface CoverageFile {
  path: string;
  lines: CoverageMetric;
  branches?: CoverageMetric | null;
  functions?: CoverageMetric | null;
  uncoveredLines?: number[];
  diff?: CoverageLine[];
}

export interface CoverageData {
  runId?: string;
  revision?: string;
  baseRevision?: string;
  sourceTool?: string;
  measurementScope?: string;
  scopeLabel?: string;
  lines?: CoverageMetric;
  branches?: CoverageMetric;
  functions?: CoverageMetric;
  files?: CoverageFile[];
}

export interface PipelineStep {
  key: string;
  label: string;
  status: string;
  summary: string;
}

export interface RunSummary {
  runId?: string;
  id: string;
  projectId?: string;
  project: string;
  ticketId?: string;
  ticket: string;
  title: string;
  environment?: string;
  targetUrl?: string | null;
  url: string;
  revision?: string;
  status?: string;
  verdict?: string;
  evidenceIncomplete?: boolean;
  coveragePreference?: CoveragePreference;
  coverage?: CoverageData | null;
  updatedAt?: string;
  steps?: PipelineStep[];
  progress?: { acTotal: number; acPassed: number };
  cases?: TestCaseRecord[];
}

export interface Project {
  projectId: string;
  urls: string[];
  activeUrl: string | null;
}

export interface ProjectList {
  activeProjectId: string | null;
  projects: Project[];
}

export interface LoginProfile {
  id: string;
  url: string;
  name: string;
  role?: string;
  username: string;
  note: string;
  hasPassword: boolean;
}

export interface ProfilesResponse {
  activeId?: string;
  profiles: LoginProfile[];
}

export interface ReplayHistoryItem {
  id?: string;
  status: string;
  summary?: string;
  durationMs?: number;
  artifacts?: ArtifactRecord[];
}

export interface ReplayState {
  status: string;
  step: number;
  totalSteps: number;
  stepLabel?: string;
  elapsedMs?: number;
  history?: ReplayHistoryItem[];
}

export interface DeleteEvidenceResponse {
  runId: string;
  deleted: boolean;
  fileCount: number;
  totalBytes: number;
  evidenceIncomplete: boolean;
}

export interface ExportReportResponse {
  exportId: string;
  downloadUrl?: string;
  warnings?: string[];
}
