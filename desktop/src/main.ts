import { app, dialog, shell, type BrowserWindow, type Tray } from 'electron';
import { getBackendStatus, getFreshPairUrl, startAndPairBackend, type BackendHandle } from './backend';
import { statusPage } from './errorPage';
import { createAppTray } from './tray';
import { createMainWindow } from './window';

const APP_ID = 'io.github.dattrong0512.casesnap';

let mainWindow: BrowserWindow | null = null;
let tray: Tray | null = null;
let backend: BackendHandle | null = null;
let quitting = false;
let connecting = false;

function showWindow(): void {
  if (!mainWindow || mainWindow.isDestroyed()) {
    mainWindow = createMainWindow({
      getAllowedOrigin: () => backend?.origin || null,
      onRetry: () => void connectBackend(),
      onQuit: quitApp,
      isQuitting: () => quitting,
    });
    void connectBackend();
    return;
  }
  if (mainWindow.isMinimized()) mainWindow.restore();
  mainWindow.show();
  mainWindow.focus();
}

async function connectBackend(): Promise<void> {
  if (connecting) return;
  connecting = true;
  mainWindow?.loadURL(statusPage('Starting CaseSnap…', 'Connecting to the local CaseSnap host.'));
  try {
    backend = await startAndPairBackend();
    await mainWindow?.loadURL(backend.pairUrl);
  } catch (err) {
    const msg = err instanceof Error ? err.message : 'Unable to start CaseSnap.Server.';
    mainWindow?.loadURL(statusPage('Could not start CaseSnap', msg, true));
  } finally {
    connecting = false;
  }
}

async function openInBrowser(): Promise<void> {
  try {
    const target = backend ? await getFreshPairUrl(backend.exe) : (await startAndPairBackend()).pairUrl;
    await shell.openExternal(target);
  } catch (err) {
    dialog.showErrorBox('CaseSnap MCP', err instanceof Error ? err.message : 'Could not open browser.');
  }
}

async function checkStatus(): Promise<void> {
  if (!backend) {
    dialog.showMessageBox({ title: 'CaseSnap MCP', message: 'Host is not connected yet.' });
    return;
  }
  const text = await getBackendStatus(backend.exe);
  dialog.showMessageBox({ title: 'CaseSnap MCP — Host Status', message: text });
}

function quitApp(): void {
  quitting = true;
  tray?.destroy();
  tray = null;
  app.quit();
}

app.enableSandbox();
app.setAppUserModelId(APP_ID);

if (!app.requestSingleInstanceLock()) {
  app.quit();
} else {
  app.on('second-instance', () => showWindow());
  app.on('before-quit', () => {
    quitting = true;
  });
  app.on('window-all-closed', () => {
    // Keep app running in system tray on Windows/Linux until user chooses Quit.
    if (process.platform === 'darwin') return;
    if (quitting) app.quit();
  });

  app.whenReady().then(() => {
    tray = createAppTray(
      {
        openWindow: showWindow,
        openInBrowser: () => void openInBrowser(),
        checkStatus: () => void checkStatus(),
        quitApp,
      },
      () => mainWindow
    );
    showWindow();
  });
}
