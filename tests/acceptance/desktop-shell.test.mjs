import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { registerHooks } from 'node:module';
import { dirname, join, resolve } from 'node:path';
import test from 'node:test';
import { fileURLToPath } from 'node:url';

const repoRoot = resolve(dirname(fileURLToPath(import.meta.url)), '..', '..');
const readDesktop = (...parts) => readFileSync(join(repoRoot, 'desktop', ...parts), 'utf8');

test('tray menu omits Open in Browser action and keeps native tray actions', () => {
  const tray = readDesktop('src', 'tray.ts');

  assert.doesNotMatch(tray, /Open in Browser/i);
  assert.doesNotMatch(tray, /\bopenInBrowser\b/);

  assert.match(tray, /new Tray\(/);
  assert.match(tray, /Menu\.buildFromTemplate\(\[/);
  assert.match(tray, /Focus CaseSnap/);
  assert.match(tray, /Open CaseSnap/);
  assert.match(tray, /Host Status/);
  assert.match(tray, /Quit CaseSnap/);
  assert.match(tray, /tray\.on\('click'/);
  assert.match(tray, /tray\.on\('right-click'/);
});

test('main process removes openInBrowser and unused imports while keeping pairing, single-instance, and tray lifecycle', () => {
  const main = readDesktop('src', 'main.ts');

  assert.doesNotMatch(main, /\bopenInBrowser\b/);
  assert.doesNotMatch(main, /\bgetFreshPairUrl\b/);
  assert.doesNotMatch(main, /import\s*\{[^}]*\bshell\b[^}]*\}\s*from\s*['"]electron['"]/);

  assert.match(main, /app\.enableSandbox\(\)/);
  assert.match(main, /app\.requestSingleInstanceLock\(\)/);
  assert.match(main, /app\.on\('second-instance'/);
  assert.match(main, /startAndPairBackend\(\)/);
  assert.match(main, /loadURL\(backend\.pairUrl\)/);
  assert.match(main, /getBackendStatus\(/);
  assert.match(main, /createAppTray\(/);
  assert.match(main, /window-all-closed/);
});

test('backend pairing enforces loopback origin and drops unused getFreshPairUrl helper', () => {
  const backend = readDesktop('src', 'backend.ts');

  assert.doesNotMatch(backend, /\bgetFreshPairUrl\b/);
  assert.match(backend, /runCli\(exe,\s*\['pair'\]\)/);
  assert.match(backend, /127\.0\.0\.1/);
  assert.match(backend, /localhost/);
});

test('window and preload keep sandbox, IPC bridge, close-to-tray, and navigation guards', () => {
  const win = readDesktop('src', 'window.ts');
  const preload = readDesktop('src', 'preload.ts');

  assert.match(win, /preload:\s*join\(import\.meta\.dirname,\s*'preload\.cjs'\)/);
  assert.match(win, /contextIsolation:\s*true/);
  assert.match(win, /sandbox:\s*true/);
  assert.match(win, /nodeIntegration:\s*false/);
  assert.match(win, /webSecurity:\s*true/);
  assert.match(win, /webviewTag:\s*false/);
  assert.match(win, /Menu\.setApplicationMenu\(null\)/);
  assert.match(win, /win\.on\('close'/);
  assert.match(win, /win\.hide\(\)/);
  assert.match(win, /will-navigate/);
  assert.match(win, /casesnap:\/\/retry/);
  assert.match(win, /casesnap:\/\/quit/);
  assert.match(win, /setWindowOpenHandler/);
  assert.match(win, /action:\s*'deny'/);

  assert.match(preload, /contextBridge\.exposeInMainWorld\('caseSnapDesktop'/);
  assert.match(preload, /isDesktop:\s*true/);
  assert.match(preload, /platform:\s*process\.platform/);
});

test('desktop package.json and package-lock.json root version are 1.1.1', () => {
  const pkg = JSON.parse(readDesktop('package.json'));
  const lock = JSON.parse(readDesktop('package-lock.json'));

  assert.equal(pkg.version, '1.1.1');
  assert.equal(lock.version, '1.1.1');
  assert.equal(lock.packages?.['']?.version, '1.1.1');
});

test('tray menu includes Connect AI client submenu for all supported clients and disables during setup', () => {
  const tray = readDesktop('src', 'tray.ts');
  const backend = readDesktop('src', 'backend.ts');

  assert.match(tray, /Connect AI client/);
  assert.match(tray, /submenu:\s*AI_CLIENTS\.map\(/);
  assert.match(tray, /enabled:\s*!activeClient/);
  assert.match(tray, /cb\.connectClient\(client\)/);

  for (const [id, label] of [
    ['claude', 'Claude Code'],
    ['codex', 'Codex'],
    ['cursor', 'Cursor'],
    ['vscode', 'VS Code'],
    ['gemini', 'Gemini CLI'],
    ['agy', 'Antigravity'],
  ]) {
    assert.match(backend, new RegExp(`id:\\s*'${id}'[^}]*label:\\s*'${label}'`));
  }
});

test('main process confirms before running setup, prevents duplicates, updates tray tooltip, and keeps dialogs concise', () => {
  const main = readDesktop('src', 'main.ts');

  assert.match(main, /async function connectClient\(/);
  assert.match(main, /if\s*\(activeSetupClient\)/);
  assert.match(main, /title:\s*'Connect AI client'/);
  assert.match(main, /Chromium/i);
  assert.match(main, /model/i);
  assert.match(main, /Register CaseSnap MCP/i);
  assert.match(main, /autostart/i);
  assert.match(main, /checkboxChecked:\s*false/);
  assert.match(main, /if\s*\(confirm\.response !== 0\)\s*return;/);
  assert.match(main, /tray\?\.setToolTip\(`CaseSnap MCP — Connecting \$\{client\.label\}…`\)/);
  assert.match(main, /finally\s*\{[\s\S]*activeSetupClient = null;[\s\S]*tray\?\.setToolTip\('CaseSnap MCP'\);/);
  assert.match(main, /setupAiClient\(client,/);
  assert.match(main, /detail:\s*result\.summary/);
  assert.doesNotMatch(main, /showMessageBox[\s\S]*pairUrl/);
});

test('backend setup uses bundled setup flags, respects autostart preference, 20-minute timeout, and sanitizes output', () => {
  const backend = readDesktop('src', 'backend.ts');

  assert.match(backend, /SETUP_TIMEOUT_MS\s*=\s*20 \* 60 \* 1000/);
  assert.match(backend, /\['setup',\s*'--clients',\s*clientId,\s*'--no-open',\s*'--yes'\]/);
  assert.match(backend, /'--autostart'/);
  assert.match(backend, /'--no-autostart'/);
  assert.match(backend, /setup-state\.json/);
  assert.match(backend, /autostartEnabled === true/);
  assert.match(backend, /timeout:\s*SETUP_TIMEOUT_MS/);
  assert.doesNotMatch(backend, /summary:\s*[^\n]*(stdout|stderr|pairUrl)/);
  assert.doesNotMatch(backend, /\$\{[^}]*(stdout|stderr|pairUrl)[^}]*\}/);
});

test('tray setup requires a successful exit and the selected client’s exact registration status', async () => {
  const hooks = registerHooks({
    resolve(name, context, next) {
      if (name === 'electron') return { url: 'data:text/javascript,export const app = {}', shortCircuit: true };
      if (name === 'node:child_process') {
        const stub = `export function execFile(exe, args, opts, cb) {
          const { code, stdout } = JSON.parse(exe);
          cb(code ? { code } : null, stdout);
        }`;
        return { url: 'data:text/javascript,' + encodeURIComponent(stub), shortCircuit: true };
      }
      return next(name, context);
    },
  });
  const { AI_CLIENTS, setupAiClient } = await import('../../desktop/src/backend.ts').finally(() => hooks.deregister());
  const check = async (id, name, status, code = 0) => {
    const stdout = [
      '  Clients:',
      '    - Claude Code        [Conflict] private-log',
      '    - Cursor             [NotInstalled] private-log',
      '    - VS Code            [Registered] private-log',
      `    - ${name.padEnd(18)} [${status}] private-log`,
      '',
    ].join('\r\n');
    const result = await setupAiClient(AI_CLIENTS.find(c => c.id === id), {
      enableAutostart: false, exe: JSON.stringify({ code, stdout }),
    });
    assert.doesNotMatch(result.summary, /private-log/);
    return result;
  };
  for (const status of ['NotInstalled', 'Pending', 'Detected', 'Failed', 'NotRegistered']) {
    const result = await check('codex', 'Codex CLI', status);
    assert.equal(result.ok, false, status);
    assert.doesNotMatch(result.summary, /conflicting/);
  }
  assert.equal((await check('codex', 'Codex CLI extension', 'Registered')).ok, false);
  assert.equal((await check('codex', 'Codex CLI', 'Registered', 1)).ok, false);
  assert.equal((await check('codex', 'Codex CLI', 'Registered')).ok, true);
  assert.equal((await check('agy', 'Antigravity (agy)', 'Connected')).ok, true);
  assert.match((await check('gemini', 'Gemini CLI', 'NotInstalled', 1)).summary, /not detected/);
});

test('packaged host refresh checks public assets and requires explicit consent before restarting', async (t) => {
  const main = readDesktop('src', 'main.ts');
  assert.match(main, /app\.isPackaged/);
  assert.match(main, /buttons: \['Later', 'Restart host'\]/);
  assert.match(main, /defaultId: 0,\s*cancelId: 0/);
  assert.match(main, /response === 1/);
  const calls = [];
  globalThis.caseSnapTestCalls = calls;
  process.resourcesPath = repoRoot;
  t.after(() => {
    delete globalThis.caseSnapTestCalls;
    delete process.resourcesPath;
  });
  const hooks = registerHooks({
    resolve(name, context, next) {
      const stubs = {
        electron: 'export const app = { isPackaged: true }',
        'node:fs': `export const existsSync = () => true;
          export const readFileSync = () => '<script type="module" crossorigin src="/assets/index-current.js"></script>'`,
        'node:child_process': `export function execFile(exe, args, opts, cb) {
          globalThis.caseSnapTestCalls.push(args[0]);
          cb(null, "http://127.0.0.1:5278/pair?token=fresh");
        }`,
      };
      if (stubs[name]) return { url: 'data:text/javascript,' + encodeURIComponent(stubs[name]), shortCircuit: true };
      return next(name, context);
    },
  });
  const { refreshBundledHost } = await import('../../desktop/src/backend.ts?host-refresh').finally(() => hooks.deregister());
  const host = { exe: 'CaseSnap.Server.exe', origin: 'http://127.0.0.1:5278', pairUrl: 'http://127.0.0.1:5278/pair?token=private' };
  let html = '<script src="/assets/index-current.js"></script>';
  const probe = t.mock.method(globalThis, 'fetch', async () => {
    if (!html) throw new Error('offline');
    return new Response(html, { headers: { 'content-type': 'text/html' } });
  });
  let prompts = 0;
  const decline = async () => { prompts++; return false; };
  assert.equal(await refreshBundledHost(host, decline), host);
  const [url, options] = probe.mock.calls[0].arguments;
  assert.equal(new URL(url).href, host.origin + '/');
  assert.equal(options.redirect, 'error');
  assert.ok(options.signal instanceof AbortSignal);
  html = '';
  assert.equal(await refreshBundledHost(host, decline), host);
  assert.equal(prompts, 0);
  html = '<!doctype html><html><body>CaseSnap legacy</body></html>';
  assert.equal(await refreshBundledHost(host, decline), host);
  assert.equal(prompts, 1);
  assert.deepEqual(calls, []);
  html = '<script src="/assets/index-older.js"></script>';
  const fresh = await refreshBundledHost(host, async () => true);
  assert.deepEqual(calls, ['stop', 'pair']);
  assert.equal(fresh.pairUrl, host.origin + '/pair?token=fresh');
});

test('README uses casesnap.png logo, minimal desktop install + tray connect steps, and omits Open in Browser', () => {
  const readme = readFileSync(join(repoRoot, 'README.md'), 'utf8');

  assert.match(readme, /<img\s+src="frontend\/public\/casesnap\.png"\s+alt="CaseSnap MCP logo"\s+width="96"\s*\/>/);
  assert.doesNotMatch(readme, /frontend\/public\/casesnap\.png[^>]*height=/);
  assert.match(readme, /Connect AI client/);
  assert.match(readme, /system tray/i);
  assert.doesNotMatch(readme, /casesnap-mcp-desktop-\d|127\.0\.0\.1:5278\/runs/);
  assert.match(readme, /select .*AUTH-123.*desktop app/i);
  assert.doesNotMatch(readme, /Open in Browser/i);
});

test('frontend/index.html uses /app-icon.png favicon instead of svg', () => {
  const html = readFileSync(join(repoRoot, 'frontend', 'index.html'), 'utf8');

  assert.match(html, /<link\s+rel="icon"\s+type="image\/png"\s+href="\/app-icon\.png"\s*\/>/);
  assert.doesNotMatch(html, /favicon\.svg/i);
});
