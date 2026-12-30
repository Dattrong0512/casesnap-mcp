import { app, BrowserWindow, Menu, shell } from 'electron';
import { existsSync } from 'node:fs';
import { join } from 'node:path';

export interface WindowCallbacks {
  getAllowedOrigin(): string | null;
  onRetry(): void;
  onQuit(): void;
  isQuitting(): boolean;
}

function resolveWindowIcon(): string | undefined {
  const candidates = [
    join(import.meta.dirname, '..', 'build', 'casesnap.ico'),
    join(import.meta.dirname, '..', '..', 'backend', 'CaseSnap.Server', 'Assets', 'casesnap.ico'),
    join(process.resourcesPath || '', 'backend', 'Assets', 'casesnap.ico'),
  ];
  return candidates.find((p) => p && existsSync(p));
}

export function createMainWindow(cb: WindowCallbacks): BrowserWindow {
  const icon = resolveWindowIcon();
  const win = new BrowserWindow({
    width: 1360,
    height: 860,
    minWidth: 960,
    minHeight: 620,
    title: 'CaseSnap',
    icon,
    autoHideMenuBar: true,
    webPreferences: {
      preload: join(import.meta.dirname, 'preload.cjs'),
      contextIsolation: true,
      sandbox: true,
      nodeIntegration: false,
      webSecurity: true,
      webviewTag: false,
      devTools: !app.isPackaged,
    },
  });

  Menu.setApplicationMenu(null);

  // Close hides to System Tray so the MCP host continues running for AI agents.
  win.on('close', (event) => {
    if (!cb.isQuitting()) {
      event.preventDefault();
      win.hide();
    }
  });

  win.webContents.on('will-navigate', (event, url) => {
    if (url === 'casesnap://retry') {
      event.preventDefault();
      cb.onRetry();
      return;
    }
    if (url === 'casesnap://quit') {
      event.preventDefault();
      cb.onQuit();
      return;
    }
    const allowed = cb.getAllowedOrigin();
    if (url.startsWith('data:')) return;
    try {
      const parsed = new URL(url);
      if (allowed && parsed.origin === allowed) return;
      event.preventDefault();
      if (parsed.protocol === 'http:' || parsed.protocol === 'https:') {
        void shell.openExternal(url);
      }
    } catch {
      event.preventDefault();
    }
  });

  win.webContents.setWindowOpenHandler(({ url }) => {
    try {
      const parsed = new URL(url);
      if (parsed.protocol === 'http:' || parsed.protocol === 'https:') {
        void shell.openExternal(url);
      }
    } catch {
      // Ignore malformed external URLs.
    }
    return { action: 'deny' };
  });

  return win;
}
