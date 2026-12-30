import assert from 'node:assert/strict';
import crypto from 'node:crypto';
import fs from 'node:fs';
import net from 'node:net';
import os from 'node:os';
import path from 'node:path';
import readline from 'node:readline';
import { spawn, spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import { createAuth123Server } from '../fixtures/auth123-app/server.mjs';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const repoRoot = path.resolve(__dirname, '..');
const fixtureDir = path.resolve(repoRoot, 'fixtures/auth123-app');

const EXPECTED_TOOLS = [
  'add_evidence',
  'create_run',
  'export_report',
  'get_evidence',
  'get_run',
  'register_pages',
  'register_tests',
  'run_browser_test',
  'search_context',
  'sync_pages',
  'update_coverage',
  'update_result',
];

const ACCEPTANCE_CRITERIA = [
  {
    id: 'AC-01',
    description:
      'After 4 wrong password attempts, the user can still sign in with the right password; the 5th failure locks the account.',
  },
  {
    id: 'AC-02',
    description:
      'While the account is locked, signing in with the correct password is still rejected and stays on /login.',
  },
  {
    id: 'AC-03',
    description:
      'An admin can unlock the locked account, after which the user can sign in successfully.',
  },
];

const UNIT_CASES = [
  {
    caseId: 'U01',
    acIds: ['AC-01'],
    title: 'Lockout transition from 4th to 5th failed login attempt',
    expected: '4 failures keep account unlocked; 5th failure locks the account',
    externalTestId:
      'tests.test_lockout.TestLockoutPolicy.test_u01_lock_transition_fourth_to_fifth_failure',
  },
  {
    caseId: 'U02',
    acIds: ['AC-02'],
    title: 'Authentication policy rejects locked account even with valid password',
    expected: 'authenticate() returns authenticated=False and reason=account_locked',
    externalTestId:
      'tests.test_lockout.TestLockoutPolicy.test_u02_locked_account_rejected_even_with_valid_password',
  },
  {
    caseId: 'U03',
    acIds: ['AC-03'],
    title: 'Admin role unlocks account and user can authenticate afterward',
    expected: 'Non-admin unlock is rejected; admin unlock clears lock and login succeeds',
    externalTestId:
      'tests.test_lockout.TestLockoutPolicy.test_u03_admin_can_unlock_and_user_can_authenticate',
  },
];

function loginSubmitSteps(username, password) {
  return [
    { action: 'fill', locator: 'testid:username', value: username },
    { action: 'fill', locator: 'testid:password', value: password },
    { action: 'click', locator: 'role:button:Sign in' },
  ];
}

function buildAuth123Cases() {
  const unitInputs = UNIT_CASES.map((u) => ({
    caseId: u.caseId,
    type: 'unit',
    acIds: u.acIds,
    title: u.title,
    expected: u.expected,
    expectedSource: 'Ticket AC',
    externalTestId: u.externalTestId,
    required: true,
  }));

  const browserInputs = [
    {
      caseId: 'E01',
      type: 'browser',
      acIds: ['AC-01'],
      title: 'Guest fails 4 logins then signs in with valid password',
      expected: 'User reaches /dashboard with welcome message for e01_user',
      expectedSource: 'Ticket AC',
      pageId: 'login',
      role: 'guest',
      required: true,
      steps: [
        { action: 'open', pageId: 'login', role: 'guest' },
        ...loginSubmitSteps('e01_user', 'WrongPassword!'),
        { action: 'text', locator: 'testid:auth-error', value: '1/5' },
        ...loginSubmitSteps('e01_user', 'WrongPassword!'),
        { action: 'text', locator: 'testid:auth-error', value: '2/5' },
        ...loginSubmitSteps('e01_user', 'WrongPassword!'),
        { action: 'text', locator: 'testid:auth-error', value: '3/5' },
        ...loginSubmitSteps('e01_user', 'WrongPassword!'),
        { action: 'text', locator: 'testid:auth-error', value: '4/5' },
        ...loginSubmitSteps('e01_user', 'CorrectPass1!'),
      ],
      assertions: [
        { action: 'url', value: '/dashboard' },
        { action: 'visible', locator: 'testid:dashboard-welcome' },
        { action: 'text', locator: 'testid:dashboard-welcome', value: 'e01_user' },
      ],
    },
    {
      caseId: 'E02',
      type: 'browser',
      acIds: ['AC-01'],
      title: 'Guest fails 5 logins and sees locked account status',
      expected: 'User remains on /login with visible lockout banner',
      expectedSource: 'Ticket AC',
      pageId: 'login',
      role: 'guest',
      required: true,
      steps: [
        { action: 'open', pageId: 'login', role: 'guest' },
        ...loginSubmitSteps('e02_user', 'WrongPassword!'),
        { action: 'text', locator: 'testid:auth-error', value: '1/5' },
        ...loginSubmitSteps('e02_user', 'WrongPassword!'),
        { action: 'text', locator: 'testid:auth-error', value: '2/5' },
        ...loginSubmitSteps('e02_user', 'WrongPassword!'),
        { action: 'text', locator: 'testid:auth-error', value: '3/5' },
        ...loginSubmitSteps('e02_user', 'WrongPassword!'),
        { action: 'text', locator: 'testid:auth-error', value: '4/5' },
        ...loginSubmitSteps('e02_user', 'WrongPassword!'),
      ],
      assertions: [
        { action: 'url', value: '/login' },
        { action: 'visible', locator: 'testid:lockout-banner' },
        { action: 'text', locator: 'testid:lockout-banner', value: 'Account is locked' },
      ],
    },
    {
      caseId: 'E03',
      type: 'browser',
      acIds: ['AC-02'],
      title: 'Locked user with valid password stays on login page',
      expected: 'User remains on /login and sees Account is locked banner',
      expectedSource: 'Ticket AC',
      pageId: 'login',
      role: 'guest',
      required: true,
      steps: [
        { action: 'open', pageId: 'login', role: 'guest' },
        ...loginSubmitSteps('e03_user', 'CorrectPass1!'),
      ],
      assertions: [
        { action: 'url', value: '/login' },
        { action: 'visible', locator: 'testid:lockout-banner' },
        { action: 'text', locator: 'testid:lockout-banner', value: 'Account is locked' },
      ],
    },
    {
      caseId: 'E04',
      type: 'browser',
      acIds: ['AC-03'],
      title: 'Admin unlocks account then guest signs in cleanly',
      expected: 'Admin sets e04_user Active and guest reaches /dashboard',
      expectedSource: 'Ticket AC',
      pageId: 'users',
      role: 'admin',
      required: true,
      steps: [
        { action: 'open', pageId: 'users', role: 'admin' },
        { action: 'click', locator: 'testid:unlock-e04_user' },
        { action: 'text', locator: 'testid:status-e04_user', value: 'Active' },
        { action: 'open', pageId: 'login', role: 'guest' },
        ...loginSubmitSteps('e04_user', 'CorrectPass1!'),
      ],
      assertions: [
        { action: 'url', value: '/dashboard' },
        { action: 'visible', locator: 'testid:dashboard-welcome' },
        { action: 'text', locator: 'testid:dashboard-welcome', value: 'e04_user' },
      ],
    },
  ];

  return [...unitInputs, ...browserInputs];
}

export function resolveDefaultExePath(rootDir = repoRoot) {
  const candidates = [
    path.join(rootDir, 'artifacts', 'publish', 'CaseSnap.Server.exe'),
    path.join(rootDir, 'src', 'CaseSnap.Server', 'bin', 'Release', 'net10.0', 'CaseSnap.Server.exe'),
    path.join(rootDir, 'src', 'CaseSnap.Server', 'bin', 'Debug', 'net10.0', 'CaseSnap.Server.exe'),
    path.join(rootDir, 'artifacts', 'publish', 'CaseSnap.Server'),
  ];
  return candidates.find((p) => fs.existsSync(p)) ?? candidates[0];
}

async function findFreePort(host = '127.0.0.1') {
  return await new Promise((resolve, reject) => {
    const srv = net.createServer();
    srv.once('error', reject);
    srv.listen(0, host, () => {
      const addr = srv.address();
      const port = typeof addr === 'object' && addr ? addr.port : 0;
      srv.close((err) => (err ? reject(err) : resolve(port)));
    });
  });
}

function createStdioMcpClient(exePath, env, rpcTimeoutMs = 30000) {
  const child = spawn(exePath, ['stdio'], {
    env,
    stdio: ['pipe', 'pipe', 'pipe'],
  });

  const stderrLines = [];
  child.stderr.on('data', (chunk) => {
    stderrLines.push(chunk.toString('utf8'));
  });

  const pending = new Map();
  let nextId = 1;
  let exited = false;
  let exitInfo = null;

  const rl = readline.createInterface({ input: child.stdout });
  rl.on('line', (line) => {
    const trimmed = line.trim();
    if (!trimmed) return;
    let msg;
    try {
      msg = JSON.parse(trimmed);
    } catch {
      return;
    }
    if (msg.id === undefined || msg.id === null) return;
    const waiter = pending.get(msg.id);
    if (!waiter) return;
    clearTimeout(waiter.timer);
    pending.delete(msg.id);
    waiter.resolve(msg);
  });

  const failAll = (reason) => {
    for (const [id, waiter] of pending.entries()) {
      clearTimeout(waiter.timer);
      waiter.reject(new Error(`${reason} (id=${id}). stderr:\n${stderrLines.join('')}`));
    }
    pending.clear();
  };

  child.on('error', (err) => {
    exited = true;
    exitInfo = `spawn error: ${err.message}`;
    failAll(exitInfo);
  });

  child.on('exit', (code, signal) => {
    exited = true;
    exitInfo = `stdio process exited (code=${code}, signal=${signal})`;
    failAll(exitInfo);
  });

  async function request(method, params) {
    if (exited) {
      throw new Error(`Cannot send ${method}: ${exitInfo}. stderr:\n${stderrLines.join('')}`);
    }
    const id = nextId++;
    const payload = JSON.stringify({ jsonrpc: '2.0', id, method, params });
    return await new Promise((resolve, reject) => {
      const timer = setTimeout(() => {
        pending.delete(id);
        reject(
          new Error(
            `JSON-RPC timeout after ${rpcTimeoutMs}ms waiting for ${method} (id=${id}). stderr:\n${stderrLines.join('')}`
          )
        );
      }, rpcTimeoutMs);
      pending.set(id, { resolve, reject, timer });
      child.stdin.write(`${payload}\n`);
    });
  }

  async function callTool(name, args) {
    const response = await request('tools/call', { name, arguments: args });
    if (response.error) {
      throw new Error(`Tool ${name} JSON-RPC error ${response.error.code}: ${response.error.message}`);
    }
    const result = response.result;
    if (!result) {
      throw new Error(`Tool ${name} returned empty result`);
    }
    if (result.isError) {
      const detail = result.content?.[0]?.text ?? JSON.stringify(result);
      throw new Error(`Tool ${name} returned isError=true: ${detail}`);
    }
    if (result.structuredContent !== undefined) {
      return result.structuredContent;
    }
    const text = result.content?.[0]?.text;
    return text ? JSON.parse(text) : result;
  }

  async function close() {
    rl.close();
    if (!exited) {
      child.stdin.end();
      await new Promise((resolve) => {
        const timer = setTimeout(() => {
          child.kill();
          resolve();
        }, 5000);
        child.once('exit', () => {
          clearTimeout(timer);
          resolve();
        });
      });
    }
  }

  return { request, callTool, close, getStderr: () => stderrLines.join('') };
}

const PYTHON = process.platform === 'win32' ? 'python' : 'python3';

function runPythonUnitTest(externalTestId) {
  const start = Date.now();
  // The external test agent measures the Python fixture, using only standard library tooling.
  const script = `
import dis, json, pathlib, sys, trace, types, unittest
target = pathlib.Path("lockout_policy.py").resolve()
tracer = trace.Trace(count=True, trace=False)
def run():
    suite = unittest.defaultTestLoader.loadTestsFromName(sys.argv[1])
    return unittest.TextTestRunner(verbosity=2).run(suite).wasSuccessful()
ok = tracer.runfunc(run)
def executable(code):
    result = {line for _, line in dis.findlinestarts(code) if line and line > 0}
    for item in code.co_consts:
        if isinstance(item, types.CodeType):
            result.update(executable(item))
    return result
lines = executable(compile(target.read_bytes(), str(target), "exec"))
hits = {n for (path, n), count in tracer.results().counts.items() if count and path == str(target)}
print(json.dumps({"lines": sorted(lines), "hits": sorted(hits & lines)}))
sys.exit(0 if ok else 1)
`;
  const res = spawnSync(PYTHON, ['-c', script, externalTestId], {
    cwd: fixtureDir,
    encoding: 'utf8',
    timeout: 30000,
  });
  const durationMs = Math.max(1, Date.now() - start);
  const output = [
    `$ ${PYTHON} unittest + trace ${externalTestId}`,
    `exit_code=${res.status}`,
    res.stdout?.trim() || '',
    res.stderr?.trim() || '',
  ]
    .filter(Boolean)
    .join('\n');

  return {
    passed: res.status === 0,
    measured: res.status === 0 ? JSON.parse(res.stdout) : null,
    durationMs,
    output,
  };
}

// Validates ZIP against the EvidenceService.Export contract: entries == manifest.files + manifest.json,
// every manifest sha256/size matches, counts agree, safe paths, default exports exclude sensitive kinds.
function verifyZipArchive(zipPath, expected) {
  const script = `
import hashlib, json, sys, zipfile
p = sys.argv[1]
exp = json.loads(sys.argv[2])
with zipfile.ZipFile(p, 'r') as zf:
    assert zf.testzip() is None, 'corrupt zip'
    names = zf.namelist()
    assert len(names) == len(set(names)), f'Duplicate entries: {names}'
    for n in names:
        assert not n.startswith('/') and '..' not in n.split('/') and ':' not in n, f'Unsafe entry path: {n}'
    for req in ('index.html', 'manifest.json', 'results.json'):
        assert req in names, f'Missing {req}: {names}'
    manifest = json.loads(zf.read('manifest.json').decode('utf-8'))
    results = json.loads(zf.read('results.json').decode('utf-8'))
    assert results, 'results.json empty'
    files = manifest['files']
    paths = [f['path'] for f in files]
    assert sorted(paths + ['manifest.json']) == sorted(names), f'Manifest/entries mismatch: {paths} vs {names}'
    for f in files:
        data = zf.read(f['path'])
        assert hashlib.sha256(data).hexdigest() == f['sha256'].lower(), f'sha256 mismatch: {f["path"]}'
        assert len(data) == f['sizeBytes'], f'size mismatch: {f["path"]}'
    artifacts = [n for n in names if n.startswith('artifacts/')]
    assert manifest['artifactCount'] == len(artifacts), f'artifactCount {manifest["artifactCount"]} != {len(artifacts)}'
    assert manifest['fileCount'] == len(names), f'fileCount {manifest["fileCount"]} != {len(names)}'
    assert manifest['fileCount'] == exp['fileCount'], f'fileCount {manifest["fileCount"]} != response {exp["fileCount"]}'
    for k in ('exportId', 'runId', 'ticketId', 'scope'):
        assert manifest[k] == exp[k], f'manifest.{k}={manifest[k]!r} expected {exp[k]!r}'
    assert manifest['format'] == 'zip'
    assert manifest['includeSensitive'] is False, 'MCP export must not include sensitive artifacts'
    assert manifest['scopedCaseCount'] == exp['caseCount'], f'scopedCaseCount {manifest["scopedCaseCount"]}'
    kinds = sorted(set(f.get('kind') for f in files))
    assert 'trace' not in kinds and 'video' not in kinds, f'Sensitive kinds leaked: {kinds}'
    excluded = manifest.get('excludedSensitiveArtifacts') or []
    excluded = len(excluded) if isinstance(excluded, (list, dict)) else int(excluded)
    assert excluded >= exp['minExcludedSensitive'], f'excludedSensitiveArtifacts {excluded} < {exp["minExcludedSensitive"]}'
    print(json.dumps({'entries': names, 'artifactCount': len(artifacts), 'manifestKeys': list(manifest.keys()), 'hasResults': bool(results), 'kinds': kinds, 'excludedSensitive': excluded}))
`;
  const res = spawnSync(PYTHON, ['-c', script, zipPath, JSON.stringify(expected)], {
    encoding: 'utf8',
    timeout: 15000,
  });
  assert.equal(
    res.status,
    0,
    `ZIP verification failed for ${zipPath}:\nstdout: ${res.stdout}\nstderr: ${res.stderr}`
  );
  return JSON.parse(res.stdout.trim());
}

// export_report intentionally omits local paths: resolve the file inside the owned <dataDir>/exports by exportId + extension.
function resolveExportFile(dataDir, exp, ext) {
  assert.equal(exp.downloadUrl, `/api/exports/${exp.exportId}`, 'export_report must return downloadUrl');
  assert.equal(exp.localPath, undefined, 'export_report must not expose localPath');
  const root = fs.realpathSync(path.join(dataDir, 'exports'));
  const matches = fs.readdirSync(root).filter((n) => n.endsWith(`-${exp.exportId}${ext}`));
  assert.equal(matches.length, 1, `Expected exactly one ${ext} export for ${exp.exportId} in ${root}, got ${matches}`);
  const full = fs.realpathSync(path.join(root, matches[0]));
  const rel = path.relative(root, full);
  assert.ok(rel && !rel.startsWith('..') && !path.isAbsolute(rel), `Export escapes exports dir: ${full}`);
  const bytes = fs.readFileSync(full);
  assert.equal(bytes.length, exp.sizeBytes, `Export size mismatch for ${exp.exportId}`);
  assert.equal(crypto.createHash('sha256').update(bytes).digest('hex'), String(exp.sha256).toLowerCase());
  return full;
}

// Exports run-scope HTML + ZIP (sensitive excluded by default) and validates both.
async function exportAndVerify({ mcp, nextReqId, dataDir, run, label, htmlMatches, minExcludedSensitive }) {
  const { runId } = run.created;
  const exportBase = { runId, scope: 'run' };

  const html = await mcp.callTool('export_report', {
    ...exportBase,
    requestId: nextReqId(`export-html-${label}`),
    format: 'html',
  });
  assert.equal(html.runId, runId);
  assert.equal(html.format, 'html');
  assert.equal(html.scope, 'run');
  const htmlPath = resolveExportFile(dataDir, html, '.html');
  const htmlContent = fs.readFileSync(htmlPath, 'utf8');
  assert.match(htmlContent, /AUTH-123/);
  for (const re of htmlMatches) assert.match(htmlContent, re);
  for (const cid of ['U01', 'U02', 'U03', 'E01', 'E02', 'E03', 'E04']) {
    assert.ok(htmlContent.includes(cid), `HTML export (${label}) missing case ${cid}`);
  }

  const zip = await mcp.callTool('export_report', {
    ...exportBase,
    requestId: nextReqId(`export-zip-${label}`),
    format: 'zip',
  });
  assert.equal(zip.runId, runId);
  assert.equal(zip.format, 'zip');
  assert.equal(zip.scope, 'run');
  const zipPath = resolveExportFile(dataDir, zip, '.zip');
  const zipInfo = verifyZipArchive(zipPath, {
    exportId: zip.exportId,
    runId,
    ticketId: 'AUTH-123',
    scope: 'run',
    fileCount: zip.fileCount,
    caseCount: 7,
    minExcludedSensitive,
  });
  assert.ok(zipInfo.artifactCount >= 7, `Expected >=7 artifacts in ZIP (${label}), got ${zipInfo.artifactCount}`);

  return { html, zip, htmlPath, zipPath, zipValid: true, zipInfo };
}

async function pollUntil(fn, { timeoutMs = 120000, intervalMs = 500, label = 'condition' } = {}) {
  const deadline = Date.now() + timeoutMs;
  let lastValue;
  while (Date.now() < deadline) {
    lastValue = await fn();
    if (lastValue.done) return lastValue.value;
    await new Promise((r) => setTimeout(r, intervalMs));
  }
  throw new Error(`Timed out after ${timeoutMs}ms waiting for ${label}. Last state: ${JSON.stringify(lastValue?.value)}`);
}

async function executeRevisionRun({
  mcp,
  nextReqId,
  projectId,
  environment,
  revision,
  contextVersion,
  timeoutMs,
}) {
  // 1. create_run
  const created = await mcp.callTool('create_run', {
    requestId: nextReqId(`create-run-${revision}`),
    projectId,
    ticketId: 'AUTH-123',
    title: `AUTH-123 account lockout (${revision})`,
    environment,
    revision,
    acceptanceCriteria: ACCEPTANCE_CRITERIA,
  });
  const runId = created.runId;
  assert.ok(runId, 'create_run must return runId');

  // 2. register_tests (structured BrowserStep + unit cases, no simulation props)
  const registered = await mcp.callTool('register_tests', {
    requestId: nextReqId(`register-tests-${revision}`),
    runId,
    contextVersion: String(contextVersion),
    cases: buildAuth123Cases(),
  });
  assert.equal(registered.planLocked, true);
  assert.equal(registered.browserCaseCount, 4);
  assert.equal(registered.unitCaseCount, 3);
  assert.deepEqual(registered.uncoveredAcIds, []);

  const attemptByCase = new Map();
  for (const c of registered.cases) {
    const attemptId = c.attempts?.[0]?.attemptId;
    assert.ok(attemptId, `Expected initial attemptId for case ${c.caseId}`);
    attemptByCase.set(c.caseId, attemptId);
  }

  // 3. run_browser_test (async queue)
  const queued = await mcp.callTool('run_browser_test', {
    requestId: nextReqId(`run-browser-${revision}`),
    runId,
    caseIds: ['E01', 'E02', 'E03', 'E04'],
  });
  assert.equal(queued.queuedCount, 4);

  // 4. Execute real external Python unittest for U01, U02, U03:
  //    Running -> add_evidence (log) -> final Passed/Failed
  const measured = new Map();
  for (const u of UNIT_CASES) {
    const attemptId = attemptByCase.get(u.caseId);

    await mcp.callTool('update_result', {
      requestId: nextReqId(`unit-running-${revision}-${u.caseId}`),
      runId,
      caseId: u.caseId,
      attemptId,
      status: 'Running',
      summary: `Executing ${u.externalTestId} via python unittest`,
    });

    const outcome = runPythonUnitTest(u.externalTestId);
    if (outcome.measured) {
      for (const n of outcome.measured.lines) {
        if (!measured.has(n)) measured.set(n, []);
        if (outcome.measured.hits.includes(n)) measured.get(n).push(u.caseId);
      }
    }

    const added = await mcp.callTool('add_evidence', {
      requestId: nextReqId(`unit-log-${revision}-${u.caseId}`),
      runId,
      caseId: u.caseId,
      attemptId,
      kind: 'log',
      fileName: `${u.caseId.toLowerCase()}-${revision}-unittest.log`,
      contentType: 'text/plain',
      contentText: outcome.output,
      isSensitive: false,
    });
    assert.ok(added.artifactId, `add_evidence must return artifactId for ${u.caseId}`);

    const updated = await mcp.callTool('update_result', {
      requestId: nextReqId(`unit-final-${revision}-${u.caseId}`),
      runId,
      caseId: u.caseId,
      attemptId,
      status: outcome.passed ? 'Passed' : 'Failed',
      summary: outcome.passed
        ? `python unittest passed (${u.externalTestId})`
        : `python unittest failed (${u.externalTestId})`,
      durationMs: outcome.durationMs,
      actual: outcome.passed ? 'unittest exited 0 (OK)' : 'unittest exited non-zero',
      diagnostics: outcome.passed ? [] : [outcome.output.slice(0, 1000)],
    });
    assert.equal(updated.attempt.status, 'Passed', `External unit test ${u.caseId} must pass`);
  }

  const source = fs.readFileSync(path.join(fixtureDir, 'lockout_policy.py'), 'utf8').split(/\r?\n/);
  const diff = Array.from(measured, ([n, testIds]) => ({
    oldLine: n, newLine: n, kind: 'context', text: source[n - 1], testIds, covered: testIds.length > 0,
  }));
  const lines = { covered: diff.filter(row => row.covered).length, total: diff.length };
  const uncoveredLines = diff.filter(row => !row.covered).map(row => row.newLine);
  assert.ok(lines.covered > 0, 'Python trace must capture executed policy lines');
  await mcp.callTool('update_coverage', {
    requestId: nextReqId(`coverage-${revision}`), runId, projectId, revision, lines,
    sourceTool: 'Python trace (lockout policy)', measurementScope: 'project', measuredAt: new Date().toISOString(),
    files: [{ path: 'lockout_policy.py', lines, uncoveredLines, diff }],
  });

  // 5. Poll get_run until async browser queue completes
  let afterSeq = 0;
  const pipeline = await pollUntil(
    async () => {
      const state = await mcp.callTool('get_run', { runId, afterSeq });
      if (typeof state.seq === 'number' && state.seq > afterSeq) {
        afterSeq = state.seq;
      }
      const terminal = ['Completed', 'Cancelled', 'Interrupted'].includes(state.status);
      return { done: terminal, value: state };
    },
    { timeoutMs, intervalMs: 500, label: `run ${runId} (${revision}) completion` }
  );

  assert.equal(pipeline.coverage.revision, revision);
  assert.equal(pipeline.coverage.lines.covered, lines.covered);
  assert.ok(pipeline.coverage.files[0].diff.some(row =>
    row.text.includes('account.failed_attempts += 1') && row.testIds.includes('U01')));

  // 6. get_evidence
  const evidence = await mcp.callTool('get_evidence', { runId });

  return { created, pipeline, evidence };
}

function summarizeEvidence(evidenceView) {
  const byCase = new Map((evidenceView.cases ?? []).map((c) => [c.caseId, c]));
  const kindsFor = (caseId) => {
    const c = byCase.get(caseId);
    const arts = (c?.attempts ?? []).flatMap((a) => a.artifacts ?? []).filter((a) => !a.isDeleted);
    return new Set(arts.map((a) => a.kind));
  };

  const e01 = kindsFor('E01');
  const e02 = kindsFor('E02');
  const e03 = kindsFor('E03');
  const e04 = kindsFor('E04');
  const u01 = kindsFor('U01');
  const u02 = kindsFor('U02');
  const u03 = kindsFor('U03');

  return {
    defaultCaseId: evidenceView.defaultCaseId,
    e03HasScreenshot: e03.has('screenshot'),
    e03HasTrace: e03.has('trace'),
    e03HasVideo: e03.has('video'),
    allBrowserHaveScreenshot:
      e01.has('screenshot') && e02.has('screenshot') && e03.has('screenshot') && e04.has('screenshot'),
    allUnitHaveLog: u01.has('log') && u02.has('log') && u03.has('log'),
    kindsByCase: {
      E01: [...e01],
      E02: [...e02],
      E03: [...e03],
      E04: [...e04],
      U01: [...u01],
      U02: [...u02],
      U03: [...u03],
    },
  };
}

export async function runAuth123Acceptance({
  exePath,
  dataDir = null,
  port = null,
  timeoutMs = 120000,
  keepTempData = true,
} = {}) {
  assert.ok(exePath, 'exePath is required');
  const absExePath = path.resolve(exePath);
  assert.ok(fs.existsSync(absExePath), `CaseSnap executable not found at ${absExePath}`);

  let resolvedDataDir;
  if (dataDir) {
    resolvedDataDir = path.resolve(dataDir);
    fs.mkdirSync(resolvedDataDir, { recursive: true });
  } else {
    const tmpBase = os.tmpdir();
    fs.mkdirSync(tmpBase, { recursive: true });
    resolvedDataDir = fs.mkdtempSync(path.join(tmpBase, 'casesnap-accept-auth123-'));
  }

  const resolvedPort = port ?? (await findFreePort('127.0.0.1'));
  const fixturePort = await findFreePort('127.0.0.1');

  const childEnv = {
    ...process.env,
    CaseSnap__DataDirectory: resolvedDataDir,
    CaseSnap__Port: String(resolvedPort),
  };

  let reqCounter = 0;
  const nextReqId = (tag) => `accept-${tag}-${++reqCounter}-${crypto.randomUUID().slice(0, 8)}`;

  let fixture = await createAuth123Server({
    host: '127.0.0.1',
    port: fixturePort,
    revision: 'rev-buggy-1',
    bugLockedLogin: true,
  });

  const mcp = createStdioMcpClient(absExePath, childEnv, Math.min(timeoutMs, 20000));
  let stopExitCode = null;
  let stopOutput = '';

  try {
    // 1. initialize + tools/list
    const initResp = await mcp.request('initialize', {
      protocolVersion: '2025-03-26',
      capabilities: {},
      clientInfo: { name: 'casesnap-acceptance', version: '1.0.0' },
    });
    assert.ok(initResp.result?.protocolVersion, 'initialize must return protocolVersion');

    const listResp = await mcp.request('tools/list', {});
    const toolNames = (listResp.result?.tools ?? []).map((t) => t.name).sort();
    assert.deepEqual(toolNames, EXPECTED_TOOLS, 'tools/list must expose the exact 12 CaseSnap tools');

    const projectId = 'auth123-demo';

    // 2. register_pages (3 pages + distinct roles)
    const regPages = await mcp.callTool('register_pages', {
      requestId: nextReqId('register-pages'),
      projectId,
      environment: fixture.baseUrl,
      pages: [
        {
          pageId: 'login',
          url: `${fixture.baseUrl}/login`,
          description: 'Guest login page with username, password, sign-in button, and lockout feedback',
          note: 'Locks after 5 failed attempts',
          role: 'guest',
          readyCondition: 'testid:login-form',
        },
        {
          pageId: 'users',
          url: `${fixture.baseUrl}/users`,
          description: 'Admin user lockout management page with status and unlock controls',
          note: 'Admin role unlocks locked users',
          role: 'admin',
          readyCondition: 'testid:users-table',
        },
        {
          pageId: 'orders',
          url: `${fixture.baseUrl}/orders`,
          description: 'Unrelated orders catalog control page',
          note: 'Control page unrelated to authentication',
          role: 'guest',
          readyCondition: 'testid:orders-table',
        },
      ],
    });
    assert.equal(regPages.savedCount, 3);

    // 3. sync_pages (supports both sync completion and async job polling via get_run)
    let syncRes = await mcp.callTool('sync_pages', {
      requestId: nextReqId('sync-pages'),
      projectId,
      pageIds: ['login', 'users', 'orders'],
    });
    assert.ok(syncRes.jobId, 'sync_pages must return jobId');
    if (syncRes.status !== 'Completed') {
      syncRes = await pollUntil(
        async () => {
          const job = await mcp.callTool('get_run', { jobId: syncRes.jobId });
          const status = job.status ?? job.job?.status;
          const done = ['Completed', 'Failed', 'Cancelled'].includes(status);
          return { done, value: { ...job, status } };
        },
        { timeoutMs, intervalMs: 500, label: `sync_pages job ${syncRes.jobId}` }
      );
    }
    assert.equal(syncRes.status, 'Completed');
    const contextVersion = syncRes.contextVersion ?? regPages.contextVersion ?? 1;

    // 4. search_context (model optional: semantic or keyword both valid)
    const guestSearch = await mcp.callTool('search_context', {
      projectId,
      query: 'login password lockout',
      role: 'guest',
      topK: 5,
    });
    assert.ok(guestSearch.searchMode, 'search_context must report searchMode');
    assert.ok(
      (guestSearch.pages ?? []).some((p) => p.pageId === 'login'),
      'search_context(guest) must match login page'
    );

    const adminSearch = await mcp.callTool('search_context', {
      projectId,
      query: 'admin unlock locked user',
      role: 'admin',
      topK: 5,
    });
    assert.ok(
      (adminSearch.pages ?? []).some((p) => p.pageId === 'users'),
      'search_context(admin) must match users page'
    );

    // 5. Revision 1 (buggy): 7/7 completed, 6 pass, 1 fail (E03), 2/3 AC passed
    const run1Raw = await executeRevisionRun({
      mcp,
      nextReqId,
      projectId,
      environment: fixture.baseUrl,
      revision: 'rev-buggy-1',
      contextVersion,
      timeoutMs,
    });
    const run1EvidenceSummary = summarizeEvidence(run1Raw.evidence);

    assert.equal(run1Raw.pipeline.status, 'Completed');
    assert.equal(run1Raw.pipeline.verdict, 'Failed');
    assert.equal(run1Raw.pipeline.progress.totalCases, 7);
    assert.equal(run1Raw.pipeline.progress.completedCases, 7);
    assert.equal(run1Raw.pipeline.progress.passedCases, 6);
    assert.equal(run1Raw.pipeline.progress.failedCases, 1);
    assert.equal(run1Raw.pipeline.progress.acTotal, 3);
    assert.equal(run1Raw.pipeline.progress.acPassed, 2);

    const run1CaseMap = new Map(run1Raw.pipeline.cases.map((c) => [c.caseId, c.status]));
    assert.equal(run1CaseMap.get('U01'), 'Passed');
    assert.equal(run1CaseMap.get('U02'), 'Passed');
    assert.equal(run1CaseMap.get('U03'), 'Passed');
    assert.equal(run1CaseMap.get('E01'), 'Passed');
    assert.equal(run1CaseMap.get('E02'), 'Passed');
    assert.equal(run1CaseMap.get('E03'), 'Failed');
    assert.equal(run1CaseMap.get('E04'), 'Passed');

    assert.ok(run1EvidenceSummary.e03HasScreenshot, 'Run 1 E03 missing screenshot');
    assert.ok(run1EvidenceSummary.e03HasTrace, 'Run 1 E03 missing trace');
    assert.ok(run1EvidenceSummary.e03HasVideo, 'Run 1 E03 missing video');
    assert.ok(run1EvidenceSummary.allBrowserHaveScreenshot, 'Run 1 browser cases missing screenshot');
    assert.ok(run1EvidenceSummary.allUnitHaveLog, 'Run 1 unit cases missing log');

    // Run 1 (failing) exports: E03 trace/video are sensitive and must be excluded by default
    const run1Exports = await exportAndVerify({
      mcp,
      nextReqId,
      dataDir: resolvedDataDir,
      run: run1Raw,
      label: 'run1',
      htmlMatches: [/Failed/],
      minExcludedSensitive: 2,
    });

    // 6. Switch fixture to fixed revision on the same port
    await fixture.close();
    fixture = await createAuth123Server({
      host: '127.0.0.1',
      port: fixturePort,
      revision: 'rev-fixed-2',
      bugLockedLogin: false,
    });

    // 7. Revision 2 (fixed): 7/7 completed, 7 pass, 0 fail, 3/3 AC passed
    const run2Raw = await executeRevisionRun({
      mcp,
      nextReqId,
      projectId,
      environment: fixture.baseUrl,
      revision: 'rev-fixed-2',
      contextVersion,
      timeoutMs,
    });
    const run2EvidenceSummary = summarizeEvidence(run2Raw.evidence);

    assert.equal(run2Raw.pipeline.status, 'Completed');
    assert.equal(run2Raw.pipeline.verdict, 'Passed');
    assert.equal(run2Raw.pipeline.progress.totalCases, 7);
    assert.equal(run2Raw.pipeline.progress.completedCases, 7);
    assert.equal(run2Raw.pipeline.progress.passedCases, 7);
    assert.equal(run2Raw.pipeline.progress.failedCases, 0);
    assert.equal(run2Raw.pipeline.progress.acTotal, 3);
    assert.equal(run2Raw.pipeline.progress.acPassed, 3);
    assert.ok(run2EvidenceSummary.allBrowserHaveScreenshot, 'Run 2 browser cases missing screenshot');
    assert.ok(run2EvidenceSummary.allUnitHaveLog, 'Run 2 unit cases missing log');

    // 8. Export HTML and ZIP for Run 2 (and verify offline artifacts)
    const run2Exports = await exportAndVerify({
      mcp,
      nextReqId,
      dataDir: resolvedDataDir,
      run: run2Raw,
      label: 'run2',
      htmlMatches: [/Passed/],
      minExcludedSensitive: 0,
    });

    // 9. Preservation: Run 1 remains intact after Run 2
    const run1After = await mcp.callTool('get_run', { runId: run1Raw.created.runId });
    const run1EvidenceAfter = await mcp.callTool('get_evidence', { runId: run1Raw.created.runId });
    const run1EvSummaryAfter = summarizeEvidence(run1EvidenceAfter);
    const run1E03ArtifactsIntact =
      run1EvSummaryAfter.e03HasScreenshot &&
      run1EvSummaryAfter.e03HasTrace &&
      run1EvSummaryAfter.e03HasVideo;

    assert.equal(run1After.verdict, 'Failed');
    assert.equal(run1After.progress.failedCases, 1);
    assert.equal(run1After.progress.acPassed, 2);
    assert.equal(run1E03ArtifactsIntact, true);

    await mcp.close();
    const stopRes = spawnSync(absExePath, ['stop'], {
      env: childEnv,
      encoding: 'utf8',
      timeout: 15000,
    });
    stopExitCode = stopRes.status;
    stopOutput = `${stopRes.stdout ?? ''}${stopRes.stderr ?? ''}`.trim();

    return {
      exePath: absExePath,
      dataDir: resolvedDataDir,
      port: resolvedPort,
      tools: toolNames,
      searchModes: { guest: guestSearch.searchMode, admin: adminSearch.searchMode },
      run1: {
        created: run1Raw.created,
        pipeline: run1Raw.pipeline,
        evidence: run1EvidenceSummary,
      },
      run2: {
        created: run2Raw.created,
        pipeline: run2Raw.pipeline,
        evidence: run2EvidenceSummary,
      },
      preservation: {
        run1Verdict: run1After.verdict,
        run1E03ArtifactsIntact,
      },
      exports: { run1: run1Exports, run2: run2Exports },
      stopExitCode,
      stopOutput,
    };
  } finally {
    await mcp.close().catch(() => {});
    await fixture.close().catch(() => {});
    if (stopExitCode === null) {
      const stopRes = spawnSync(absExePath, ['stop'], {
        env: childEnv,
        encoding: 'utf8',
        timeout: 15000,
      });
      stopExitCode = stopRes.status;
    }
    if (!keepTempData) {
      fs.rmSync(resolvedDataDir, { recursive: true, force: true });
    }
  }
}

const isMain = process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url);
if (isMain) {
  const args = process.argv.slice(2);
  const getArg = (flag, fallback = null) => {
    const idx = args.indexOf(flag);
    return idx >= 0 && args[idx + 1] ? args[idx + 1] : fallback;
  };
  const exePath = getArg('--exe', process.env.CASESNAP_EXE ?? resolveDefaultExePath(repoRoot));
  const dataDir = getArg('--data-dir', null);
  const portArg = getArg('--port', null);
  const timeoutArg = getArg('--timeout-ms', null);

  try {
    const report = await runAuth123Acceptance({
      exePath,
      dataDir,
      port: portArg ? Number(portArg) : null,
      timeoutMs: timeoutArg ? Number(timeoutArg) : 120000,
      keepTempData: true,
    });

    console.log('\n=== AUTH-123 Acceptance Passed ===');
    console.log(`Executable:      ${report.exePath}`);
    console.log(`Isolated Data:   ${report.dataDir} (kept for manual UI inspection)`);
    console.log(`Search Modes:    guest=${report.searchModes.guest}, admin=${report.searchModes.admin}`);
    console.log(`Run 1 (buggy):   ${report.run1.created.runId} · ${report.run1.pipeline.verdict} · ${report.run1.created.url}`);
    console.log(`  Evidence URL:  ${report.run1.created.evidenceUrl}`);
    console.log(`Run 2 (fixed):   ${report.run2.created.runId} · ${report.run2.pipeline.verdict} · ${report.run2.created.url}`);
    console.log(`  Evidence URL:  ${report.run2.created.evidenceUrl}`);
    console.log(`Run 1 HTML:      ${report.exports.run1.htmlPath}`);
    console.log(`Run 1 ZIP:       ${report.exports.run1.zipPath}`);
    console.log(`Run 2 HTML:      ${report.exports.run2.htmlPath}`);
    console.log(`Run 2 ZIP:       ${report.exports.run2.zipPath}`);
    console.log(`Host Stop Exit:  ${report.stopExitCode}`);
  } catch (err) {
    console.error('\n=== AUTH-123 Acceptance Failed ===');
    console.error(err?.stack ?? err);
    process.exitCode = 1;
  }
}
