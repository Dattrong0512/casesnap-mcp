import { execFile } from 'node:child_process';
import { existsSync } from 'node:fs';
import { join } from 'node:path';
import { app } from 'electron';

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

export async function getFreshPairUrl(exe: string): Promise<string> {
  return runCli(exe, ['pair']);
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
