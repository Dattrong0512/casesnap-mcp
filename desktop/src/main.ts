import { app, dialog, type BrowserWindow, type Tray } from 'electron';
import {
  getBackendStatus,
  hasPriorAutostartEnabled,
  refreshBundledHost,
  setupAiClient,
  startAndPairBackend,
  type AiClient,
  type BackendHandle,
} from './backend';
import { statusPage } from './errorPage';
import { createAppTray } from './tray';
import { createMainWindow } from './window';

const APP_ID = 'io.github.dattrong0512.casesnap';

let mainWindow: BrowserWindow | null = null;
let tray: Tray | null = null;
let backend: BackendHandle | null = null;
let quitting = false;
let connecting = false;
let askedToRestart = false;
let activeSetupClient: string | null = null;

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
    if (app.isPackaged && !askedToRestart) {
      backend = await refreshBundledHost(backend, confirmHostRestart);
    }
    await mainWindow?.loadURL(backend.pairUrl);
  } catch (err) {
    const msg = err instanceof Error ? err.message.replace(/https?:\/\/\S+/gi, '[local host]') : 'Unable to start CaseSnap.Server.';
    mainWindow?.loadURL(statusPage('Could not start CaseSnap', msg, true));
  } finally {
    connecting = false;
  }
}

async function confirmHostRestart(): Promise<boolean> {
  askedToRestart = true;
  const { response } = await dialog.showMessageBox({
    type: 'question',
    title: 'CaseSnap update',
    message: 'Restart the shared host to load this desktop version?',
    detail: 'Restarting can interrupt ongoing tests and connected agents. Choose Later to keep the current host running.',
    buttons: ['Later', 'Restart host'],
    defaultId: 0,
    cancelId: 0,
  });
  return response === 1 && !quitting;
}

async function checkStatus(): Promise<void> {
  if (!backend) {
    dialog.showMessageBox({ title: 'CaseSnap MCP', message: 'Host is not connected yet.' });
    return;
  }
  const text = await getBackendStatus(backend.exe);
  dialog.showMessageBox({ title: 'CaseSnap MCP — Host Status', message: text });
}

async function connectClient(client: AiClient): Promise<void> {
  if (activeSetupClient) {
    await dialog.showMessageBox({
      type: 'info',
      title: 'CaseSnap MCP',
      message: `Already connecting ${activeSetupClient}`,
      detail: 'Please wait for the current setup to finish before starting another.',
    });
    return;
  }

  activeSetupClient = client.label;
  try {
    const priorAutostart = hasPriorAutostartEnabled();
    const confirm = await dialog.showMessageBox({
      type: 'question',
      title: 'Connect AI client',
      message: `Connect ${client.label} to CaseSnap MCP?`,
      detail: [
        'This will:',
        '• Download Playwright Chromium and the local semantic model if not already installed.',
        `• Register CaseSnap MCP with ${client.label}.`,
        priorAutostart
          ? '• Keep your existing Windows autostart preference unless you change it.'
          : '• Leave Windows autostart off unless you check the box below.',
      ].join('\n'),
      buttons: ['Connect', 'Cancel'],
      defaultId: 0,
      cancelId: 1,
      checkboxLabel: priorAutostart
        ? 'Start CaseSnap on Windows sign-in (leave unchecked to keep current setting)'
        : 'Start CaseSnap automatically on Windows sign-in',
      checkboxChecked: false,
    });

    if (confirm.response !== 0) return;

    tray?.setToolTip(`CaseSnap MCP — Connecting ${client.label}…`);
    const result = await setupAiClient(client, {
      exe: backend?.exe,
      enableAutostart: confirm.checkboxChecked,
      preservePriorAutostart: priorAutostart,
    });

    await dialog.showMessageBox({
      type: result.ok ? 'info' : 'error',
      title: 'CaseSnap MCP',
      message: result.ok ? `Connected ${client.label}` : `Could not connect ${client.label}`,
      detail: result.summary,
    });
  } finally {
    activeSetupClient = null;
    tray?.setToolTip('CaseSnap MCP');
  }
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
        connectClient: (client) => void connectClient(client),
        getConnectingClient: () => activeSetupClient,
        checkStatus: () => void checkStatus(),
        quitApp,
      },
      () => mainWindow
    );
    showWindow();
  });
}
