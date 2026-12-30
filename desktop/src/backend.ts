import { execFile, type ExecFileException } from 'node:child_process';
import { existsSync, readFileSync } from 'node:fs';
import { homedir } from 'node:os';
import { join } from 'node:path';
import { app } from 'electron';

export const SETUP_TIMEOUT_MS = 20 * 60 * 1000;

export const AI_CLIENTS = [
  { id: 'claude', label: 'Claude Code' },
  { id: 'codex', label: 'Codex', setupName: 'Codex CLI' },
  { id: 'cursor', label: 'Cursor' },
  { id: 'vscode', label: 'VS Code' },
  { id: 'gemini', label: 'Gemini CLI' },
  { id: 'agy', label: 'Antigravity', setupName: 'Antigravity (agy)' },
] as const;

export type AiClient = (typeof AI_CLIENTS)[number];
export type AiClientId = AiClient['id'];

export interface SetupClientResult {
  ok: boolean;
  summary: string;
}

export interface BackendHandle {
  exe: string;
  pairUrl: string;
  origin: string;
}

export function resolveBackendExe(): string {
  if (app.isPackaged) {
    const bundled = join(process.resourcesPath, 'backend', 'CaseSnap.Server.exe');
    if (existsSync(bundled)) return bundled;
  }

  const localData = process.env.LOCALAPPDATA || '';
  const installed = join(localData, 'casesnap-mcp', 'app', 'CaseSnap.Server.exe');
  const devDebug = join(import.meta.dirname, '..', '..', 'backend', 'CaseSnap.Server', 'bin', 'Debug', 'net10.0', 'CaseSnap.Server.exe');
  const devRelease = join(import.meta.dirname, '..', '..', 'backend', 'CaseSnap.Server', 'bin', 'Release', 'net10.0', 'win-x64', 'CaseSnap.Server.exe');

  for (const candidate of [devDebug, devRelease, installed]) {
    if (existsSync(candidate)) return candidate;
  }

  throw new Error('CaseSnap.Server.exe was not found. Run setup or build backend/CaseSnap.Server first.');
}

function runCli(exe: string, args: string[], timeoutMs = 30_000): Promise<string> {
  return new Promise((resolve, reject) => {
    execFile(exe, args, { windowsHide: true, timeout: timeoutMs }, (err, stdout, stderr) => {
      if (err) {
        reject(new Error(stderr?.trim() || err.message));
        return;
      }
      resolve(stdout.trim());
    });
  });
}

export async function startAndPairBackend(): Promise<BackendHandle> {
  const exe = resolveBackendExe();
  const pairUrl = await runCli(exe, ['pair']);
  const parsed = new URL(pairUrl);
  if (parsed.hostname !== '127.0.0.1' && parsed.hostname !== 'localhost') {
    throw new Error('Backend returned a non-loopback address.');
  }
  return { exe, pairUrl, origin: parsed.origin };
}

export async function getBackendStatus(exe: string): Promise<string> {
  try {
    return await runCli(exe, ['status'], 5_000);
  } catch (err) {
    return err instanceof Error ? err.message : 'Status unavailable.';
  }
}

export async function stopBackend(exe: string): Promise<void> {
  try {
    await runCli(exe, ['stop'], 10_000);
  } catch {
    // Host may already be stopped.
  }
}

// Pairing can reuse an older shared host. Probe its public page without consuming the pairing link.
export async function refreshBundledHost(host: BackendHandle, confirmRestart: () => Promise<boolean>): Promise<BackendHandle> {
  try {
    const bundled = readFileSync(join(process.resourcesPath, 'backend', 'wwwroot', 'index.html'), 'utf8');
    const entry = bundled.match(/<script\b[^>]*\bsrc=["'](\/assets\/[^"']+\.js)["']/i)?.[1];
    if (!entry) return host;
    const response = await fetch(host.origin, { redirect: 'error', signal: AbortSignal.timeout(1200) });
    if (!response.ok || !response.headers.get('content-type')?.startsWith('text/html')) return host;
    const page = await response.text();
    if (!page.trim() || page.includes(entry)) return host;
  } catch {
    return host;
  }
  if (!await confirmRestart()) return host;
  await stopBackend(host.exe);
  return startAndPairBackend();
}

function resolveDataDirectory(): string {
  const override = process.env.CaseSnap__DataDirectory?.trim();
  if (override) return override;
  if (process.platform === 'win32') {
    const localAppData = process.env.LOCALAPPDATA || join(homedir(), 'AppData', 'Local');
    return join(localAppData, 'casesnap-mcp');
  }
  if (process.platform === 'darwin') {
    return join(homedir(), 'Library', 'Application Support', 'casesnap-mcp');
  }
  const xdg = process.env.XDG_DATA_HOME || join(homedir(), '.local', 'share');
  return join(xdg, 'casesnap-mcp');
}

export function hasPriorAutostartEnabled(): boolean {
  try {
    const raw = readFileSync(join(resolveDataDirectory(), 'setup-state.json'), 'utf8');
    const parsed = JSON.parse(raw) as { autostartEnabled?: unknown };
    return parsed?.autostartEnabled === true;
  } catch {
    return false;
  }
}

export function buildSetupArgs(
  clientId: AiClientId,
  enableAutostart: boolean,
  preservePriorAutostart = false
): string[] {
  const args = ['setup', '--clients', clientId, '--no-open', '--yes'];
  if (enableAutostart) {
    args.push('--autostart');
  } else if (!preservePriorAutostart) {
    args.push('--no-autostart');
  }
  return args;
}

function selectedClientStatus(client: AiClient, stdout: string): string | undefined {
  // Setup.PrintSummary lists every client, even when --clients selects just one.
  const name = 'setupName' in client ? client.setupName : client.label;
  const clients = stdout.split(/^  Clients:\r?\n/m)[1]?.split(/\r?\n\r?\n/)[0];
  for (const [, displayName, status] of clients?.matchAll(/^    - (.+?) +\[([A-Za-z]+)\](?: |$)/gm) ?? []) {
    if (displayName === name) return status;
  }
}

function summarizeSetupFailure(clientLabel: string, err: ExecFileException | null, stdout: string, status?: string): string {
  if (err?.killed || err?.code === 'ETIMEDOUT') {
    return `Setup for ${clientLabel} timed out after 20 minutes. Check your connection and try again.`;
  }
  if (status === 'Conflict') {
    return `${clientLabel} already has a conflicting CaseSnap MCP entry. Review its MCP config and try again.`;
  }
  if (status === 'NotInstalled') {
    return `${clientLabel} was not detected on this machine. Install it first, then try again.`;
  }
  if (/^  Chromium +: Failed\b/m.test(stdout)) {
    return 'Could not download or verify Playwright Chromium. Check your network connection and try again.';
  }
  if (/^  E5 Model +: Failed\b/m.test(stdout)) {
    return 'Could not download the local semantic model. Check your network connection and try again.';
  }
  if (/^  MCP Smoke +: Failed\b/m.test(stdout)) {
    return 'CaseSnap MCP self-check failed. Check Host Status and try again.';
  }
  if (status === 'Pending') {
    return `CaseSnap could not verify registration with ${clientLabel}. Restart ${clientLabel} and try again.`;
  }
  return `Setup for ${clientLabel} did not complete. Check Host Status and try again.`;
}

export async function setupAiClient(
  client: AiClient,
  options: { exe?: string; enableAutostart: boolean; preservePriorAutostart?: boolean }
): Promise<SetupClientResult> {
  let exe: string;
  try {
    exe = options.exe || resolveBackendExe();
  } catch {
    return {
      ok: false,
      summary: 'CaseSnap backend was not found. Reinstall CaseSnap and try again.',
    };
  }

  const args = buildSetupArgs(client.id, options.enableAutostart, options.preservePriorAutostart);

  return new Promise((resolve) => {
    execFile(
      exe,
      args,
      { windowsHide: true, timeout: SETUP_TIMEOUT_MS, maxBuffer: 10 * 1024 * 1024 },
      (err, stdout) => {
        const status = selectedClientStatus(client, stdout);
        if (!err && (status === 'Registered' || status === 'Connected')) {
          resolve({
            ok: true,
            summary: `CaseSnap MCP is connected to ${client.label}. Restart ${client.label} if it is currently open.`,
          });
          return;
        }
        const summary = summarizeSetupFailure(client.label, err, stdout, status);
        resolve({ ok: false, summary });
      }
    );
  });
}
