import { useState } from 'react';
import { Download, Search } from 'lucide-react';
import { api } from '../../lib/api';
import type { DeleteEvidenceResponse, EvidenceFilter, RunSummary, TestCaseRecord } from '../../lib/types';
import { CaseGroup, order, phase } from '../pipeline/CaseGroup';
import type { groupCases } from '../pipeline/PipelineView';
import { DeleteEvidenceDialog, ExportDialog } from './EvidenceDialogs';

export interface EvidenceViewProps {
  run: RunSummary;
  groups: ReturnType<typeof groupCases>;
  mediaList: TestCaseRecord[];
  issuesList: TestCaseRecord[];
  onSelectionChange: (selection: Set<string>) => void;
  filter: EvidenceFilter;
  query: string;
  expandedGroups: Record<'browser' | 'unit', boolean>;
  selectedCaseId: string | null;
  checkedIds: Set<string>;
  onFilterChange: (filter: EvidenceFilter) => void;
  onQueryChange: (q: string) => void;
  onToggleGroup: (type: 'browser' | 'unit') => void;
  onSelectCase: (caseId: string, autoReproduce: boolean) => void;
  onToggleCheck: (caseId: string, checked: boolean) => void;
  onEvidenceDeleted: () => Promise<void>;
  onToast: (message: string, opts?: { isError?: boolean; downloadUrl?: string }) => void;
}

export function EvidenceView({
  run,
  groups,
  mediaList,
  issuesList,
  onSelectionChange,
  filter,
  query,
  expandedGroups,
  selectedCaseId,
  checkedIds,
  onFilterChange,
  onQueryChange,
  onToggleGroup,
  onSelectCase,
  onToggleCheck,
  onEvidenceDeleted,
  onToast,
}: EvidenceViewProps) {
  const [exportOpen, setExportOpen] = useState(false);
  const [deletePreview, setDeletePreview] = useState<DeleteEvidenceResponse | null>(null);

  const all = run.cases || [];
  const counts = order.map(key => ({ key, count: all.filter(c => phase(c.status) === key).length })).filter(c => c.count);
  const visible = groups.flatMap(g => expandedGroups[g.type] ? g.cases.map(c => c.caseId) : []);
  const checked = visible.filter(id => checkedIds.has(id)).length;
  // The host can only delete evidence for the whole run.
  const allMediaSelected = mediaList.length > 0 && mediaList.every(c => checkedIds.has(c.caseId));

  async function requestDeletePreview() {
    try {
      const preview = await api.deleteEvidence(run.id, false);
      setDeletePreview(preview);
    } catch (err) {
      onToast(err instanceof Error ? err.message : 'Unable to preview deletion.', { isError: true });
    }
  }

  async function confirmDelete() {
    await api.deleteEvidence(run.id, true);
    setDeletePreview(null);
    await onEvidenceDeleted();
  }

  return (
    <div className="result-view live-evidence" data-testid="evidence-screen">
      {run.evidenceIncomplete && (
        <div className="live-banner is-warn" data-testid="evidence-incomplete-banner" role="status">
          Evidence incomplete. Some files were deleted. Original test cases and verdict are preserved.
        </div>
      )}

      <div className="evidence-head">
        <h2>Evidence</h2>
        <button type="button" className="live-btn" data-testid="btn-export-open" onClick={() => setExportOpen(true)}>
          <Download size={14} /> {checkedIds.size ? `Export (${checkedIds.size})` : 'Export report'}
        </button>
      </div>
      <div className="run-summary">
        {counts.map(({ key, count }) => <span key={key}><i className={`result-${key}`} /><b>{count}</b> {key}</span>)}
      </div>
      <div className="run-progress" aria-hidden="true">
        {counts.map(({ key, count }) => <span key={key} className={`result-${key}`} style={{ flexGrow: count }} />)}
      </div>
      <div className="result-toolbar">
        <div className="result-filters" role="group" aria-label="Filter evidence">
          <button
            type="button"
            data-testid="issues"
            aria-pressed={filter === 'issues'}
            onClick={() => onFilterChange('issues')}
          >
            Issues <span className="mono">{issuesList.length}</span>
          </button>
          <button
            type="button"
            data-testid="with-media"
            aria-pressed={filter === 'media'}
            onClick={() => onFilterChange('media')}
          >
            Media <span className="mono">{mediaList.length}</span>
          </button>
          <button
            type="button"
            data-testid="evidence-all"
            aria-pressed={filter === 'all'}
            onClick={() => onFilterChange('all')}
          >
            All <span className="mono">{all.length}</span>
          </button>
        </div>

        <div className="result-tools">
          <label className="result-search">
            <Search size={13} />
            <input id="case-search" className="live-search" type="search" value={query}
              placeholder="Search evidence…" aria-label="Filter evidence" onChange={(e) => onQueryChange(e.target.value)} />
          </label>
        </div>
      </div>
      <div className="evidence-selection">
        <label>
          <input type="checkbox" aria-label="Select visible tests" disabled={!visible.length}
            ref={el => { if (el) el.indeterminate = checked > 0 && checked < visible.length; }}
            checked={!!visible.length && checked === visible.length}
            onChange={e => {
              const next = new Set(checkedIds);
              for (const id of visible) e.target.checked ? next.add(id) : next.delete(id);
              onSelectionChange(next);
            }} />
          {checkedIds.size ? `${checkedIds.size} selected` : 'Select all'}
        </label>
        {!!checkedIds.size && <button type="button" onClick={() => onSelectionChange(new Set())}>Clear</button>}
        {allMediaSelected && (
            <button
              type="button"
              className="live-btn live-btn-danger"
              data-testid="btn-delete-evidence"
              onClick={requestDeletePreview}
            >
              Delete all evidence
            </button>
        )}
      </div>

      <div className="live-groups">
        {groups.length === 0 ? (
          <div className="live-empty-inline">No matching test cases.</div>
        ) : (
          groups.map((g) => (
            <CaseGroup
              key={g.type}
              evidence
              type={g.type}
              cases={g.cases}
              runId={run.id}
              expanded={expandedGroups[g.type]}
              selectedCaseId={selectedCaseId}
              checkedIds={checkedIds}
              onToggleGroup={onToggleGroup}
              onSelectCase={onSelectCase}
              onToggleCheck={onToggleCheck}
            />
          ))
        )}
      </div>
      <p className="evidence-foot">Showing {visible.length} of {all.length} tests</p>

      {exportOpen && (
        <ExportDialog
          runId={run.id}
          selectedCaseIds={[...checkedIds]}
          onClose={() => setExportOpen(false)}
          onSuccess={(message, downloadUrl) => onToast(message, { downloadUrl })}
        />
      )}

      {deletePreview && allMediaSelected && (
        <DeleteEvidenceDialog
          preview={deletePreview}
          onCancel={() => setDeletePreview(null)}
          onConfirm={confirmDelete}
        />
      )}
    </div>
  );
}
