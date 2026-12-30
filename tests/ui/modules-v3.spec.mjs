import { test, expect } from '@playwright/test';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const REPO_ROOT = path.resolve(__dirname, '..', '..');
const ORIGIN = 'http://casesnap.local';

const STATIC_FILES = {
  '/shared/shell.css': { file: 'preview/shell.css', type: 'text/css; charset=utf-8' },
  '/shared/detail.css': { file: 'preview/detail.css', type: 'text/css; charset=utf-8' },
  '/shared/profiles.css': { file: 'preview/profiles.css', type: 'text/css; charset=utf-8' },
  '/live-profiles.js': { file: 'src/CaseSnap.Server/wwwroot/live-profiles.js', type: 'application/javascript; charset=utf-8' },
  '/live-detail.js': { file: 'src/CaseSnap.Server/wwwroot/live-detail.js', type: 'application/javascript; charset=utf-8' },
};

const HARNESS_HTML = `<!DOCTYPE html>
<html lang="en" data-theme="light">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <link rel="stylesheet" href="/shared/shell.css">
  <link rel="stylesheet" href="/shared/detail.css">
  <link rel="stylesheet" href="/shared/profiles.css">
</head>
<body style="margin:0;height:100vh;display:flex;">
  <div id="detail-root" style="width:460px;height:100vh;"></div>
</body>
</html>`;

const TINY_PNG = Buffer.from(
  'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=',
  'base64'
);

async function mountStaticRoutes(page) {
  await page.route(`${ORIGIN}/**`, async (route) => {
    const reqUrl = new URL(route.request().url());
    const pathname = reqUrl.pathname;

    if (pathname === '/' || pathname === '/harness.html') {
      return route.fulfill({ status: 200, contentType: 'text/html; charset=utf-8', body: HARNESS_HTML });
    }

    if (STATIC_FILES[pathname]) {
      const entry = STATIC_FILES[pathname];
      const fullPath = path.join(REPO_ROOT, entry.file);
      const body = fs.readFileSync(fullPath, 'utf8');
      return route.fulfill({ status: 200, contentType: entry.type, body });
    }

    if (pathname.startsWith('/api/artifacts/')) {
      if (pathname.endsWith('.png')) {
        return route.fulfill({ status: 200, contentType: 'image/png', body: TINY_PNG });
      }
      if (pathname.endsWith('.webm')) {
        return route.fulfill({ status: 200, contentType: 'video/webm', body: Buffer.from('') });
      }
      return route.fulfill({ status: 200, contentType: 'application/zip', body: Buffer.from('PK') });
    }

    return route.fallback();
  });
}

test.describe('live-profiles.js', () => {
  test('loadAccount and openProfiles CRUD with security invariants', async ({ page }) => {
    await mountStaticRoutes(page);

    const state = {
      activeId: 'p1',
      profiles: [
        {
          id: 'p1',
          url: 'http://localhost:5173',
          name: 'QA <img src=x onerror=alert(1)>',
          role: 'Admin',
          username: 'qa@local.test',
          note: 'Use <b>test</b> account',
          hasPassword: true,
        },
        {
          id: 'p2',
          url: 'http://localhost:5173',
          name: 'Viewer',
          role: '',
          username: 'view@local.test',
          note: '',
          hasPassword: false,
        },
      ],
    };

    const requests = [];

    await page.route(`${ORIGIN}/api/profiles**`, async (route) => {
      const req = route.request();
      const url = new URL(req.url());
      const method = req.method();
      const headers = req.headers();
      const body = method === 'POST' ? JSON.parse(req.postData() || '{}') : null;
      requests.push({ method, pathname: url.pathname, headers, body });

      if (method === 'GET' && url.pathname === '/api/profiles') {
        return route.fulfill({
          status: 200,
          contentType: 'application/json',
          body: JSON.stringify({ profiles: state.profiles, activeId: state.activeId }),
        });
      }

      if (method === 'POST' && url.pathname === '/api/profiles') {
        expect(headers['x-casesnap']).toBe('1');
        if (body.id) {
          const existing = state.profiles.find((p) => p.id === body.id);
          existing.name = body.name;
          existing.role = body.role || '';
          existing.username = body.username;
          existing.note = body.note || '';
          if (body.password) existing.hasPassword = true;
          state.activeId = existing.id;
        } else {
          const created = {
            id: 'p3',
            url: body.url,
            name: body.name,
            role: body.role || '',
            username: body.username,
            note: body.note || '',
            hasPassword: Boolean(body.password),
          };
          state.profiles.push(created);
          state.activeId = created.id;
        }
        return route.fulfill({
          status: 200,
          contentType: 'application/json',
          body: JSON.stringify({ profiles: state.profiles, activeId: state.activeId }),
        });
      }

      if (method === 'POST' && url.pathname === '/api/profiles/select') {
        expect(headers['x-casesnap']).toBe('1');
        state.activeId = body.id;
        return route.fulfill({
          status: 200,
          contentType: 'application/json',
          body: JSON.stringify({ profiles: state.profiles, activeId: state.activeId }),
        });
      }

      if (method === 'POST' && url.pathname === '/api/profiles/delete') {
        expect(headers['x-casesnap']).toBe('1');
        state.profiles = state.profiles.filter((p) => p.id !== body.id);
        state.activeId = state.profiles[0]?.id || '';
        return route.fulfill({
          status: 200,
          contentType: 'application/json',
          body: JSON.stringify({ profiles: state.profiles, activeId: state.activeId }),
        });
      }

      return route.fulfill({ status: 404 });
    });

    await page.goto(`${ORIGIN}/harness.html`);

    const label = await page.evaluate(async () => {
      const mod = await import('/live-profiles.js');
      return mod.loadAccount('proj-1', 'http://localhost:5173');
    });
    expect(label).toBe('QA <img src=x onerror=alert(1)>');

    await page.evaluate(async () => {
      window.__changedLabels = [];
      const mod = await import('/live-profiles.js');
      await mod.openProfiles('proj-1', 'http://localhost:5173', (lbl) => {
        window.__changedLabels.push(lbl);
      });
    });

    const dialog = page.locator('dialog.pf-dialog');
    await expect(dialog).toBeVisible();

    // Exact 6 fields present and XSS escaped
    await expect(dialog.locator('[data-testid="profile-url"]')).toHaveValue('http://localhost:5173');
    await expect(dialog.locator('[data-testid="profile-name"]')).toHaveValue('QA <img src=x onerror=alert(1)>');
    await expect(dialog.locator('[data-testid="profile-role"]')).toHaveValue('Admin');
    await expect(dialog.locator('[data-testid="profile-username"]')).toHaveValue('qa@local.test');
    await expect(dialog.locator('[data-testid="profile-password"]')).toHaveValue('');
    await expect(dialog.locator('[data-testid="profile-note"]')).toHaveValue('Use <b>test</b> account');
    await expect(dialog.locator('img')).toHaveCount(0);

    // Edit without password -> blank password omitted (kept on server)
    await dialog.locator('[data-testid="profile-name"]').fill('QA Updated');
    await dialog.locator('[data-testid="profile-save"]').click();

    await expect.poll(() => requests.filter((r) => r.pathname === '/api/profiles' && r.method === 'POST').length).toBe(1);
    const editReq = requests.find((r) => r.pathname === '/api/profiles' && r.method === 'POST');
    expect(editReq.body.id).toBe('p1');
    expect(editReq.body.name).toBe('QA Updated');
    expect(editReq.body.password).toBeUndefined();

    // Select second profile
    await dialog.locator('[data-testid="profile-account"]').selectOption('p2');
    await expect.poll(() => requests.filter((r) => r.pathname === '/api/profiles/select').length).toBe(1);

    // Create new profile with password -> password cleared from DOM & not in storage
    await dialog.locator('[data-testid="profile-new"]').click();
    await dialog.locator('[data-testid="profile-name"]').fill('New Admin');
    await dialog.locator('[data-testid="profile-username"]').fill('new@local.test');
    await dialog.locator('[data-testid="profile-password"]').fill('s3cr3t-pass');
    await dialog.locator('[data-testid="profile-save"]').click();

    await expect.poll(() => requests.filter((r) => r.pathname === '/api/profiles' && r.method === 'POST').length).toBe(2);
    await expect(dialog.locator('[data-testid="profile-password"]')).toHaveValue('');
    const htmlAfterSave = await dialog.innerHTML();
    expect(htmlAfterSave).not.toContain('s3cr3t-pass');
    const storageDump = await page.evaluate(() => JSON.stringify({ ls: localStorage, ss: sessionStorage }));
    expect(storageDump).not.toContain('s3cr3t-pass');

    // Delete active profile
    await dialog.locator('[data-testid="profile-delete"]').click();
    await dialog.locator('[data-testid="profile-delete-confirm"]').click();
    await expect.poll(() => requests.filter((r) => r.pathname === '/api/profiles/delete').length).toBe(1);

    const changed = await page.evaluate(() => window.__changedLabels);
    expect(changed.length).toBeGreaterThanOrEqual(3);
  });
});

test.describe('live-detail.js', () => {
  test('renders escaped details, validates same-origin artifacts, zoom lightbox, and live replay controls + 409 resume', async ({ page }) => {
    await mountStaticRoutes(page);

    let reproState = {
      runId: 'run-1',
      caseId: 'E03',
      status: 'Idle',
      step: 0,
      totalSteps: 3,
      stepLabel: '',
      elapsedMs: 0,
      history: [
        {
          id: 'rep-1',
          status: 'Failed',
          summary: 'Still failed at step 3',
          durationMs: 1450,
          completedAt: '2026-12-30T10:00:00Z',
          artifacts: [
            {
              artifactId: 'a-shot',
              kind: 'screenshot',
              contentType: 'image/png',
              fileName: 'replay.png',
              url: '/api/artifacts/replay.png',
              isSensitive: false,
            },
            {
              artifactId: 'a-evil',
              kind: 'trace',
              contentType: 'application/zip',
              fileName: 'evil.zip',
              url: 'https://evil.example/steal.zip',
              isSensitive: false,
            },
          ],
        },
      ],
    };

    let duplicateNextStart = true;
    const actions = [];

    await page.route(`${ORIGIN}/api/runs/run-1/cases/E03/reproduce`, async (route) => {
      const req = route.request();
      const method = req.method();
      if (method === 'GET') {
        return route.fulfill({
          status: 200,
          contentType: 'application/json',
          body: JSON.stringify(reproState),
        });
      }

      expect(req.headers()['x-casesnap']).toBe('1');
      const body = JSON.parse(req.postData() || '{}');
      actions.push(body.action);

      if (body.action === 'start' && duplicateNextStart) {
        duplicateNextStart = false;
        reproState = { ...reproState, status: 'Running', step: 1, totalSteps: 3, stepLabel: 'Open /login', elapsedMs: 420 };
        return route.fulfill({ status: 409, contentType: 'application/json', body: JSON.stringify({ error: 'Already running' }) });
      }
      if (body.action === 'pause') {
        reproState = { ...reproState, status: 'Paused', step: 2, stepLabel: 'Submit form', elapsedMs: 900 };
      } else if (body.action === 'resume') {
        reproState = { ...reproState, status: 'Running', step: 2, stepLabel: 'Submit form', elapsedMs: 1100 };
      } else if (body.action === 'stop') {
        reproState = { ...reproState, status: 'Cancelled', step: 2, stepLabel: 'Stopped', elapsedMs: 1250 };
      }

      return route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify(reproState),
      });
    });

    await page.goto(`${ORIGIN}/harness.html`);

    await page.evaluate(async () => {
      window.__refreshed = 0;
      const { mountLiveDetail } = await import('/live-detail.js');
      window.__cleanup = mountLiveDetail({
        root: document.getElementById('detail-root'),
        run: { id: 'run-1', project: 'proj-1', ticket: 'AUTH-123', url: 'http://localhost:5173' },
        item: {
          id: 'E03',
          name: 'Locked <script>window.__xss=1</script> login',
          type: 'Browser',
          status: 'Failed',
          error: 'Expected lockout banner',
          image: '/api/artifacts/shot.png',
          video: '/api/artifacts/video.webm',
          trace: 'javascript:alert(1)',
          raw: {
            expected: 'Lockout banner visible',
            actual: 'Redirected to /dashboard',
            steps: [
              { title: 'Open /login', target: '/login', status: 'Passed', durationMs: 220 },
              { title: 'Assert lockout', target: '[data-testid="lockout"]', status: 'Failed', durationMs: 510 },
            ],
          },
          artifacts: [
            { artifactId: 't1', kind: 'trace', fileName: 'trace.zip', url: '/api/artifacts/trace.zip', isSensitive: false },
          ],
        },
        autoReproduce: true,
        close: () => {},
        refresh: () => { window.__refreshed += 1; },
      });
    });

    const root = page.locator('#detail-root');
    await expect(root.locator('.cs-d-title')).toContainText('Locked <script>window.__xss=1</script> login');
    expect(await page.evaluate(() => window.__xss)).toBeUndefined();

    // Cross-origin & javascript: URLs blocked
    expect(await root.innerHTML()).not.toContain('javascript:alert(1)');
    expect(await root.innerHTML()).not.toContain('evil.example');

    // Duplicate start 409 resumed live state via GET
    await expect(root.locator('[data-testid="repro-live"]')).toBeVisible();
    await expect(root.locator('[data-testid="repro-live"]')).toContainText('Open /login');

    // Pause -> Resume -> Stop
    await root.locator('[data-testid="repro-pause"]').click();
    await expect(root.locator('[data-testid="repro-resume"]')).toBeVisible();
    await root.locator('[data-testid="repro-resume"]').click();
    await expect(root.locator('[data-testid="repro-pause"]')).toBeVisible();
    await root.locator('[data-testid="repro-stop"]').click();
    await expect(root.locator('[data-testid="repro-live"]')).toHaveCount(0);

    expect(actions).toEqual(['start', 'pause', 'resume', 'stop']);
    expect(await page.evaluate(() => window.__refreshed)).toBeGreaterThanOrEqual(1);

    // Screenshot zoom lightbox
    await root.locator('[data-testid="detail-shot-open"]').click();
    const dlg = page.locator('dialog.cs-d-dialog');
    await expect(dlg).toBeVisible();
    await dlg.locator('[data-zoom-set="150"]').click();
    await expect(dlg.locator('.cs-d-dlg-img')).toHaveAttribute('data-zoom', '150');
    await dlg.locator('[data-dlg-close]').click();
    await expect(dlg).toHaveCount(0);

    // Collapsed technical section exists and starts closed
    const tech = root.locator('details.cs-d-details').first();
    await expect(tech).not.toHaveAttribute('open', '');

    await page.evaluate(() => window.__cleanup());
  });
});
