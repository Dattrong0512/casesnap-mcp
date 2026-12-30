import { useState } from 'react';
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
    <div className="live-evidence" data-testid="evidence-screen">
      {run.evidenceIncomplete && (
        <div className="live-banner is-warn" data-testid="evidence-incomplete-banner" role="status">
          Evidence incomplete. Some files were deleted. Original test cases and verdict are preserved.
        </div>
      )}

      <div className="live-toolbar">
        <div className="live-seg" role="group" aria-label="Filter evidence">
          <button
            type="button"
            className="live-seg-btn"
            data-testid="issues"
            aria-pressed={filter === 'issues'}
            onClick={() => onFilterChange('issues')}
          >
            Issues <span className="mono">{issuesList.length}</span>
          </button>
          <button
            type="button"
            className="live-seg-btn"
            data-testid="with-media"
            aria-pressed={filter === 'media'}
            onClick={() => onFilterChange('media')}
          >
            With media <span className="mono">{mediaList.length}</span>
          </button>
          <button
            type="button"
            className="live-seg-btn"
            data-testid="evidence-all"
            aria-pressed={filter === 'all'}
            onClick={() => onFilterChange('all')}
          >
            All <span className="mono">{all.length}</span>
          </button>
        </div>

        <div className="live-toolbar-right">
          <input
            id="case-search"
            className="live-search"
            type="search"
            value={query}
            placeholder="Filter evidence…"
            aria-label="Filter evidence"
            onChange={(e) => onQueryChange(e.target.value)}
          />
          {checkedIds.size > 0 && (
            <button
              type="button"
              className="live-btn live-btn-danger"
              data-testid="btn-delete-evidence"
              onClick={requestDeletePreview}
            >
              Delete evidence ({checkedIds.size})
            </button>
          )}
          <button
            type="button"
            className="live-btn"
            data-testid="btn-export-open"
            onClick={() => setExportOpen(true)}
          >
            Export report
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

      {deletePreview && (
        <DeleteEvidenceDialog
          preview={deletePreview}
          onCancel={() => setDeletePreview(null)}
          onConfirm={confirmDelete}
        />
      )}
    </div>
  );
}
