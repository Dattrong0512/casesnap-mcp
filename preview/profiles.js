// CaseSnap Preview — Login Profiles & Agent Handoff Dialog
// Vanilla ES module. Exports openProfiles(ctx). No top-level side effects.
// Demo only: non-secret fields stored locally in browser storage; passwords are never persisted, submitted, or exposed.

const STORAGE_KEY = 'casesnap.preview.loginProfiles.v1';
const ROLE_SUGGESTIONS = ['User', 'Admin', 'QA', 'Auditor', 'Owner', 'Viewer'];

const ICON_PATHS = {
  x: ['M18 6 6 18', 'm6 6 12 12'],
  plus: ['M12 5v14', 'M5 12h14'],
  trash: [
    'M3 6h18',
    'M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6',
    'M8 6V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2',
  ],
  checkCircle: ['M22 11.08V12a10 10 0 1 1-5.93-9.14', 'm9 11 3 3L22 4'],
  logIn: ['M15 3h4a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2h-4', 'm10 17 5-5-5-5', 'M15 12H3'],
  logOut: ['M9 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h4', 'm16 17 5-5-5-5', 'M21 12H9'],
};

let memoryStore = null;
let activeCleanup = null;

function createSvgIcon(name, size = 14) {
  const ns = 'http://www.w3.org/2000/svg';
  const svg = document.createElementNS(ns, 'svg');
  svg.setAttribute('class', 'pf-svg');
  svg.setAttribute('width', String(size));
  svg.setAttribute('height', String(size));
  svg.setAttribute('viewBox', '0 0 24 24');
  svg.setAttribute('fill', 'none');
  svg.setAttribute('stroke', 'currentColor');
  svg.setAttribute('stroke-width', '1.75');
  svg.setAttribute('stroke-linecap', 'round');
  svg.setAttribute('stroke-linejoin', 'round');
  svg.setAttribute('aria-hidden', 'true');

  for (const d of ICON_PATHS[name] || []) {
    const p = document.createElementNS(ns, 'path');
    p.setAttribute('d', d);
    svg.appendChild(p);
  }
  return svg;
}

function el(tag, className, text) {
  const node = document.createElement(tag);
  if (className) node.className = className;
  if (text !== undefined && text !== null) node.textContent = String(text);
  return node;
}

/**
 * Normalize environment URL:
 * - Bare host:port defaults to http://
 * - Preserves scheme (http/https), host, port, and normalized path
 * - Strips credentials (user:pass), query string, and hash
 */
function normalizeUrl(raw) {
  const trimmed = String(raw || '').trim();
  if (!trimmed) return null;

  let candidate = trimmed;
  const hasScheme = /^[a-zA-Z][a-zA-Z\d+\-.]*:\/\//.test(candidate);

  if (!hasScheme) {
    const looksLikeHostPort =
      /^\[[^\]]+\](:\d+)?(\/|$|\?|#)/.test(candidate) ||
      /^[^/:?#\s]+:\d+(\/|$|\?|#)/.test(candidate);
    const hasOtherScheme = /^[a-zA-Z][a-zA-Z\d+\-.]*:/.test(candidate);
    if (hasOtherScheme && !looksLikeHostPort) return null;
    candidate = `http://${candidate}`;
  }

  let parsed;
  try {
    parsed = new URL(candidate);
  } catch {
    return null;
  }

  if (parsed.protocol !== 'http:' && parsed.protocol !== 'https:') return null;
  if (!parsed.hostname) return null;

  const origin = `${parsed.protocol}//${parsed.host}`;
  const cleanPath =
    parsed.pathname && parsed.pathname !== '/'
      ? parsed.pathname.replace(/\/+$/, '')
      : '';
  return `${origin}${cleanPath}`;
}

function sanitizeAccount(raw) {
  if (!raw || typeof raw !== 'object') return null;
  const id = String(raw.id || '').trim();
  const label = String(raw.label || '').trim();
  if (!id || !label) return null;
  return {
    id,
    label,
    role: String(raw.role || '').trim(),
    username: String(raw.username || '').trim(),
    note: String(raw.note || ''),
  };
}

function deriveHandle(label) {
  const slug = String(label || 'user')
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, '.')
    .replace(/^\.+|\.+$/g, '');
  return `${slug || 'preview.user'}@local.test`;
}

function createSeedProjects() {
  return {
    'my-app': {
      urls: {
        'http://localhost:5173': {
          activeAccountId: 'seed-auth-standard',
          accounts: [
            {
              id: 'seed-auth-standard',
              label: 'Standard User',
              role: 'User',
              username: 'qa.standard@local.test',
              note: 'After sign-in, trigger 5 failed attempts on /login, verify the lockout banner appears, and confirm locked login cannot reach /dashboard.',
            },
            {
              id: 'seed-auth-admin',
              label: 'Security Admin',
              role: 'Admin',
              username: 'sec.admin@local.test',
              note: 'After sign-in, open /admin/security/lockouts, confirm the AUTH-123 audit entry is recorded, and clear the test cooldown before finishing.',
            },
          ],
        },
        'https://192.168.1.24:5173': {
          activeAccountId: 'seed-tls-staging',
          accounts: [
            {
              id: 'seed-tls-staging',
              label: 'Staging QA',
              role: 'QA',
              username: 'staging.qa@local.test',
              note: 'After sign-in on the staging HTTPS host, verify TLS certificate status on /login and confirm session cookies set the Secure flag.',
            },
          ],
        },
      },
    },
    'billing-api': {
      urls: {
        'http://localhost:4010': {
          activeAccountId: 'seed-bill-owner',
          accounts: [
            {
              id: 'seed-bill-owner',
              label: 'Billing Owner',
              role: 'Owner',
              username: 'billing.owner@local.test',
              note: 'After sign-in, open /billing/seats, upgrade by 2 seats mid-cycle, and confirm prorated cents keep the existing tax rate.',
            },
          ],
        },
      },
    },
  };
}

function loadStore() {
  const seeds = createSeedProjects();
  let parsed = null;

  try {
    const raw = window.localStorage.getItem(STORAGE_KEY);
    if (raw) parsed = JSON.parse(raw);
  } catch {
    parsed = memoryStore;
  }

  const store = { version: 1, projects: {} };
  const sourceProjects =
    parsed && typeof parsed === 'object' && parsed.projects && typeof parsed.projects === 'object'
      ? parsed.projects
      : {};

  for (const [projKey, projVal] of Object.entries(sourceProjects)) {
    if (!projKey || !projVal || typeof projVal !== 'object') continue;
    const urlsOut = {};
    const rawUrls = projVal.urls && typeof projVal.urls === 'object' ? projVal.urls : {};
    for (const [rawUrl, bucket] of Object.entries(rawUrls)) {
      const norm = normalizeUrl(rawUrl);
      if (!norm || !bucket || typeof bucket !== 'object') continue;
      const accounts = Array.isArray(bucket.accounts)
        ? bucket.accounts.map(sanitizeAccount).filter(Boolean)
        : [];
      const activeId =
        typeof bucket.activeAccountId === 'string' &&
        accounts.some((a) => a.id === bucket.activeAccountId)
          ? bucket.activeAccountId
          : accounts[0]?.id || '';
      urlsOut[norm] = { activeAccountId: activeId, accounts };
    }
    store.projects[projKey] = { urls: urlsOut };
  }

  for (const [seedProj, seedVal] of Object.entries(seeds)) {
    if (!store.projects[seedProj]) store.projects[seedProj] = { urls: {} };
    for (const [seedUrl, seedBucket] of Object.entries(seedVal.urls)) {
      if (!Object.prototype.hasOwnProperty.call(store.projects[seedProj].urls, seedUrl)) {
        store.projects[seedProj].urls[seedUrl] = {
          activeAccountId: seedBucket.activeAccountId,
          accounts: seedBucket.accounts.map((a) => ({ ...a })),
        };
      }
    }
  }

  memoryStore = store;
  return store;
}

function saveStore(store) {
  memoryStore = store;
  try {
    window.localStorage.setItem(STORAGE_KEY, JSON.stringify(store));
  } catch {
    // Fallback to in-memory store if storage is unavailable
  }
}

function ensureProjectBucket(store, projectKey) {
  if (!store.projects[projectKey]) {
    store.projects[projectKey] = { urls: {} };
  }
  return store.projects[projectKey];
}

function ensureUrlBucket(store, projectKey, normalizedUrl) {
  const proj = ensureProjectBucket(store, projectKey);
  if (!proj.urls[normalizedUrl]) {
    proj.urls[normalizedUrl] = { activeAccountId: '', accounts: [] };
  }
  return proj.urls[normalizedUrl];
}

function collectProjectUrls(ctx, store, projectKey) {
  const ordered = [];
  const seen = new Set();

  const add = (raw) => {
    const norm = normalizeUrl(raw);
    if (!norm || seen.has(norm)) return;
    seen.add(norm);
    ordered.push(norm);
  };

  if (ctx?.run?.url) add(ctx.run.url);
  if (Array.isArray(ctx?.urls)) {
    for (const u of ctx.urls) add(u);
  }
  const proj = ensureProjectBucket(store, projectKey);
  for (const u of Object.keys(proj.urls)) add(u);

  if (ordered.length === 0) add('http://localhost:5173');
  return ordered;
}

function notify(ctx, message) {
  if (ctx && typeof ctx.toast === 'function') {
    ctx.toast(message);
  }
}

function makeAccountId() {
  const rand = Math.random().toString(36).slice(2, 7);
  return `prof-${Date.now().toString(36)}-${rand}`;
}

export function getActiveAccountLabel(projectKey, url) {
  const proj = String(projectKey || 'my-app').trim() || 'my-app';
  const norm = normalizeUrl(url);
  if (!norm) return '';
  const store = loadStore();
  const bucket = store.projects[proj]?.urls?.[norm];
  if (!bucket || !Array.isArray(bucket.accounts) || bucket.accounts.length === 0) {
    return '';
  }
  const active =
    bucket.accounts.find((a) => a.id === bucket.activeAccountId) || bucket.accounts[0];
  return active ? active.label : '';
}

export function openProfiles(ctx = {}) {
  if (typeof activeCleanup === 'function') {
    activeCleanup();
    activeCleanup = null;
  }

  for (const existing of document.querySelectorAll('dialog[data-testid="profiles-dialog"]')) {
    if (existing.open) existing.close();
    existing.remove();
  }

  const projectKey = String(ctx?.project || ctx?.run?.project || 'my-app').trim() || 'my-app';
  const store = loadStore();
  const urlList = collectProjectUrls(ctx, store, projectKey);
  let selectedUrl =
    (ctx?.run?.url && normalizeUrl(ctx.run.url)) || urlList[0] || 'http://localhost:5173';
  if (!urlList.includes(selectedUrl)) {
    urlList.unshift(selectedUrl);
  }

  for (const u of urlList) {
    ensureUrlBucket(store, projectKey, u);
  }

  let isNewDraft = false;
  let customUrlOpen = false;
  let confirmDeleteOpen = false;
  let signedInSession = null; // { url, label, role, username, note } | null (never stores password)

  const dialog = document.createElement('dialog');
  dialog.className = 'pf-dialog';
  dialog.setAttribute('data-testid', 'profiles-dialog');
  dialog.setAttribute('aria-labelledby', 'pf-dialog-title');

  // Header
  const head = el('div', 'pf-head');
  const titleGroup = el('div', 'pf-title-group');
  const titleEl = el('h2', 'pf-title', 'Login Profiles');
  titleEl.id = 'pf-dialog-title';
  const projectPill = el('span', 'pf-pill pf-pill-mono', projectKey);
  projectPill.title = 'Active project';
  titleGroup.append(titleEl, projectPill);

  const closeBtn = el('button', 'pf-close');
  closeBtn.type = 'button';
  closeBtn.setAttribute('data-testid', 'dialog-close');
  closeBtn.setAttribute('aria-label', 'Close login profiles');
  closeBtn.appendChild(createSvgIcon('x', 15));
  head.append(titleGroup, closeBtn);

  // Body
  const body = el('div', 'pf-body');

  // 1. URL + Saved account switcher (navigation control)
  const navSec = el('section', 'pf-section');
  navSec.setAttribute('aria-label', 'URL and saved accounts');

  const urlField = el('div', 'pf-field');
  const urlLabel = el('label', 'pf-label', 'URL');
  urlLabel.htmlFor = 'pf-url-select';

  const urlRow = el('div', 'pf-field-row');
  const urlSelect = el('select', 'pf-select pf-mono');
  urlSelect.id = 'pf-url-select';
  urlSelect.setAttribute('data-testid', 'profile-url');
  urlSelect.setAttribute('aria-label', 'URL');

  const addUrlToggleBtn = el('button', 'pf-btn');
  addUrlToggleBtn.type = 'button';
  addUrlToggleBtn.setAttribute('aria-expanded', 'false');
  addUrlToggleBtn.append(createSvgIcon('plus', 13), el('span', '', 'URL'));
  urlRow.append(urlSelect, addUrlToggleBtn);

  const customUrlBox = el('div', 'pf-inline-box');
  customUrlBox.hidden = true;
  const customUrlRow = el('div', 'pf-inline-row');
  const customUrlInput = el('input', 'pf-input pf-mono');
  customUrlInput.type = 'text';
  customUrlInput.placeholder = 'http://localhost:5173/admin';
  customUrlInput.autocomplete = 'off';
  customUrlInput.setAttribute('aria-label', 'Add URL');

  const customUrlAddBtn = el('button', 'pf-btn pf-btn-primary pf-btn-sm', 'Add');
  customUrlAddBtn.type = 'button';
  const customUrlCancelBtn = el('button', 'pf-btn pf-btn-sm', 'Cancel');
  customUrlCancelBtn.type = 'button';
  customUrlRow.append(customUrlInput, customUrlAddBtn, customUrlCancelBtn);

  const customUrlError = el('p', 'pf-error');
  customUrlError.hidden = true;
  customUrlBox.append(customUrlRow, customUrlError);
  urlField.append(urlLabel, urlRow, customUrlBox);

  // Compact saved accounts switcher
  const switcherWrap = el('div', 'pf-switcher-wrap');
  const switcherRow = el('div', 'pf-field-row');
  const accountSelect = el('select', 'pf-select');
  accountSelect.id = 'pf-account-select';
  accountSelect.setAttribute('data-testid', 'profile-account');
  accountSelect.setAttribute('aria-label', 'Saved accounts');

  const newAccountBtn = el('button', 'pf-btn');
  newAccountBtn.type = 'button';
  newAccountBtn.setAttribute('data-testid', 'profile-new');
  newAccountBtn.append(createSvgIcon('plus', 13), el('span', '', 'New'));

  const deleteAccountBtn = el('button', 'pf-btn pf-btn-icon pf-btn-danger-ghost');
  deleteAccountBtn.type = 'button';
  deleteAccountBtn.title = 'Delete selected account';
  deleteAccountBtn.setAttribute('aria-label', 'Delete selected account');
  deleteAccountBtn.appendChild(createSvgIcon('trash', 13));

  switcherRow.append(accountSelect, newAccountBtn, deleteAccountBtn);

  const confirmBar = el('div', 'pf-confirm-bar');
  confirmBar.setAttribute('role', 'alertdialog');
  confirmBar.setAttribute('aria-label', 'Confirm profile deletion');
  confirmBar.hidden = true;

  const confirmText = el('span', 'pf-confirm-text');
  const confirmActions = el('div', 'pf-confirm-actions');
  const confirmCancelBtn = el('button', 'pf-btn pf-btn-sm', 'Cancel');
  confirmCancelBtn.type = 'button';
  const confirmDeleteBtn = el('button', 'pf-btn pf-btn-danger pf-btn-sm', 'Delete');
  confirmDeleteBtn.type = 'button';
  confirmActions.append(confirmCancelBtn, confirmDeleteBtn);
  confirmBar.append(confirmText, confirmActions);

  switcherWrap.append(switcherRow, confirmBar);
  navSec.append(urlField, switcherWrap);

  const divider = el('div', 'pf-divider');

  // 2. Profile Form (exact fields: Account name, Role optional, Username, Password, Note)
  const editorSec = el('section', 'pf-section');
  editorSec.setAttribute('aria-label', 'Profile details');

  const nameRoleRow = el('div', 'pf-grid-2');

  const nameField = el('div', 'pf-field');
  const nameLabelRow = el('div', 'pf-label-row');
  const nameLabel = el('label', 'pf-label', 'Account name');
  nameLabel.htmlFor = 'pf-name-input';
  const draftPill = el('span', 'pf-pill pf-pill-draft', 'New');
  draftPill.hidden = true;
  nameLabelRow.append(nameLabel, draftPill);
  const nameInput = el('input', 'pf-input');
  nameInput.id = 'pf-name-input';
  nameInput.type = 'text';
  nameInput.autocomplete = 'off';
  nameInput.placeholder = 'Standard User';
  nameInput.setAttribute('data-testid', 'profile-name');
  nameField.append(nameLabelRow, nameInput);

  const roleField = el('div', 'pf-field');
  const roleLabel = el('label', 'pf-label');
  roleLabel.htmlFor = 'pf-role-input';
  roleLabel.append(document.createTextNode('Role '), el('span', 'pf-optional', '(optional)'));
  const roleInput = el('input', 'pf-input');
  roleInput.id = 'pf-role-input';
  roleInput.type = 'text';
  roleInput.autocomplete = 'off';
  roleInput.placeholder = 'Admin, QA…';
  roleInput.setAttribute('data-testid', 'profile-role');
  roleInput.setAttribute('list', 'pf-role-list');

  const roleList = document.createElement('datalist');
  roleList.id = 'pf-role-list';
  for (const r of ROLE_SUGGESTIONS) {
    const opt = document.createElement('option');
    opt.value = r;
    roleList.appendChild(opt);
  }
  roleField.append(roleLabel, roleInput, roleList);
  nameRoleRow.append(nameField, roleField);

  const credsRow = el('div', 'pf-grid-2');

  const userField = el('div', 'pf-field');
  const userLabel = el('label', 'pf-label', 'Username');
  userLabel.htmlFor = 'pf-user-input';
  const userInput = el('input', 'pf-input pf-mono');
  userInput.id = 'pf-user-input';
  userInput.type = 'text';
  userInput.autocomplete = 'off';
  userInput.placeholder = 'qa.user@local.test';
  userInput.setAttribute('data-testid', 'profile-username');
  userField.append(userLabel, userInput);

  const passField = el('div', 'pf-field');
  const passLabel = el('label', 'pf-label', 'Password');
  passLabel.htmlFor = 'pf-pass-input';
  const passInput = el('input', 'pf-input pf-mono');
  passInput.id = 'pf-pass-input';
  passInput.type = 'password';
  passInput.autocomplete = 'new-password';
  passInput.placeholder = 'Demo only (not saved)';
  passInput.setAttribute('data-testid', 'profile-password');
  passInput.setAttribute('aria-describedby', 'pf-demo-hint');
  passField.append(passLabel, passInput);
  credsRow.append(userField, passField);

  const demoHint = el(
    'p',
    'pf-hint pf-hint-block',
    'Demo only — password is never saved, submitted, or included in notes. Do not enter real credentials.'
  );
  demoHint.id = 'pf-demo-hint';

  const noteField = el('div', 'pf-field');
  const noteLabel = el('label', 'pf-label', 'Note');
  noteLabel.htmlFor = 'pf-note-input';
  const noteInput = el('textarea', 'pf-textarea');
  noteInput.id = 'pf-note-input';
  noteInput.rows = 3;
  noteInput.placeholder = 'Instructions handed off to the agent after sign-in…';
  noteInput.setAttribute('data-testid', 'profile-note');
  noteField.append(noteLabel, noteInput);

  const formError = el('p', 'pf-error');
  formError.hidden = true;

  const actionsRow = el('div', 'pf-actions');
  const leftActions = el('div', 'pf-actions-group');
  const saveBtn = el('button', 'pf-btn', 'Save profile');
  saveBtn.type = 'button';
  saveBtn.setAttribute('data-testid', 'profile-save');

  const cancelDraftBtn = el('button', 'pf-btn', 'Cancel');
  cancelDraftBtn.type = 'button';
  cancelDraftBtn.hidden = true;
  leftActions.append(saveBtn, cancelDraftBtn);

  const rightActions = el('div', 'pf-actions-group');
  const loginBtn = el('button', 'pf-btn pf-btn-primary');
  loginBtn.type = 'button';
  loginBtn.setAttribute('data-testid', 'profile-login');
  loginBtn.append(createSvgIcon('logIn', 13), el('span', '', 'Simulate sign-in'));
  rightActions.append(loginBtn);

  actionsRow.append(leftActions, rightActions);

  editorSec.append(nameRoleRow, credsRow, demoHint, noteField, formError, actionsRow);

  // 3. Agent Handoff (revealed only after simulated sign-in; never includes password)
  const handoffBox = el('section', 'pf-handoff');
  handoffBox.setAttribute('data-testid', 'agent-handoff');
  handoffBox.setAttribute('aria-label', 'Agent handoff');
  handoffBox.hidden = true;

  const handoffHead = el('div', 'pf-handoff-head');
  const handoffStatus = el('span', 'pf-handoff-status');
  handoffStatus.append(createSvgIcon('checkCircle', 14), el('span', '', 'Signed in (demo) · Agent handoff'));

  const signOutBtn = el('button', 'pf-btn pf-btn-sm');
  signOutBtn.type = 'button';
  signOutBtn.append(createSvgIcon('logOut', 12), el('span', '', 'Sign out'));
  handoffHead.append(handoffStatus, signOutBtn);

  const handoffMeta = el('div', 'pf-handoff-meta');
  const handoffAccount = el('span', 'pf-handoff-account');
  const handoffUser = el('span', 'pf-handoff-user');
  const handoffRole = el('span', 'pf-pill pf-pill-role');
  const handoffUrl = el('span', 'pf-handoff-url');
  handoffMeta.append(handoffAccount, handoffUser, handoffRole, handoffUrl);

  const handoffNoteWrap = el('div', 'pf-handoff-note-wrap');
  const handoffNoteLabel = el('span', 'pf-handoff-note-label', 'Note');
  const handoffNoteText = el('p', 'pf-handoff-note');
  handoffNoteWrap.append(handoffNoteLabel, handoffNoteText);

  handoffBox.append(handoffHead, handoffMeta, handoffNoteWrap);

  body.append(navSec, divider, editorSec, handoffBox);

  // Footer
  const foot = el('div', 'pf-foot');
  const footNote = el('span', 'pf-foot-note', 'Demo only · Local browser storage · No real sign-in');
  const doneBtn = el('button', 'pf-btn pf-btn-sm', 'Done');
  doneBtn.type = 'button';
  foot.append(footNote, doneBtn);

  dialog.append(head, body, foot);

  // =========================================================================
  // State Helpers & Renderers
  // =========================================================================

  function clearPassword() {
    passInput.value = '';
  }

  function getCurrentBucket() {
    return ensureUrlBucket(store, projectKey, selectedUrl);
  }

  function getActiveAccount() {
    const bucket = getCurrentBucket();
    if (!bucket.accounts.length) return null;
    const found = bucket.accounts.find((a) => a.id === bucket.activeAccountId);
    if (found) return found;
    bucket.activeAccountId = bucket.accounts[0].id;
    return bucket.accounts[0];
  }

  function setFormError(msg) {
    formError.textContent = msg || '';
    formError.hidden = !msg;
  }

  function setCustomUrlError(msg) {
    customUrlError.textContent = msg || '';
    customUrlError.hidden = !msg;
  }

  function renderHandoff() {
    if (!signedInSession) {
      handoffBox.hidden = true;
      handoffAccount.textContent = '';
      handoffUser.textContent = '';
      handoffRole.textContent = '';
      handoffRole.hidden = true;
      handoffUrl.textContent = '';
      handoffNoteText.textContent = '';
      return;
    }

    handoffBox.hidden = false;
    handoffAccount.textContent = signedInSession.label;
    handoffUser.textContent = signedInSession.username;
    handoffUser.hidden = !signedInSession.username;
    handoffRole.textContent = signedInSession.role;
    handoffRole.hidden = !signedInSession.role;
    handoffUrl.textContent = signedInSession.url;

    const noteTrimmed = signedInSession.note.trim();
    if (noteTrimmed) {
      handoffNoteText.textContent = signedInSession.note;
      handoffNoteText.classList.remove('is-empty');
    } else {
      handoffNoteText.textContent = 'No note set for this account.';
      handoffNoteText.classList.add('is-empty');
    }
  }

  function resetSignIn() {
    if (signedInSession !== null) {
      signedInSession = null;
      renderHandoff();
    }
  }

  function renderUrlSelect() {
    urlSelect.replaceChildren();
    for (const u of urlList) {
      const opt = document.createElement('option');
      opt.value = u;
      opt.textContent = u;
      urlSelect.appendChild(opt);
    }
    urlSelect.value = selectedUrl;
  }

  function renderAccountSelect() {
    const bucket = getCurrentBucket();
    accountSelect.replaceChildren();

    if (bucket.accounts.length === 0) {
      const emptyOpt = document.createElement('option');
      emptyOpt.value = '';
      emptyOpt.textContent = 'No saved accounts';
      emptyOpt.disabled = true;
      emptyOpt.selected = true;
      accountSelect.appendChild(emptyOpt);
      deleteAccountBtn.disabled = true;
      return;
    }

    for (const acc of bucket.accounts) {
      const opt = document.createElement('option');
      opt.value = acc.id;
      opt.textContent = acc.role ? `${acc.label} (${acc.role})` : acc.label;
      accountSelect.appendChild(opt);
    }

    if (isNewDraft) {
      accountSelect.selectedIndex = -1;
      deleteAccountBtn.disabled = true;
    } else {
      const active = getActiveAccount();
      accountSelect.value = active ? active.id : bucket.accounts[0].id;
      deleteAccountBtn.disabled = false;
    }
  }

  function populateFormFromSelection() {
    setFormError('');
    clearPassword();
    confirmDeleteOpen = false;
    confirmBar.hidden = true;

    const bucket = getCurrentBucket();
    const active = isNewDraft ? null : getActiveAccount();

    if (!active) {
      isNewDraft = true;
      draftPill.hidden = false;
      cancelDraftBtn.hidden = bucket.accounts.length === 0;
      nameInput.value = '';
      roleInput.value = '';
      userInput.value = '';
      noteInput.value = '';
    } else {
      draftPill.hidden = true;
      cancelDraftBtn.hidden = true;
      nameInput.value = active.label;
      roleInput.value = active.role;
      userInput.value = active.username;
      noteInput.value = active.note;
    }
  }

  function syncAll() {
    renderUrlSelect();
    const bucket = getCurrentBucket();
    if (bucket.accounts.length === 0) {
      isNewDraft = true;
    }
    renderAccountSelect();
    populateFormFromSelection();
    renderHandoff();
  }

  // =========================================================================
  // Event Handlers
  // =========================================================================

  urlSelect.addEventListener('change', () => {
    const nextUrl = normalizeUrl(urlSelect.value);
    if (!nextUrl) return;
    selectedUrl = nextUrl;
    isNewDraft = false;
    confirmDeleteOpen = false;
    clearPassword();
    resetSignIn();
    syncAll();
  });

  addUrlToggleBtn.addEventListener('click', () => {
    customUrlOpen = !customUrlOpen;
    customUrlBox.hidden = !customUrlOpen;
    addUrlToggleBtn.setAttribute('aria-expanded', customUrlOpen ? 'true' : 'false');
    setCustomUrlError('');
    if (customUrlOpen) {
      customUrlInput.value = '';
      customUrlInput.focus();
    }
  });

  function commitCustomUrl() {
    const normalized = normalizeUrl(customUrlInput.value);
    if (!normalized) {
      setCustomUrlError('Enter a valid http:// or https:// URL.');
      customUrlInput.focus();
      return;
    }

    ensureUrlBucket(store, projectKey, normalized);
    saveStore(store);

    if (!urlList.includes(normalized)) {
      urlList.push(normalized);
    }

    selectedUrl = normalized;
    isNewDraft = getCurrentBucket().accounts.length === 0;
    customUrlOpen = false;
    customUrlBox.hidden = true;
    addUrlToggleBtn.setAttribute('aria-expanded', 'false');
    setCustomUrlError('');
    clearPassword();
    resetSignIn();
    syncAll();
    notify(ctx, `Added URL ${normalized}`);
    if (isNewDraft) nameInput.focus();
  }

  customUrlAddBtn.addEventListener('click', commitCustomUrl);
  customUrlCancelBtn.addEventListener('click', () => {
    customUrlOpen = false;
    customUrlBox.hidden = true;
    addUrlToggleBtn.setAttribute('aria-expanded', 'false');
    setCustomUrlError('');
  });
  customUrlInput.addEventListener('keydown', (e) => {
    if (e.key === 'Enter') {
      e.preventDefault();
      commitCustomUrl();
    } else if (e.key === 'Escape') {
      e.preventDefault();
      e.stopPropagation();
      customUrlOpen = false;
      customUrlBox.hidden = true;
      addUrlToggleBtn.setAttribute('aria-expanded', 'false');
      setCustomUrlError('');
    }
  });

  accountSelect.addEventListener('change', () => {
    const nextId = accountSelect.value;
    if (!nextId) return;
    const bucket = getCurrentBucket();
    if (bucket.accounts.some((a) => a.id === nextId)) {
      bucket.activeAccountId = nextId;
      saveStore(store);
      if (ctx && typeof ctx.refresh === 'function') ctx.refresh();
    }
    isNewDraft = false;
    clearPassword();
    resetSignIn();
    renderAccountSelect();
    populateFormFromSelection();
  });

  newAccountBtn.addEventListener('click', () => {
    isNewDraft = true;
    clearPassword();
    resetSignIn();
    renderAccountSelect();
    populateFormFromSelection();
    nameInput.focus();
  });

  cancelDraftBtn.addEventListener('click', () => {
    const bucket = getCurrentBucket();
    if (bucket.accounts.length === 0) return;
    isNewDraft = false;
    clearPassword();
    resetSignIn();
    renderAccountSelect();
    populateFormFromSelection();
  });

  deleteAccountBtn.addEventListener('click', () => {
    const active = !isNewDraft ? getActiveAccount() : null;
    if (!active) return;
    confirmDeleteOpen = !confirmDeleteOpen;
    confirmBar.hidden = !confirmDeleteOpen;
    if (confirmDeleteOpen) {
      confirmText.textContent = `Delete "${active.label}" for ${selectedUrl}?`;
    }
  });

  confirmCancelBtn.addEventListener('click', () => {
    confirmDeleteOpen = false;
    confirmBar.hidden = true;
  });

  confirmDeleteBtn.addEventListener('click', () => {
    const bucket = getCurrentBucket();
    const active = getActiveAccount();
    if (!active) return;

    const deletedLabel = active.label;
    bucket.accounts = bucket.accounts.filter((a) => a.id !== active.id);
    bucket.activeAccountId = bucket.accounts[0]?.id || '';
    saveStore(store);

    confirmDeleteOpen = false;
    confirmBar.hidden = true;
    isNewDraft = bucket.accounts.length === 0;
    clearPassword();
    resetSignIn();
    syncAll();
    if (ctx && typeof ctx.refresh === 'function') ctx.refresh();
    notify(ctx, `Deleted profile "${deletedLabel}"`);
  });

  const handleFieldInput = () => {
    setFormError('');
    resetSignIn();
  };
  nameInput.addEventListener('input', handleFieldInput);
  roleInput.addEventListener('input', handleFieldInput);
  userInput.addEventListener('input', handleFieldInput);
  passInput.addEventListener('input', handleFieldInput);
  noteInput.addEventListener('input', handleFieldInput);

  saveBtn.addEventListener('click', () => {
    const label = nameInput.value.trim();
    if (!label) {
      setFormError('Account name is required.');
      nameInput.focus();
      return;
    }

    const role = roleInput.value.trim();
    const username = userInput.value.trim() || deriveHandle(label);
    const note = noteInput.value;

    const bucket = getCurrentBucket();
    if (isNewDraft || !getActiveAccount()) {
      const created = { id: makeAccountId(), label, role, username, note };
      bucket.accounts.push(created);
      bucket.activeAccountId = created.id;
      isNewDraft = false;
      notify(ctx, `Saved "${label}"`);
    } else {
      const active = getActiveAccount();
      active.label = label;
      active.role = role;
      active.username = username;
      active.note = note;
      notify(ctx, `Updated "${label}"`);
    }

    saveStore(store);
    clearPassword();
    resetSignIn();
    renderAccountSelect();
    populateFormFromSelection();
    if (ctx && typeof ctx.refresh === 'function') ctx.refresh();
  });

  loginBtn.addEventListener('click', () => {
    const label = nameInput.value.trim();
    if (!label) {
      setFormError('Enter an account name before simulating sign-in.');
      nameInput.focus();
      return;
    }

    setFormError('');
    clearPassword();

    signedInSession = {
      url: selectedUrl,
      label,
      role: roleInput.value.trim(),
      username: userInput.value.trim() || deriveHandle(label),
      note: noteInput.value,
    };
    renderHandoff();
    notify(ctx, `Signed in as ${label} (demo)`);
  });

  signOutBtn.addEventListener('click', () => {
    clearPassword();
    resetSignIn();
    notify(ctx, 'Signed out (demo)');
  });

  let closed = false;
  let pointerDownOnBackdrop = false;

  const cleanup = () => {
    if (closed) return;
    closed = true;
    clearPassword();
    signedInSession = null;
    if (dialog.open) dialog.close();
    if (dialog.parentNode) dialog.parentNode.removeChild(dialog);
    if (activeCleanup === cleanup) activeCleanup = null;
  };

  closeBtn.addEventListener('click', cleanup);
  doneBtn.addEventListener('click', cleanup);

  dialog.addEventListener('pointerdown', (e) => {
    pointerDownOnBackdrop = e.target === dialog;
  });
  dialog.addEventListener('click', (e) => {
    if (pointerDownOnBackdrop && e.target === dialog) cleanup();
    pointerDownOnBackdrop = false;
  });
  dialog.addEventListener('close', cleanup);

  document.body.appendChild(dialog);
  syncAll();
  dialog.showModal();
  activeCleanup = cleanup;

  return cleanup;
}
