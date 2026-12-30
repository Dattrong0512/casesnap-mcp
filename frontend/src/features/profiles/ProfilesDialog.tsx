import { useEffect, useState } from 'react';
import { X } from 'lucide-react';
import { api } from '../../lib/api';
import type { LoginProfile } from '../../lib/types';

export interface ProfilesDialogProps {
  projectId: string;
  url: string;
  onClose: () => void;
  onAccountChanged: (label: string) => void;
}

export function ProfilesDialog({ projectId, url, onClose, onAccountChanged }: ProfilesDialogProps) {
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

  return (
    <dialog className="pf-dialog" data-testid="live-profiles-dialog" aria-label="Login profiles" open>
      <header className="live-dialog-head">
        <h2>Login profiles</h2>
        <button type="button" className="icon-btn" aria-label="Close" onClick={onClose}>
          <X size={15} />
        </button>
      </header>
      <form className="live-dialog-body" autoComplete="off" onSubmit={handleSave}>
        <label className="live-field">
          <span>URL</span>
          <input className="live-input mono" data-testid="profile-url" type="url" value={url} readOnly />
        </label>

        <div className="pf-row">
          <select
            className="live-select"
            aria-label="Saved accounts"
            data-testid="profile-account"
            disabled={busy || profiles.length === 0}
            value={selectedId}
            onChange={(e) => void handleSelect(e.target.value)}
          >
            {profiles.map((p) => (
              <option key={p.id} value={p.id}>
                {p.name}
              </option>
            ))}
          </select>
          <button type="button" className="live-btn" data-testid="profile-new" onClick={() => applyEditor()}>
            + New
          </button>
        </div>

        <div className="pf-grid-2">
          <label className="live-field">
            <span>Account name</span>
            <input
              className="live-input"
              data-testid="profile-name"
              required
              value={name}
              onChange={(e) => setName(e.target.value)}
            />
          </label>
          <label className="live-field">
            <span>
              Role <span className="pf-optional">(optional)</span>
            </span>
            <input
              className="live-input"
              data-testid="profile-role"
              value={role}
              onChange={(e) => setRole(e.target.value)}
            />
          </label>
          <label className="live-field">
            <span>Username</span>
            <input
              className="live-input"
              data-testid="profile-username"
              required
              value={username}
              onChange={(e) => setUsername(e.target.value)}
            />
          </label>
          <label className="live-field">
            <span>Password</span>
            <input
              className="live-input"
              data-testid="profile-password"
              type="password"
              autoComplete="new-password"
              placeholder={hasPassword ? 'Leave blank to keep' : ''}
              value={password}
              onChange={(e) => setPassword(e.target.value)}
            />
          </label>
        </div>

        <label className="live-field">
          <span>Note</span>
          <textarea
            className="live-textarea"
            data-testid="profile-note"
            placeholder="What should the agent do after sign-in?"
            value={note}
            onChange={(e) => setNote(e.target.value)}
          />
        </label>

        {error && (
          <p className="live-dialog-error" role="alert">
            {error}
          </p>
        )}

        {confirmDelete && (
          <div className="pf-confirm-bar">
            <span>Delete this account?</span>
            <div className="pf-row">
              <button type="button" className="live-btn live-btn-sm" onClick={() => setConfirmDelete(false)}>
                Cancel
              </button>
              <button
                type="button"
                className="live-btn live-btn-sm live-btn-danger"
                data-testid="profile-delete-confirm"
                onClick={() => void handleDelete()}
              >
                Delete
              </button>
            </div>
          </div>
        )}

        <div className="pf-row" style={{ justifyContent: 'flex-end' }}>
          <button
            type="button"
            className="live-btn"
            data-testid="profile-delete"
            disabled={busy || !selectedId}
            onClick={() => setConfirmDelete(true)}
          >
            Delete
          </button>
          <button type="submit" className="live-btn live-btn-primary" data-testid="profile-save" disabled={busy}>
            Save account
          </button>
        </div>
      </form>
    </dialog>
  );
}
