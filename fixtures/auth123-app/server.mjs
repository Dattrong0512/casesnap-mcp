import http from 'node:http';
import crypto from 'node:crypto';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const MAX_FAILED_ATTEMPTS = 5;

function escapeHtml(value) {
  return String(value ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;');
}

function createInitialUsers() {
  return new Map([
    ['e01_user', { username: 'e01_user', password: 'CorrectPass1!', failedAttempts: 0, locked: false }],
    ['e02_user', { username: 'e02_user', password: 'CorrectPass1!', failedAttempts: 0, locked: false }],
    ['e03_user', { username: 'e03_user', password: 'CorrectPass1!', failedAttempts: 5, locked: true }],
    ['e04_user', { username: 'e04_user', password: 'CorrectPass1!', failedAttempts: 5, locked: true }],
  ]);
}

function parseCookies(header) {
  const map = {};
  if (!header) return map;
  for (const part of header.split(';')) {
    const idx = part.indexOf('=');
    if (idx > 0) {
      map[part.slice(0, idx).trim()] = decodeURIComponent(part.slice(idx + 1).trim());
    }
  }
  return map;
}

async function readFormBody(req) {
  const chunks = [];
  for await (const chunk of req) {
    chunks.push(chunk);
  }
  return new URLSearchParams(Buffer.concat(chunks).toString('utf8'));
}

function renderLayout({ title, revision, navActive, body }) {
  return `<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1" />
  <title>${escapeHtml(title)} · AUTH-123 Demo</title>
  <style>
    body { font-family: system-ui, -apple-system, sans-serif; margin: 0; background: #f8fafc; color: #0f172a; }
    header { background: #0f172a; color: #f8fafc; padding: 14px 24px; display: flex; justify-content: space-between; align-items: center; }
    nav a { color: #cbd5e1; margin-right: 16px; text-decoration: none; font-weight: 500; }
    nav a[aria-current="page"] { color: #ffffff; text-decoration: underline; }
    main { max-width: 720px; margin: 32px auto; background: #ffffff; border: 1px solid #e2e8f0; border-radius: 10px; padding: 24px; box-shadow: 0 2px 10px rgba(15, 23, 42, 0.05); }
    .badge { display: inline-block; padding: 3px 10px; border-radius: 999px; font-size: 12px; font-weight: 600; background: #334155; color: #f8fafc; }
    .alert { padding: 12px 14px; border-radius: 8px; margin-bottom: 16px; font-weight: 500; }
    .alert-error { background: #fef2f2; color: #991b1b; border: 1px solid #fecaca; }
    .alert-locked { background: #fff7ed; color: #9a3412; border: 1px solid #fed7aa; }
    .field { margin-bottom: 14px; }
    label { display: block; font-weight: 600; margin-bottom: 6px; }
    input { width: 100%; box-sizing: border-box; padding: 10px 12px; border: 1px solid #cbd5e1; border-radius: 6px; font-size: 14px; }
    button { background: #2563eb; color: #ffffff; border: 0; border-radius: 6px; padding: 10px 16px; font-size: 14px; font-weight: 600; cursor: pointer; }
    button.secondary { background: #475569; }
    table { width: 100%; border-collapse: collapse; margin-top: 12px; }
    th, td { text-align: left; padding: 10px 12px; border-bottom: 1px solid #e2e8f0; }
    .status-locked { color: #b91c1c; font-weight: 700; }
    .status-active { color: #15803d; font-weight: 700; }
  </style>
</head>
<body>
  <header>
    <nav aria-label="Primary">
      <a href="/login"${navActive === 'login' ? ' aria-current="page"' : ''}>Login</a>
      <a href="/users"${navActive === 'users' ? ' aria-current="page"' : ''}>Users (Admin)</a>
      <a href="/orders"${navActive === 'orders' ? ' aria-current="page"' : ''}>Orders</a>
    </nav>
    <span class="badge" data-testid="app-revision">${escapeHtml(revision)}</span>
  </header>
  <main>
    ${body}
  </main>
</body>
</html>`;
}

function renderLoginPage({ revision, username = '', error = null, locked = false }) {
  const banner = locked
    ? `<div role="alert" class="alert alert-locked" data-testid="lockout-banner">Account is locked after ${MAX_FAILED_ATTEMPTS} failed attempts. Contact an administrator to unlock.</div>`
    : error
      ? `<div role="alert" class="alert alert-error" data-testid="auth-error">${escapeHtml(error)}</div>`
      : '';

  return renderLayout({
    title: 'Login',
    revision,
    navActive: 'login',
    body: `
      <h1 data-testid="login-heading">Sign in</h1>
      ${banner}
      <form method="post" action="/login" data-testid="login-form">
        <div class="field">
          <label for="username">Username</label>
          <input id="username" name="username" type="text" required data-testid="username" value="${escapeHtml(username)}" />
        </div>
        <div class="field">
          <label for="password">Password</label>
          <input id="password" name="password" type="password" required data-testid="password" />
        </div>
        <button type="submit" data-testid="login-submit">Sign in</button>
      </form>
    `,
  });
}

function renderDashboardPage({ revision, username }) {
  return renderLayout({
    title: 'Dashboard',
    revision,
    navActive: '',
    body: `
      <h1 data-testid="dashboard-welcome">Welcome, ${escapeHtml(username)}</h1>
      <p data-testid="dashboard-status">Authenticated session active.</p>
      <form method="post" action="/logout">
        <button type="submit" class="secondary" data-testid="logout-button">Sign out</button>
      </form>
    `,
  });
}

function renderUsersPage({ revision, users }) {
  const rows = [...users.values()]
    .map((u) => {
      const statusClass = u.locked ? 'status-locked' : 'status-active';
      const statusLabel = u.locked ? 'Locked' : 'Active';
      const actionCell = u.locked
        ? `<form method="post" action="/users/${encodeURIComponent(u.username)}/unlock">
             <button type="submit" data-testid="unlock-${escapeHtml(u.username)}">Unlock ${escapeHtml(u.username)}</button>
           </form>`
        : `<span data-testid="unlocked-note-${escapeHtml(u.username)}">No action needed</span>`;
      return `
        <tr data-testid="user-row-${escapeHtml(u.username)}">
          <td>${escapeHtml(u.username)}</td>
          <td data-testid="attempts-${escapeHtml(u.username)}">${u.failedAttempts}</td>
          <td><span class="${statusClass}" data-testid="status-${escapeHtml(u.username)}">${statusLabel}</span></td>
          <td>${actionCell}</td>
        </tr>`;
    })
    .join('');

  return renderLayout({
    title: 'Admin Users',
    revision,
    navActive: 'users',
    body: `
      <h1 data-testid="users-heading">User Account Lockout Management</h1>
      <p>Administrator console for reviewing failed attempts and unlocking locked accounts.</p>
      <table data-testid="users-table">
        <thead>
          <tr>
            <th>Username</th>
            <th>Failed Attempts</th>
            <th>Status</th>
            <th>Action</th>
          </tr>
        </thead>
        <tbody>${rows}</tbody>
      </table>
    `,
  });
}

function renderOrdersPage({ revision }) {
  return renderLayout({
    title: 'Orders',
    revision,
    navActive: 'orders',
    body: `
      <h1 data-testid="orders-heading">Recent Orders</h1>
      <p>Unrelated fulfillment catalog page for context isolation control checks.</p>
      <table data-testid="orders-table">
        <thead>
          <tr><th>Order ID</th><th>Item</th><th>Status</th></tr>
        </thead>
        <tbody>
          <tr><td>ORD-1001</td><td>Mechanical Keyboard</td><td>Shipped</td></tr>
          <tr><td>ORD-1002</td><td>USB-C Dock</td><td>Processing</td></tr>
        </tbody>
      </table>
    `,
  });
}

function sendHtml(res, statusCode, html, extraHeaders = {}) {
  res.writeHead(statusCode, {
    'content-type': 'text/html; charset=utf-8',
    'cache-control': 'no-store',
    ...extraHeaders,
  });
  res.end(html);
}

export async function createAuth123Server({
  host = '127.0.0.1',
  port = 0,
  revision = 'rev-buggy-1',
  bugLockedLogin = true,
} = {}) {
  const users = createInitialUsers();
  const sessions = new Map();

  const server = http.createServer(async (req, res) => {
    const url = new URL(req.url ?? '/', `http://${req.headers.host ?? `${host}:${port}`}`);
    const pathname = url.pathname;
    const method = (req.method ?? 'GET').toUpperCase();

    if (method === 'GET' && pathname === '/') {
      res.writeHead(302, { location: '/login' });
      res.end();
      return;
    }

    if (method === 'GET' && pathname === '/login') {
      sendHtml(res, 200, renderLoginPage({ revision }));
      return;
    }

    if (method === 'POST' && pathname === '/login') {
      const form = await readFormBody(req);
      const username = (form.get('username') ?? '').trim();
      const password = form.get('password') ?? '';
      const user = users.get(username);

      if (!user) {
        sendHtml(
          res,
          401,
          renderLoginPage({ revision, username, error: 'Invalid username or password.' })
        );
        return;
      }

      const passwordMatches = password === user.password;

      if (user.locked) {
        // Intentional Section 9 buggy revision: locked account enters Dashboard on matching password.
        if (bugLockedLogin && passwordMatches) {
          const token = crypto.randomBytes(16).toString('hex');
          sessions.set(token, user.username);
          res.writeHead(303, {
            location: '/dashboard',
            'set-cookie': `auth123_session=${token}; HttpOnly; Path=/; SameSite=Lax`,
          });
          res.end();
          return;
        }

        sendHtml(res, 423, renderLoginPage({ revision, username, locked: true }));
        return;
      }

      if (passwordMatches) {
        user.failedAttempts = 0;
        const token = crypto.randomBytes(16).toString('hex');
        sessions.set(token, user.username);
        res.writeHead(303, {
          location: '/dashboard',
          'set-cookie': `auth123_session=${token}; HttpOnly; Path=/; SameSite=Lax`,
        });
        res.end();
        return;
      }

      user.failedAttempts += 1;
      if (user.failedAttempts >= MAX_FAILED_ATTEMPTS) {
        user.locked = true;
        sendHtml(res, 423, renderLoginPage({ revision, username, locked: true }));
        return;
      }

      sendHtml(
        res,
        401,
        renderLoginPage({
          revision,
          username,
          error: `Invalid username or password. Failed attempts: ${user.failedAttempts}/${MAX_FAILED_ATTEMPTS}.`,
        })
      );
      return;
    }

    if (method === 'GET' && pathname === '/dashboard') {
      const cookies = parseCookies(req.headers.cookie);
      const username = cookies.auth123_session ? sessions.get(cookies.auth123_session) : null;
      if (!username) {
        res.writeHead(302, { location: '/login' });
        res.end();
        return;
      }
      sendHtml(res, 200, renderDashboardPage({ revision, username }));
      return;
    }

    if (method === 'POST' && pathname === '/logout') {
      const cookies = parseCookies(req.headers.cookie);
      if (cookies.auth123_session) {
        sessions.delete(cookies.auth123_session);
      }
      res.writeHead(303, {
        location: '/login',
        'set-cookie': 'auth123_session=; Max-Age=0; HttpOnly; Path=/; SameSite=Lax',
      });
      res.end();
      return;
    }

    if (method === 'GET' && pathname === '/users') {
      sendHtml(res, 200, renderUsersPage({ revision, users }));
      return;
    }

    const unlockMatch = pathname.match(/^\/users\/([^/]+)\/unlock$/);
    if (method === 'POST' && unlockMatch) {
      const username = decodeURIComponent(unlockMatch[1]);
      const user = users.get(username);
      if (user) {
        user.locked = false;
        user.failedAttempts = 0;
      }
      res.writeHead(303, { location: '/users' });
      res.end();
      return;
    }

    if (method === 'GET' && pathname === '/orders') {
      sendHtml(res, 200, renderOrdersPage({ revision }));
      return;
    }

    res.writeHead(404, { 'content-type': 'text/plain; charset=utf-8' });
    res.end('Not found');
  });

  await new Promise((resolve, reject) => {
    server.once('error', reject);
    server.listen(port, host, resolve);
  });

  const address = server.address();
  const actualPort = typeof address === 'object' && address ? address.port : port;
  const baseUrl = `http://${host}:${actualPort}`;

  return {
    server,
    host,
    port: actualPort,
    baseUrl,
    revision,
    close: () =>
      new Promise((resolve, reject) => {
        server.close((err) => (err ? reject(err) : resolve()));
      }),
  };
}

const isMain = process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url);

if (isMain) {
  const args = process.argv.slice(2);
  const getArg = (flag, fallback) => {
    const idx = args.indexOf(flag);
    return idx >= 0 && args[idx + 1] ? args[idx + 1] : fallback;
  };
  const mode = getArg('--mode', process.env.AUTH123_BUG_LOCKED_LOGIN === '0' ? 'fixed' : 'buggy');
  const bugLockedLogin = mode !== 'fixed';
  const revision = getArg('--revision', process.env.AUTH123_REVISION ?? (bugLockedLogin ? 'rev-buggy-1' : 'rev-fixed-2'));
  const port = Number(getArg('--port', process.env.PORT ?? '5173'));

  const app = await createAuth123Server({ host: '127.0.0.1', port, revision, bugLockedLogin });
  console.log(`AUTH-123 fixture running at ${app.baseUrl} (revision=${revision}, bugLockedLogin=${bugLockedLogin})`);
}
