import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import { createAuth123Server } from '../../fixtures/auth123-app/server.mjs';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const fixtureDir = path.resolve(__dirname, '../../fixtures/auth123-app');

async function postForm(baseUrl, pathname, fields, cookie = '') {
  const body = new URLSearchParams(fields).toString();
  const headers = { 'content-type': 'application/x-www-form-urlencoded' };
  if (cookie) headers.cookie = cookie;
  const res = await fetch(`${baseUrl}${pathname}`, {
    method: 'POST',
    headers,
    body,
    redirect: 'manual',
  });
  const setCookie = res.headers.get('set-cookie')?.split(';')[0] ?? cookie;
  const location = res.headers.get('location');
  if (res.status >= 300 && res.status < 400 && location) {
    const nextUrl = new URL(location, baseUrl);
    const follow = await fetch(nextUrl, {
      headers: setCookie ? { cookie: setCookie } : {},
    });
    return {
      status: follow.status,
      url: follow.url,
      html: await follow.text(),
      cookie: setCookie,
    };
  }
  return {
    status: res.status,
    url: res.url,
    html: await res.text(),
    cookie: setCookie,
  };
}

test('AUTH-123 fixture buggy revision reproduces E01/E02/E04 pass and E03 intentional fail', async () => {
  const app = await createAuth123Server({
    host: '127.0.0.1',
    port: 0,
    revision: 'rev-buggy-1',
    bugLockedLogin: true,
  });

  try {
    // Pages exist: login (guest), users (admin), orders (control)
    for (const route of ['/login', '/users', '/orders']) {
      const res = await fetch(`${app.baseUrl}${route}`);
      assert.equal(res.status, 200, `Expected 200 on ${route}`);
      const html = await res.text();
      assert.match(html, /rev-buggy-1/);
    }

    // E01: 4 wrong logins, then correct password succeeds into /dashboard
    for (let i = 1; i <= 4; i++) {
      const attempt = await postForm(app.baseUrl, '/login', {
        username: 'e01_user',
        password: 'WrongPassword!',
      });
      assert.match(attempt.url, /\/login$/);
      assert.doesNotMatch(attempt.html, /data-testid="lockout-banner"/);
    }
    const e01Ok = await postForm(app.baseUrl, '/login', {
      username: 'e01_user',
      password: 'CorrectPass1!',
    });
    assert.match(e01Ok.url, /\/dashboard$/);
    assert.match(e01Ok.html, /data-testid="dashboard-welcome"/);
    assert.match(e01Ok.html, /e01_user/);

    // E02: 5 wrong logins locks the account
    let e02Last;
    for (let i = 1; i <= 5; i++) {
      e02Last = await postForm(app.baseUrl, '/login', {
        username: 'e02_user',
        password: 'WrongPassword!',
      });
    }
    assert.match(e02Last.url, /\/login$/);
    assert.match(e02Last.html, /data-testid="lockout-banner"/);
    assert.match(e02Last.html, /Account is locked/i);

    // E03 (buggy): pre-locked user enters Dashboard despite being locked
    const e03Buggy = await postForm(app.baseUrl, '/login', {
      username: 'e03_user',
      password: 'CorrectPass1!',
    });
    assert.match(e03Buggy.url, /\/dashboard$/);

    // E04: admin unlocks pre-locked e04_user on /users, then guest logs in
    const usersBefore = await (await fetch(`${app.baseUrl}/users`)).text();
    assert.match(usersBefore, /data-testid="status-e04_user"[^>]*>Locked/);

    const unlocked = await postForm(app.baseUrl, '/users/e04_user/unlock', {});
    assert.match(unlocked.url, /\/users$/);
    assert.match(unlocked.html, /data-testid="status-e04_user"[^>]*>Active/);

    const e04Login = await postForm(app.baseUrl, '/login', {
      username: 'e04_user',
      password: 'CorrectPass1!',
    });
    assert.match(e04Login.url, /\/dashboard$/);
    assert.match(e04Login.html, /e04_user/);
  } finally {
    await app.close();
  }
});

test('AUTH-123 fixture fixed revision rejects locked user on E03 and stays on /login', async () => {
  const app = await createAuth123Server({
    host: '127.0.0.1',
    port: 0,
    revision: 'rev-fixed-2',
    bugLockedLogin: false,
  });

  try {
    const e03Fixed = await postForm(app.baseUrl, '/login', {
      username: 'e03_user',
      password: 'CorrectPass1!',
    });
    assert.match(e03Fixed.url, /\/login$/);
    assert.match(e03Fixed.html, /data-testid="lockout-banner"/);
    assert.match(e03Fixed.html, /Account is locked/i);
  } finally {
    await app.close();
  }
});

test('External Python unittest suite executes real U01, U02, U03 cases', () => {
  const cases = [
    'tests.test_lockout.TestLockoutPolicy.test_u01_lock_transition_fourth_to_fifth_failure',
    'tests.test_lockout.TestLockoutPolicy.test_u02_locked_account_rejected_even_with_valid_password',
    'tests.test_lockout.TestLockoutPolicy.test_u03_admin_can_unlock_and_user_can_authenticate',
  ];

  for (const testId of cases) {
    const res = spawnSync('python', ['-m', 'unittest', '-v', testId], {
      cwd: fixtureDir,
      encoding: 'utf8',
    });
    assert.equal(
      res.status,
      0,
      `Expected python unittest ${testId} to pass.\nstdout:\n${res.stdout}\nstderr:\n${res.stderr}`
    );
    assert.match(`${res.stdout}\n${res.stderr}`, /OK/);
  }
});
