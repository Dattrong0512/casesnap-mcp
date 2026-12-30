import type { ThemePref } from './types';

const THEME_KEY = 'casesnap.theme';

export function readThemePref(): ThemePref {
  try {
    const val = localStorage.getItem(THEME_KEY);
    return val === 'dark' || val === 'light' || val === 'system' ? val : 'light';
  } catch {
    return 'light';
  }
}

export function saveThemePref(pref: ThemePref): void {
  try {
    localStorage.setItem(THEME_KEY, pref);
  } catch {
    // Ignore storage quota or privacy restrictions.
  }
}

export function resolveTheme(pref: ThemePref): 'light' | 'dark' {
  if (pref === 'system') {
    return window.matchMedia?.('(prefers-color-scheme: dark)').matches ? 'dark' : 'light';
  }
  return pref === 'dark' ? 'dark' : 'light';
}

export function applyTheme(pref: ThemePref): void {
  document.documentElement.dataset.theme = resolveTheme(pref);
}

export function formatBytes(bytes?: number): string {
  const n = Number(bytes) || 0;
  if (n < 1024) return `${n} B`;
  if (n < 1024 * 1024) return `${(n / 1024).toFixed(1)} KB`;
  return `${(n / (1024 * 1024)).toFixed(1)} MB`;
}

export function formatDuration(ms?: number): string {
  const n = Number(ms) || 0;
  if (n <= 0) return '';
  if (n < 1000) return `${Math.round(n)}ms`;
  return `${(n / 1000).toFixed(1)}s`;
}

export function statusKey(v?: string): string {
  return String(v || 'Pending').trim().toLowerCase();
}

export function pct(covered = 0, total = 0): number {
  return total > 0 ? Math.round((covered / total) * 100) : 0;
}
