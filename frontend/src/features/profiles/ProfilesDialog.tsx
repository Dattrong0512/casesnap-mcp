import { useEffect, useRef, useState } from 'react';
import { AlertCircle, KeyRound, Plus, Trash2, X } from 'lucide-react';
import { api } from '../../lib/api';
import type { LoginProfile } from '../../lib/types';
import './ProfilesDialog.css';

export interface ProfilesDialogProps {
  projectId: string;
  url: string;
  urls: string[];
  onUrlChange: (url: string) => Promise<void>;
  onClose: () => void;
  onAccountChanged: (label: string) => void;
}

const FOCUSABLE_SELECTOR =
  'button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])';

export function ProfilesDialog({ projectId, url, urls, onUrlChange, onClose, onAccountChanged }: ProfilesDialogProps) {
  const [profiles, setProfiles] = useState<LoginProfile[]>([]);
  const [selectedId, setSelectedId] = useState('');
  const [name, setName] = useState('');
  const [role, setRole] = useState('');
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');
  const [hasPassword, setHasPassword] = useState(false);
  const [note, setNote] = useState('');
  const [busy, setBusy] = useState(false);
  const [confirmDelete, setConfirmDelete] = useState(false);
  const [error, setError] = useState('');

  const dialogRef = useRef<HTMLDialogElement | null>(null);
  const nameInputRef = useRef<HTMLInputElement | null>(null);

  function applyEditor(profile?: LoginProfile) {
    setSelectedId(profile?.id || '');
    setName(profile?.name || '');
    setRole(profile?.role || '');
    setUsername(profile?.username || '');
    setNote(profile?.note || '');
    setHasPassword(Boolean(profile?.hasPassword));
    setPassword('');
    setConfirmDelete(false);
    setError('');
  }

  useEffect(() => {
    const prev = document.activeElement as HTMLElement | null;
    nameInputRef.current?.focus();
    return () => prev?.focus?.();
  }, []);

  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape' && confirmDelete) {
        e.preventDefault();
        e.stopPropagation();
        setConfirmDelete(false);
        return;
      }
      if (e.key !== 'Tab' || !dialogRef.current) return;
      const nodes = [...dialogRef.current.querySelectorAll<HTMLElement>(FOCUSABLE_SELECTOR)];
      if (nodes.length === 0) return;
      const first = nodes[0];
      const last = nodes[nodes.length - 1];
      if (e.shiftKey && document.activeElement === first) {
        e.preventDefault();
        last.focus();
      } else if (!e.shiftKey && document.activeElement === last) {
        e.preventDefault();
        first.focus();
      }
    };
    window.addEventListener('keydown', onKeyDown, true);
    return () => window.removeEventListener('keydown', onKeyDown, true);
  }, [confirmDelete]);

  useEffect(() => {
    let alive = true;
    setBusy(true);
    api
      .getProfiles(projectId, url)
      .then((data) => {
        if (!alive) return;
        setProfiles(data.profiles);
        applyEditor(data.profiles.find((p) => p.id === data.activeId));
      })
      .catch((err) => {
        if (alive) setError(err instanceof Error ? err.message : 'This URL is not registered in the project.');
      })
      .finally(() => {
        if (alive) setBusy(false);
      });
    return () => {
      alive = false;
    };
  }, [projectId, url]);

  async function syncResult(data: { profiles: LoginProfile[]; activeId?: string }) {
    setProfiles(data.profiles);
    const active = data.profiles.find((p) => p.id === data.activeId);
    applyEditor(active);
    onAccountChanged(active?.name || 'Choose account');
  }

  async function handleSave(e: React.FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError('');
    const payload: Record<string, unknown> = {
      projectId,
      url,
      id: selectedId || undefined,
      name: name.trim(),
      role: role.trim(),
      username: username.trim(),
      note: note.trim(),
    };
    if (password) payload.password = password;
    setPassword('');
    try {
      await syncResult(await api.saveProfile(payload));
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to save account.');
    } finally {
      setBusy(false);
    }
  }

  async function handleSelect(id: string) {
    setBusy(true);
    setError('');
    try {
      await syncResult(await api.selectProfile(projectId, url, id));
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to select account.');
    } finally {
      setBusy(false);
    }
  }

  async function handleDelete() {
    if (!selectedId) return;
    setBusy(true);
    setError('');
    try {
      await syncResult(await api.deleteProfile(projectId, url, selectedId));
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to delete account.');
    } finally {
      setBusy(false);
    }
  }

  const selectedProfile = profiles.find((p) => p.id === selectedId);

  return (
    <div
      className="pf-backdrop"
      onMouseDown={(e) => {
        if (e.target === e.currentTarget) onClose();
      }}
    >
      <dialog
        ref={dialogRef}
        className="pf-dialog"
        data-testid="live-profiles-dialog"
        aria-modal="true"
        aria-labelledby="pf-dialog-title"
        open
      >
        <header className="pf-head">
          <div className="pf-title-wrap">
            <KeyRound size={14} strokeWidth={1.75} className="pf-title-icon" aria-hidden="true" />
            <h2 id="pf-dialog-title">Login profiles · {projectId}</h2>
          </div>
          <button type="button" className="icon-btn" aria-label="Close" title="Close (Esc)" onClick={onClose}>
            <X size={15} strokeWidth={1.75} />
          </button>
        </header>

        <form className="pf-form" autoComplete="off" onSubmit={handleSave}>
          <div className="pf-body">
            <label className="pf-field">
              <span className="pf-label">URL</span>
              <select
                className="pf-select mono"
                data-testid="profile-url"
                value={url}
                title={url}
                disabled={busy || urls.length < 2}
                onChange={e => {
                  setBusy(true);
                  void onUrlChange(e.target.value).catch(err => {
                    setError(err instanceof Error ? err.message : 'Could not select URL.');
                    setBusy(false);
                  });
                }}
              >
                {urls.map(u => <option key={u} value={u}>{u}</option>)}
              </select>
            </label>

            <div className="pf-account-row">
              <select
                className="pf-select"
                aria-label="Saved accounts"
                data-testid="profile-account"
                title={selectedProfile?.name || 'Saved accounts'}
                disabled={busy || profiles.length === 0}
                value={selectedId}
                onChange={(e) => void handleSelect(e.target.value)}
              >
                {profiles.length === 0 ? (
                  <option value="">No saved accounts</option>
                ) : (
                  <>
                  {!selectedId && <option value="">New account</option>}
                  {profiles.map((p) => (
                    <option key={p.id} value={p.id}>
                      {p.role ? `${p.name} (${p.role})` : p.name}
                    </option>
                  ))}
                  </>
                )}
              </select>
              <button
                type="button"
                className="live-btn"
                data-testid="profile-new"
                disabled={busy}
                onClick={() => {
                  applyEditor();
                  nameInputRef.current?.focus();
                }}
              >
                <Plus size={13} strokeWidth={2} aria-hidden="true" />
                <span>New</span>
              </button>
            </div>

            <div className="pf-grid-2">
              <label className="pf-field">
                <span className="pf-label">Account name</span>
                <input
                  ref={nameInputRef}
                  className="pf-input"
                  data-testid="profile-name"
                  required
                  value={name}
                  onChange={(e) => setName(e.target.value)}
                />
              </label>
              <label className="pf-field">
                <span className="pf-label">
                  Role <span className="pf-optional">(optional)</span>
                </span>
                <input
                  className="pf-input"
                  data-testid="profile-role"
                  value={role}
                  onChange={(e) => setRole(e.target.value)}
                />
              </label>
              <label className="pf-field">
                <span className="pf-label">Username</span>
                <input
                  className="pf-input"
                  data-testid="profile-username"
                  required
                  value={username}
                  onChange={(e) => setUsername(e.target.value)}
                />
              </label>
              <label className="pf-field">
                <span className="pf-label">Password</span>
                <input
                  className="pf-input"
                  data-testid="profile-password"
                  type="password"
                  autoComplete="new-password"
                  placeholder={hasPassword ? 'Leave blank to keep' : ''}
                  value={password}
                  onChange={(e) => setPassword(e.target.value)}
                />
              </label>
            </div>

            <label className="pf-field">
              <span className="pf-label">Note</span>
              <textarea
                className="pf-textarea"
                data-testid="profile-note"
                placeholder="What should the agent do after sign-in?"
                value={note}
                onChange={(e) => setNote(e.target.value)}
              />
            </label>

            {error && (
              <p className="pf-error" role="alert">
                <AlertCircle size={13} strokeWidth={1.75} aria-hidden="true" />
                <span>{error}</span>
              </p>
            )}

            {confirmDelete && (
              <div className="pf-confirm-bar" role="alert">
                <span>Delete this account?</span>
                <div className="pf-row">
                  <button type="button" className="live-btn live-btn-sm" onClick={() => setConfirmDelete(false)}>
                    Cancel
                  </button>
                  <button
                    type="button"
                    className="live-btn live-btn-sm live-btn-danger"
                    data-testid="profile-delete-confirm"
                    disabled={busy}
                    onClick={() => void handleDelete()}
                  >
                    Delete
                  </button>
                </div>
              </div>
            )}
          </div>

          <footer className="pf-foot">
            <button
              type="button"
              className="live-btn"
              data-testid="profile-delete"
              disabled={busy || !selectedId}
              onClick={() => setConfirmDelete(true)}
            >
              <Trash2 size={13} strokeWidth={1.75} aria-hidden="true" />
              <span>Delete</span>
            </button>
            <button type="submit" className="live-btn live-btn-primary" data-testid="profile-save" disabled={busy}>
              Save account
            </button>
          </footer>
        </form>
      </dialog>
    </div>
  );
}
