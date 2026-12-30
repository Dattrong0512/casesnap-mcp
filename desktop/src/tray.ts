import { Menu, nativeImage, Tray, type BrowserWindow } from 'electron';
import { existsSync } from 'node:fs';
import { join } from 'node:path';
import { AI_CLIENTS, type AiClient } from './backend';

export interface TrayCallbacks {
  openWindow(): void;
  connectClient(client: AiClient): void;
  getConnectingClient(): string | null;
  checkStatus(): void;
  quitApp(): void;
}

export function resolveIconPath(): string {
  const candidates = [
    join(import.meta.dirname, '..', 'build', 'tray.png'),
    join(import.meta.dirname, '..', 'build', 'casesnap.ico'),
    join(import.meta.dirname, '..', '..', 'backend', 'CaseSnap.Server', 'Assets', 'tray.png'),
    join(process.resourcesPath || '', 'backend', 'Assets', 'tray.png'),
  ];
  return candidates.find((p) => p && existsSync(p)) || '';
}

export function createAppTray(cb: TrayCallbacks, getWindow: () => BrowserWindow | null): Tray {
  const iconPath = resolveIconPath();
  const img = iconPath ? nativeImage.createFromPath(iconPath) : nativeImage.createEmpty();
  const tray = new Tray(img.isEmpty() ? img : img.resize({ width: 16, height: 16 }));
  tray.setToolTip('CaseSnap MCP');

  const rebuildMenu = () => {
    const visible = Boolean(getWindow()?.isVisible());
    const activeClient = cb.getConnectingClient();
    const menu = Menu.buildFromTemplate([
      { label: visible ? 'Focus CaseSnap' : 'Open CaseSnap', click: cb.openWindow },
      {
        label: activeClient ? `Connect AI client (${activeClient}…)` : 'Connect AI client',
        submenu: AI_CLIENTS.map((client) => ({
          label: client.label,
          enabled: !activeClient,
          click: () => cb.connectClient(client),
        })),
      },
      { label: 'Host Status', click: cb.checkStatus },
      { type: 'separator' },
      { label: 'Quit CaseSnap', click: cb.quitApp },
    ]);
    tray.setContextMenu(menu);
  };

  rebuildMenu();
  tray.on('click', () => cb.openWindow());
  tray.on('double-click', () => cb.openWindow());
  tray.on('right-click', () => {
    rebuildMenu();
    tray.popUpContextMenu();
  });

  return tray;
}
