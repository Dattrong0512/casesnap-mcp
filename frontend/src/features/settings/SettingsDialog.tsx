import { useEffect, useRef, useState } from 'react';
import { Monitor, Moon, Sun, X } from 'lucide-react';
import type { CoveragePreference, ThemePref } from '../../lib/types';

export interface SettingsDialogProps {
  themePref: ThemePref;
  coveragePreference?: CoveragePreference;
  project?: string;
  onThemeChange: (pref: ThemePref) => void;
  onCoveragePreferenceChange: (pref: CoveragePreference) => Promise<void>;
  onClose: () => void;
}

const themes = { light: Sun, dark: Moon, system: Monitor } as const;

export function SettingsDialog({
  themePref,
  coveragePreference,
  project,
  onThemeChange,
  onCoveragePreferenceChange,
  onClose,
}: SettingsDialogProps) {
  const dialog = useRef<HTMLDialogElement>(null);
  const [section, setSection] = useState('App');
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState('');

  useEffect(() => {
    const modal = dialog.current!;
    modal.showModal();
    return () => modal.close();
  }, []);

  async function save(pref: CoveragePreference) {
    setSaving(true);
    setError('');
    try {
      await onCoveragePreferenceChange(pref);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not save coverage preference.');
    } finally {
      setSaving(false);
    }
  }

  return (
    <dialog ref={dialog} className="live-dialog settings-dialog" data-testid="dialog-settings" aria-label="Settings" onCancel={onClose}>
      <header className="live-dialog-head">
        <h2>Settings</h2>
        {project && (
          <div className="live-seg" role="group" aria-label="Settings scope">
            {['App', 'Project'].map((name) => (
              <button key={name} type="button" className="live-seg-btn" aria-pressed={section === name} onClick={() => setSection(name)}>
                {name}
              </button>
            ))}
          </div>
        )}
        <button type="button" className="icon-btn" aria-label="Close" onClick={onClose}>
          <X size={16} />
        </button>
      </header>
      <div className="live-dialog-body">
        {section === 'App' ? (
          <div className="setting-row">
            <div>
              <strong>Theme</strong>
              <p>Choose how CaseSnap looks.</p>
            </div>
            <div className="live-seg" role="group" aria-label="Theme">
              {(Object.keys(themes) as ThemePref[]).map((t) => {
                const Icon = themes[t];
                return (
                  <button
                    key={t}
                    type="button"
                    className="live-seg-btn"
                    data-testid={`theme-${t}`}
                    aria-pressed={themePref === t}
                    onClick={() => onThemeChange(t)}
                  >
                    <Icon size={14} />
                    {t[0].toUpperCase() + t.slice(1)}
                  </button>
                );
              })}
            </div>
          </div>
        ) : (
          <div className="setting-row">
            <div>
              <label htmlFor="setting-coverage-pref">Code coverage</label>
              <p title={project}>{project}</p>
            </div>
            <select
              id="setting-coverage-pref"
              className="live-select"
              data-testid="coverage-preference"
              disabled={saving}
              value={coveragePreference || 'ask'}
              onChange={(e) => void save(e.target.value as CoveragePreference)}
            >
              <option value="ask">Ask before enabling</option>
              <option value="isolated">Install isolated tooling</option>
              <option value="dependency">Install project dependency</option>
              <option value="skip">Skip coverage</option>
            </select>
          </div>
        )}
        {error && <p className="live-dialog-error" role="alert">{error}</p>}
      </div>
    </dialog>
  );
}
