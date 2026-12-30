import { useState } from 'react';
import { Download, Search } from 'lucide-react';
import { api, artifactsOf } from '../../lib/api';
import { statusKey } from '../../lib/format';
import type { DeleteEvidenceResponse, EvidenceFilter, RunSummary } from '../../lib/types';
import { CaseGroup } from '../pipeline/CaseGroup';
import { filterCasesByQuery, groupCases } from '../pipeline/PipelineView';
import { DeleteEvidenceDialog, ExportDialog } from './EvidenceDialogs';

export interface EvidenceViewProps {
  run: RunSummary;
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
  const issuesList = all.filter((c) => {
    const s = statusKey(c.status);
    return s === 'failed' || s === 'blocked';
  });
  const mediaList = all.filter((c) => artifactsOf(c, run.id).length > 0);
  // The host can only delete evidence for the whole run.
  const allMediaSelected = mediaList.length > 0 && mediaList.every(c => checkedIds.has(c.caseId));
  const baseList = filter === 'issues' ? issuesList : filter === 'media' ? mediaList : all;
  const groups = groupCases(filterCasesByQuery(baseList, query));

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
            With media <span className="mono">{mediaList.length}</span>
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
              placeholder="Filter evidence…" aria-label="Filter evidence" onChange={(e) => onQueryChange(e.target.value)} />
          </label>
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
          <button
            type="button"
            className="live-btn"
            data-testid="btn-export-open"
            onClick={() => setExportOpen(true)}
          >
            <Download size={14} /> {checkedIds.size ? `Export selected (${checkedIds.size})` : 'Export report'}
          </button>
        </div>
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
