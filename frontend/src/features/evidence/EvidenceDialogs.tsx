import { useState } from 'react';
import { X } from 'lucide-react';
import { api, safeDownloadUrl } from '../../lib/api';
import { formatBytes } from '../../lib/format';
import type { DeleteEvidenceResponse } from '../../lib/types';

export interface ExportDialogProps {
  runId: string;
  selectedCaseIds: string[];
  onClose: () => void;
  onSuccess: (message: string, downloadUrl?: string) => void;
}

export function ExportDialog({ runId, selectedCaseIds, onClose, onSuccess }: ExportDialogProps) {
  const [format, setFormat] = useState<'html' | 'zip'>('html');
  const [scope, setScope] = useState<'run' | 'failed' | 'case'>('run');
  const [includeSensitive, setIncludeSensitive] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');

  async function submit(e: React.FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError('');
    try {
      const res = await api.exportReport(runId, {
        format,
        scope,
        caseIds: scope === 'case' ? selectedCaseIds : null,
        includeSensitive,
      });
      onSuccess('Report exported.', safeDownloadUrl(res.downloadUrl));
      onClose();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Export failed.');
      setBusy(false);
    }
  }

  return (
    <dialog className="live-dialog" data-testid="export-dialog" aria-label="Export report" open>
      <form onSubmit={submit}>
        <header className="live-dialog-head">
          <h2>Export report</h2>
          <button type="button" className="icon-btn" aria-label="Close" onClick={onClose}>
            <X size={15} />
          </button>
        </header>
        <div className="live-dialog-body">
          <label className="live-field">
            <span>Format</span>
            <select className="live-select" value={format} onChange={(e) => setFormat(e.target.value as 'html' | 'zip')}>
              <option value="html">HTML report (offline)</option>
              <option value="zip">ZIP bundle</option>
            </select>
          </label>
          <label className="live-field">
            <span>Scope</span>
            <select
              className="live-select"
              value={scope}
              onChange={(e) => setScope(e.target.value as 'run' | 'failed' | 'case')}
            >
              <option value="run">All cases in run</option>
              <option value="failed">Failed cases only</option>
              {selectedCaseIds.length > 0 && (
                <option value="case">Selected cases ({selectedCaseIds.length})</option>
              )}
            </select>
          </label>
          <label className="live-check-row">
            <input
              type="checkbox"
              checked={includeSensitive}
              onChange={(e) => setIncludeSensitive(e.target.checked)}
            />
            <span>Include sensitive artifacts (local user export)</span>
          </label>
          {error && (
            <p className="live-dialog-error" role="alert">
              {error}
            </p>
          )}
        </div>
        <footer className="live-dialog-foot">
          <button type="button" className="live-btn" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className="live-btn live-btn-primary" data-testid="btn-export-submit" disabled={busy}>
            Export
          </button>
        </footer>
      </form>
    </dialog>
  );
}

export interface DeleteEvidenceDialogProps {
  preview: DeleteEvidenceResponse;
  onCancel: () => void;
  onConfirm: () => Promise<void>;
}

export function DeleteEvidenceDialog({ preview, onCancel, onConfirm }: DeleteEvidenceDialogProps) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');

  async function handleConfirm() {
    setBusy(true);
    setError('');
    try {
      await onConfirm();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Delete failed.');
      setBusy(false);
    }
  }

  return (
    <dialog className="live-dialog" data-testid="confirm-dialog" aria-label="Delete evidence" open>
      <header className="live-dialog-head">
        <h2>Delete evidence</h2>
        <button type="button" className="icon-btn" aria-label="Close" onClick={onCancel}>
          <X size={15} />
        </button>
      </header>
      <div className="live-dialog-body">
        <p className="live-dialog-copy">
          Delete <strong>{preview.fileCount}</strong> evidence file(s) ({formatBytes(preview.totalBytes)}) for this
          run? Original test cases and verdict are preserved.
        </p>
        {error && (
          <p className="live-dialog-error" role="alert">
            {error}
          </p>
        )}
      </div>
      <footer className="live-dialog-foot">
        <button type="button" className="live-btn" onClick={onCancel}>
          Cancel
        </button>
        <button
          type="button"
          className="live-btn live-btn-danger"
          data-testid="confirm-accept"
          disabled={busy}
          onClick={handleConfirm}
        >
          Delete evidence
        </button>
      </footer>
    </dialog>
  );
}
