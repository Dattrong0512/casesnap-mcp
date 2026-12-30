import { X } from 'lucide-react';
import type { CoveragePreference, ThemePref } from '../../lib/types';

export interface SettingsDialogProps {
  themePref: ThemePref;
  coveragePreference?: CoveragePreference;
  hasActiveRun: boolean;
  onThemeChange: (pref: ThemePref) => void;
  onCoveragePreferenceChange: (pref: CoveragePreference) => void;
  onClose: () => void;
}

export function SettingsDialog({
  themePref,
  coveragePreference,
  hasActiveRun,
  onThemeChange,
  onCoveragePreferenceChange,
  onClose,
}: SettingsDialogProps) {
  return (
    <dialog className="live-dialog" data-testid="dialog-settings" aria-label="Settings" open>
      <header className="live-dialog-head">
        <h2>Settings</h2>
        <button type="button" className="icon-btn" aria-label="Close" onClick={onClose}>
          <X size={15} />
        </button>
      </header>
      <div className="live-dialog-body">
        <h3 className="live-settings-label">Appearance</h3>
        <div className="setting-row">
          <span>Theme</span>
          <div className="live-seg" role="group" aria-label="Theme">
            {(['light', 'dark', 'system'] as const).map((t) => (
              <button
                key={t}
                type="button"
                className="live-seg-btn"
                data-testid={`theme-${t}`}
                aria-pressed={themePref === t}
                onClick={() => onThemeChange(t)}
              >
                {t[0].toUpperCase() + t.slice(1)}
              </button>
            ))}
          </div>
        </div>

        {hasActiveRun && (
          <>
            <h3 className="live-settings-label">Project</h3>
            <div className="setting-row">
              <label htmlFor="setting-coverage-pref">Coverage preference</label>
              <select
                id="setting-coverage-pref"
                className="live-select"
                style={{ width: 'auto' }}
                data-testid="coverage-preference"
                value={coveragePreference || 'ask'}
                onChange={(e) => onCoveragePreferenceChange(e.target.value as CoveragePreference)}
              >
                <option value="ask">Ask before enabling</option>
                <option value="isolated">Install isolated tooling</option>
                <option value="dependency">Install project dependency</option>
                <option value="skip">Skip coverage</option>
              </select>
            </div>
          </>
        )}
      </div>
    </dialog>
  );
}
