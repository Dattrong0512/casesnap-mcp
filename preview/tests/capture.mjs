import { chromium } from "../../tests/ui/node_modules/playwright/index.mjs";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";

const VIEWPORT = { width: 960, height: 540 };
const mediaDir = fileURLToPath(new URL("../media", import.meta.url));

function findCachedChromium() {
  if (process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE_PATH) {
    return process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE_PATH;
  }
  const baseDir = process.env.LOCALAPPDATA
    ? path.join(process.env.LOCALAPPDATA, "ms-playwright")
    : path.join(process.env.HOME || "", ".cache", "ms-playwright");
  if (!fs.existsSync(baseDir)) return undefined;

  const entries = fs
    .readdirSync(baseDir)
    .filter((name) => name.startsWith("chromium-"))
    .sort()
    .reverse();

  for (const dir of entries) {
    const candidates = [
      path.join(baseDir, dir, "chrome-win64", "chrome.exe"),
      path.join(baseDir, dir, "chrome-win", "chrome.exe"),
      path.join(baseDir, dir, "chrome-linux", "chrome"),
      path.join(baseDir, dir, "chrome-mac", "Chromium.app", "Contents", "MacOS", "Chromium")
    ];
    for (const exe of candidates) {
      if (fs.existsSync(exe)) return exe;
    }
  }
  return undefined;
}

const BRAND_MARK = `
<svg width="24" height="24" viewBox="0 0 24 24" fill="none" aria-hidden="true">
  <rect width="24" height="24" rx="6" fill="#2563EB"/>
  <path d="M12 4.5L13.9 10.1L19.5 12L13.9 13.9L12 19.5L10.1 13.9L4.5 12L10.1 10.1L12 4.5Z" fill="#FFFFFF"/>
</svg>`;

const BASE_CSS = `
* { box-sizing: border-box; margin: 0; padding: 0; }
html, body {
  width: 960px;
  height: 540px;
  overflow: hidden;
  font-family: "Segoe UI", system-ui, -apple-system, BlinkMacSystemFont, sans-serif;
  font-size: 13px;
  line-height: 1.4;
  color: #0F172A;
  background: #FFFFFF;
  -webkit-font-smoothing: antialiased;
}
.mono {
  font-family: ui-monospace, "Cascadia Code", Consolas, monospace;
}

/* Auth split layout */
.auth-shell {
  display: grid;
  grid-template-columns: 356px 1fr;
  width: 960px;
  height: 540px;
}
.auth-brand {
  position: relative;
  background: #0F172A;
  color: #F8FAFC;
  padding: 28px 30px;
  display: flex;
  flex-direction: column;
  justify-content: space-between;
  border-right: 1px solid #1E293B;
  overflow: hidden;
}
.auth-grid {
  position: absolute;
  inset: 0;
  opacity: 0.28;
  pointer-events: none;
}
.brand-row {
  position: relative;
  display: flex;
  align-items: center;
  gap: 10px;
}
.brand-name {
  font-size: 15px;
  font-weight: 600;
  letter-spacing: -0.01em;
  color: #FFFFFF;
}
.brand-pill {
  font-size: 10px;
  letter-spacing: 0.08em;
  color: #93C5FD;
  background: rgba(37, 99, 235, 0.2);
  border: 1px solid rgba(59, 130, 246, 0.35);
  border-radius: 999px;
  padding: 2px 7px;
}
.brand-copy {
  position: relative;
  display: flex;
  flex-direction: column;
  gap: 16px;
}
.brand-copy h1 {
  font-size: 22px;
  line-height: 1.25;
  font-weight: 600;
  letter-spacing: -0.025em;
  color: #FFFFFF;
}
.brand-copy p {
  font-size: 12.5px;
  line-height: 1.55;
  color: #94A3B8;
}
.brand-list {
  list-style: none;
  display: flex;
  flex-direction: column;
  gap: 9px;
  margin-top: 2px;
}
.brand-list li {
  display: flex;
  align-items: center;
  gap: 9px;
  font-size: 12px;
  color: #CBD5E1;
}
.brand-foot {
  position: relative;
  display: flex;
  align-items: center;
  justify-content: space-between;
  font-size: 11px;
  color: #64748B;
  border-top: 1px solid #1E293B;
  padding-top: 14px;
}
.status-dot {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  color: #94A3B8;
}
.status-dot i {
  width: 6px;
  height: 6px;
  border-radius: 50%;
  background: #10B981;
  display: inline-block;
}

.auth-main {
  background: #FFFFFF;
  display: flex;
  align-items: center;
  justify-content: center;
  padding: 28px 40px;
}
.auth-card {
  width: 344px;
  display: flex;
  flex-direction: column;
  gap: 14px;
}
.auth-head h2 {
  font-size: 20px;
  font-weight: 600;
  letter-spacing: -0.02em;
  color: #0F172A;
  margin-bottom: 4px;
}
.auth-head p {
  font-size: 12.5px;
  color: #64748B;
}

.lock-banner {
  display: flex;
  align-items: flex-start;
  gap: 10px;
  background: #FEF2F2;
  border: 1px solid #FECACA;
  border-radius: 7px;
  padding: 10px 12px;
}
.lock-banner svg {
  flex-shrink: 0;
  margin-top: 1px;
}
.lock-title {
  font-size: 12.5px;
  font-weight: 600;
  color: #B91C1C;
  margin-bottom: 2px;
}
.lock-desc {
  font-size: 11.5px;
  line-height: 1.45;
  color: #7F1D1D;
}

.field {
  display: flex;
  flex-direction: column;
  gap: 5px;
}
.field label {
  font-size: 12px;
  font-weight: 500;
  color: #334155;
}
.field input {
  width: 100%;
  height: 36px;
  border: 1px solid #CBD5E1;
  border-radius: 6px;
  padding: 0 11px;
  font-family: inherit;
  font-size: 13px;
  color: #0F172A;
  background: #FFFFFF;
  outline: none;
  transition: border-color 120ms ease, box-shadow 120ms ease;
}
.field input:focus {
  border-color: #2563EB;
  box-shadow: 0 0 0 3px rgba(37, 99, 235, 0.14);
}
.field input.input-locked {
  border-color: #FCA5A5;
  background: #FFFBFB;
  color: #334155;
}

.form-row {
  display: flex;
  align-items: center;
  justify-content: space-between;
  font-size: 12px;
  color: #475569;
}
.check-wrap {
  display: inline-flex;
  align-items: center;
  gap: 7px;
}
.check-box {
  width: 14px;
  height: 14px;
  border-radius: 3px;
  background: #2563EB;
  display: inline-flex;
  align-items: center;
  justify-content: center;
}
.link-muted {
  color: #2563EB;
  font-weight: 500;
  text-decoration: none;
}

.btn-primary {
  height: 38px;
  width: 100%;
  border: 0;
  border-radius: 6px;
  background: #2563EB;
  color: #FFFFFF;
  font-family: inherit;
  font-size: 13px;
  font-weight: 600;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: 8px;
  cursor: pointer;
}
.btn-primary.loading {
  background: #1D4ED8;
}
.btn-locked {
  height: 38px;
  width: 100%;
  border: 1px solid #CBD5E1;
  border-radius: 6px;
  background: #F1F5F9;
  color: #64748B;
  font-family: inherit;
  font-size: 12.5px;
  font-weight: 600;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: 7px;
}
.divider {
  display: flex;
  align-items: center;
  gap: 10px;
  color: #94A3B8;
  font-size: 11px;
}
.divider::before,
.divider::after {
  content: "";
  flex: 1;
  height: 1px;
  background: #E2E8F0;
}
.btn-sso {
  height: 35px;
  width: 100%;
  border: 1px solid #E2E8F0;
  border-radius: 6px;
  background: #FFFFFF;
  color: #334155;
  font-family: inherit;
  font-size: 12.5px;
  font-weight: 500;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: 8px;
}
.auth-note {
  text-align: center;
  font-size: 11px;
  color: #94A3B8;
  margin-top: 2px;
}

.spinner {
  display: inline-block;
  flex-shrink: 0;
  width: 14px;
  height: 14px;
  border: 2px solid rgba(255, 255, 255, 0.35);
  border-top-color: #FFFFFF;
  border-radius: 50%;
  animation: spin 0.65s linear infinite;
}
@keyframes spin {
  to { transform: rotate(360deg); }
}

/* Dashboard layout */
.dash-shell {
  display: grid;
  grid-template-columns: 196px 1fr;
  width: 960px;
  height: 540px;
  background: #F8FAFC;
}
.dash-sidebar {
  background: #0F172A;
  color: #94A3B8;
  display: flex;
  flex-direction: column;
  justify-content: space-between;
  border-right: 1px solid #1E293B;
}
.sb-top {
  height: 52px;
  padding: 0 16px;
  display: flex;
  align-items: center;
  gap: 9px;
  border-bottom: 1px solid #1E293B;
}
.sb-nav {
  padding: 14px 10px;
  display: flex;
  flex-direction: column;
  gap: 14px;
  flex: 1;
}
.sb-group-label {
  font-size: 10px;
  font-weight: 600;
  letter-spacing: 0.08em;
  color: #64748B;
  padding: 0 8px 6px;
}
.sb-items {
  display: flex;
  flex-direction: column;
  gap: 2px;
}
.sb-item {
  position: relative;
  display: flex;
  align-items: center;
  gap: 9px;
  height: 31px;
  padding: 0 10px;
  border-radius: 6px;
  font-size: 12.5px;
  color: #94A3B8;
}
.sb-item.active {
  background: #1E293B;
  color: #FFFFFF;
  font-weight: 500;
}
.sb-item.active::before {
  content: "";
  position: absolute;
  left: 0;
  top: 6px;
  bottom: 6px;
  width: 3px;
  border-radius: 2px;
  background: #3B82F6;
}
.sb-badge {
  margin-left: auto;
  font-size: 10.5px;
  color: #94A3B8;
  background: rgba(148, 163, 184, 0.14);
  padding: 1px 6px;
  border-radius: 999px;
}
.sb-user {
  padding: 12px 14px;
  border-top: 1px solid #1E293B;
  display: flex;
  align-items: center;
  gap: 9px;
}
.avatar {
  width: 28px;
  height: 28px;
  border-radius: 7px;
  background: #2563EB;
  color: #FFFFFF;
  font-size: 11px;
  font-weight: 600;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  flex-shrink: 0;
}
.sb-user-meta {
  min-width: 0;
  flex: 1;
}
.sb-user-name {
  font-size: 12px;
  font-weight: 500;
  color: #F8FAFC;
  display: flex;
  align-items: center;
  gap: 6px;
}
.sb-user-name i {
  width: 6px;
  height: 6px;
  border-radius: 50%;
  background: #10B981;
}
.sb-user-email {
  font-size: 10.5px;
  color: #64748B;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}

.dash-main {
  display: flex;
  flex-direction: column;
  min-width: 0;
  height: 540px;
}
.dash-header {
  height: 52px;
  background: #FFFFFF;
  border-bottom: 1px solid #E2E8F0;
  padding: 0 20px;
  display: flex;
  align-items: center;
  justify-content: space-between;
  flex-shrink: 0;
}
.hdr-left {
  display: flex;
  align-items: center;
  gap: 10px;
}
.hdr-title {
  font-size: 15px;
  font-weight: 600;
  letter-spacing: -0.015em;
  color: #0F172A;
}
.env-pill {
  font-size: 11px;
  font-weight: 500;
  color: #1D4ED8;
  background: #EFF6FF;
  border: 1px solid #DBEAFE;
  border-radius: 999px;
  padding: 2px 8px;
}
.hdr-right {
  display: flex;
  align-items: center;
  gap: 8px;
}
.hdr-search {
  height: 30px;
  width: 176px;
  border: 1px solid #E2E8F0;
  border-radius: 6px;
  background: #F8FAFC;
  padding: 0 9px;
  display: flex;
  align-items: center;
  gap: 6px;
  color: #94A3B8;
  font-size: 11.5px;
}
.hdr-chip {
  height: 30px;
  border: 1px solid #E2E8F0;
  border-radius: 6px;
  background: #FFFFFF;
  padding: 0 10px;
  display: inline-flex;
  align-items: center;
  gap: 6px;
  font-size: 11.5px;
  color: #334155;
  font-weight: 500;
}
.hdr-btn {
  height: 30px;
  border-radius: 6px;
  background: #2563EB;
  color: #FFFFFF;
  padding: 0 11px;
  display: inline-flex;
  align-items: center;
  gap: 5px;
  font-size: 11.5px;
  font-weight: 600;
}

.dash-body {
  padding: 16px 20px;
  display: flex;
  flex-direction: column;
  gap: 14px;
  flex: 1;
  min-height: 0;
}
.kpi-grid {
  display: grid;
  grid-template-columns: repeat(4, 1fr);
  gap: 12px;
  flex-shrink: 0;
}
.kpi-card {
  background: #FFFFFF;
  border: 1px solid #E2E8F0;
  border-radius: 8px;
  padding: 12px 14px;
  display: flex;
  flex-direction: column;
  gap: 6px;
}
.kpi-top {
  display: flex;
  align-items: center;
  justify-content: space-between;
  font-size: 11.5px;
  color: #64748B;
  font-weight: 500;
}
.kpi-val {
  font-size: 21px;
  font-weight: 700;
  letter-spacing: -0.025em;
  color: #0F172A;
  line-height: 1.15;
}
.kpi-foot {
  display: flex;
  align-items: center;
  justify-content: space-between;
  font-size: 11px;
  color: #64748B;
}
.delta-up {
  color: #059669;
  background: #ECFDF5;
  padding: 1px 6px;
  border-radius: 4px;
  font-weight: 600;
}
.delta-blue {
  color: #2563EB;
  background: #EFF6FF;
  padding: 1px 6px;
  border-radius: 4px;
  font-weight: 600;
}

.content-grid {
  display: grid;
  grid-template-columns: 1.66fr 1fr;
  gap: 12px;
  flex: 1;
  min-height: 0;
}
.panel {
  background: #FFFFFF;
  border: 1px solid #E2E8F0;
  border-radius: 8px;
  padding: 14px 16px;
  display: flex;
  flex-direction: column;
  min-height: 0;
}
.panel-head {
  display: flex;
  align-items: flex-start;
  justify-content: space-between;
  margin-bottom: 10px;
}
.panel-title {
  font-size: 13.5px;
  font-weight: 600;
  color: #0F172A;
}
.panel-sub {
  font-size: 11.5px;
  color: #64748B;
  margin-top: 1px;
}
.legend {
  display: flex;
  align-items: center;
  gap: 12px;
  font-size: 11px;
  color: #64748B;
  margin-top: 2px;
}
.legend span {
  display: inline-flex;
  align-items: center;
  gap: 5px;
}
.legend i {
  width: 8px;
  height: 8px;
  border-radius: 2px;
  display: inline-block;
}
.chart-wrap {
  flex: 1;
  min-height: 0;
  display: flex;
  align-items: center;
}
.chart-foot {
  margin-top: 8px;
  padding-top: 9px;
  border-top: 1px solid #F1F5F9;
  display: flex;
  align-items: center;
  justify-content: space-between;
  font-size: 11px;
  color: #64748B;
}
.chart-foot strong {
  color: #0F172A;
  font-weight: 600;
}

.live-pill {
  display: inline-flex;
  align-items: center;
  gap: 5px;
  font-size: 11px;
  font-weight: 500;
  color: #059669;
  background: #ECFDF5;
  border-radius: 999px;
  padding: 2px 8px;
}
.live-pill i {
  width: 6px;
  height: 6px;
  border-radius: 50%;
  background: #10B981;
}
.session-list {
  display: flex;
  flex-direction: column;
  flex: 1;
}
.session-row {
  display: flex;
  align-items: center;
  gap: 9px;
  padding: 7px 0;
  border-bottom: 1px solid #F1F5F9;
}
.session-row:last-child {
  border-bottom: 0;
}
.s-avatar {
  width: 26px;
  height: 26px;
  border-radius: 6px;
  font-size: 10.5px;
  font-weight: 600;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  flex-shrink: 0;
}
.s-meta {
  min-width: 0;
  flex: 1;
}
.s-user {
  font-size: 11.5px;
  font-weight: 600;
  color: #0F172A;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}
.s-act {
  font-size: 11px;
  color: #64748B;
}
.s-time {
  font-size: 10.5px;
  color: #64748B;
  white-space: nowrap;
}
.s-time.now {
  color: #059669;
  font-weight: 600;
}
.panel-foot {
  margin-top: auto;
  padding-top: 9px;
  border-top: 1px solid #F1F5F9;
  display: flex;
  align-items: center;
  justify-content: space-between;
  font-size: 11px;
  color: #64748B;
}

/* Replay transitions */
.view-hidden {
  display: none !important;
}
.fade-in {
  animation: fadeIn 220ms ease-out both;
}
@keyframes fadeIn {
  from { opacity: 0.25; transform: translateY(4px); }
  to { opacity: 1; transform: translateY(0); }
}
`;

function navIcon(pathD) {
  return `<svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${pathD}</svg>`;
}

function renderAuthView({ email = "", password = "", locked = false, interactive = false } = {}) {
  const lockAlert = locked
    ? `<div class="lock-banner" role="alert">
        <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="#DC2626" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
          <rect x="3" y="11" width="18" height="11" rx="2"/>
          <path d="M7 11V7a5 5 0 0 1 10 0v4"/>
        </svg>
        <div>
          <div class="lock-title">Account temporarily locked</div>
          <div class="lock-desc">Too many failed sign-in attempts (5 of 5). Access is suspended for 15 minutes.</div>
        </div>
      </div>`
    : "";

  const actionButton = locked
    ? `<button type="button" class="btn-locked" disabled>
        <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
          <rect x="3" y="11" width="18" height="11" rx="2"/>
          <path d="M7 11V7a5 5 0 0 1 10 0v4"/>
        </svg>
        <span>Sign-in locked · Try again in 14:58</span>
      </button>`
    : `<button type="${interactive ? "submit" : "button"}" id="signin-btn" class="btn-primary">
        <span id="signin-label">Sign in</span>
      </button>`;

  const inputClass = locked ? ' class="input-locked"' : "";
  const extraFooter = locked
    ? `<div class="auth-note">Need immediate access? <span class="link-muted">Contact workspace administrator</span></div>`
    : `<div class="divider">or</div>
      <button type="button" class="btn-sso">
        <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="#475569" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
          <path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z"/>
        </svg>
        <span>Continue with Single Sign-On (SSO)</span>
      </button>
      <div class="auth-note">Protected by Northstar Identity · v4.8</div>`;

  return `
<div class="auth-shell" id="login-view">
  <aside class="auth-brand">
    <svg class="auth-grid" width="356" height="540" viewBox="0 0 356 540" fill="none" aria-hidden="true">
      <defs>
        <pattern id="ns-grid" width="28" height="28" patternUnits="userSpaceOnUse">
          <path d="M 28 0 L 0 0 0 28" fill="none" stroke="#334155" stroke-width="0.7"/>
        </pattern>
      </defs>
      <rect width="356" height="540" fill="url(#ns-grid)"/>
      <circle cx="320" cy="460" r="140" fill="#2563EB" opacity="0.16"/>
    </svg>

    <div class="brand-row">
      ${BRAND_MARK}
      <span class="brand-name">Northstar</span>
      <span class="brand-pill mono">CLOUD</span>
    </div>

    <div class="brand-copy">
      <h1>Operations visibility, built for security teams.</h1>
      <p>Monitor workspace throughput, customer sessions, and access controls from a single console.</p>
      <ul class="brand-list">
        <li>
          <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="#3B82F6" stroke-width="2.2"><polyline points="20 6 9 17 4 12"/></svg>
          <span>Real-time authenticated session telemetry</span>
        </li>
        <li>
          <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="#3B82F6" stroke-width="2.2"><polyline points="20 6 9 17 4 12"/></svg>
          <span>Automated brute-force lockout protection</span>
        </li>
        <li>
          <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="#3B82F6" stroke-width="2.2"><polyline points="20 6 9 17 4 12"/></svg>
          <span>Immutable SOC 2 workspace audit trail</span>
        </li>
      </ul>
    </div>

    <div class="brand-foot">
      <span class="mono">localhost:5173</span>
      <span class="status-dot"><i></i>All systems operational</span>
    </div>
  </aside>

  <main class="auth-main">
    <form class="auth-card" id="login-form" autocomplete="off">
      <div class="auth-head">
        <h2>Sign in to Northstar</h2>
        <p>Enter your workspace credentials to continue.</p>
      </div>

      ${lockAlert}

      <div class="field">
        <label for="email">Work email</label>
        <input id="email" type="email" value="${email}" placeholder="name@northstar.io"${inputClass}>
      </div>

      <div class="field">
        <label for="password">Password</label>
        <input id="password" type="password" value="${password}" placeholder="Enter password"${inputClass}>
      </div>

      <div class="form-row">
        <span class="check-wrap">
          <span class="check-box">
            <svg width="10" height="10" viewBox="0 0 24 24" fill="none" stroke="#FFFFFF" stroke-width="3"><polyline points="20 6 9 17 4 12"/></svg>
          </span>
          <span>Remember this device</span>
        </span>
        <span class="link-muted">Forgot password?</span>
      </div>

      ${actionButton}
      ${extraFooter}
    </form>
  </main>
</div>`;
}

function renderDashboardView({ hidden = false } = {}) {
  return `
<div class="dash-shell${hidden ? " view-hidden" : ""}" id="dashboard-view">
  <aside class="dash-sidebar">
    <div>
      <div class="sb-top">
        ${BRAND_MARK}
        <span class="brand-name">Northstar</span>
      </div>
      <nav class="sb-nav" aria-label="Workspace navigation">
        <div>
          <div class="sb-group-label">WORKSPACE</div>
          <div class="sb-items">
            <div class="sb-item active">${navIcon('<rect x="3" y="3" width="7" height="7" rx="1"/><rect x="14" y="3" width="7" height="7" rx="1"/><rect x="14" y="14" width="7" height="7" rx="1"/><rect x="3" y="14" width="7" height="7" rx="1"/>')}<span>Overview</span></div>
            <div class="sb-item">${navIcon('<path d="M3 3v18h18"/><path d="M7 14l4-4 3 3 5-6"/>')}<span>Analytics</span></div>
            <div class="sb-item">${navIcon('<path d="M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2"/><circle cx="9" cy="7" r="4"/><path d="M22 21v-2a4 4 0 0 0-3-3.87"/><path d="M16 3.13a4 4 0 0 1 0 7.75"/>')}<span>Customers</span></div>
            <div class="sb-item">${navIcon('<rect x="2" y="5" width="20" height="14" rx="2"/><line x1="2" y1="10" x2="22" y2="10"/>')}<span>Billing</span></div>
          </div>
        </div>
        <div>
          <div class="sb-group-label">SECURITY</div>
          <div class="sb-items">
            <div class="sb-item">${navIcon('<path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z"/>')}<span>Team &amp; Access</span></div>
            <div class="sb-item">${navIcon('<path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"/><polyline points="14 2 14 8 20 8"/><line x1="8" y1="13" x2="16" y2="13"/><line x1="8" y1="17" x2="13" y2="17"/>')}<span>Audit Log</span><span class="sb-badge mono">142</span></div>
            <div class="sb-item">${navIcon('<circle cx="12" cy="12" r="3"/><path d="M19.4 15a1.65 1.65 0 0 0 .33 1.82l.06.06a2 2 0 1 1-2.83 2.83l-.06-.06a1.65 1.65 0 0 0-1.82-.33 1.65 1.65 0 0 0-1 1.51V21a2 2 0 1 1-4 0v-.09a1.65 1.65 0 0 0-1-1.51 1.65 1.65 0 0 0-1.82.33l-.06.06a2 2 0 1 1-2.83-2.83l.06-.06a1.65 1.65 0 0 0 .33-1.82 1.65 1.65 0 0 0-1.51-1H3a2 2 0 1 1 0-4h.09a1.65 1.65 0 0 0 1.51-1 1.65 1.65 0 0 0-.33-1.82l-.06-.06a2 2 0 1 1 2.83-2.83l.06.06a1.65 1.65 0 0 0 1.82.33h.01a1.65 1.65 0 0 0 1-1.51V3a2 2 0 1 1 4 0v.09a1.65 1.65 0 0 0 1 1.51 1.65 1.65 0 0 0 1.82-.33l.06-.06a2 2 0 1 1 2.83 2.83l-.06.06a1.65 1.65 0 0 0-.33 1.82v.01a1.65 1.65 0 0 0 1.51 1H21a2 2 0 1 1 0 4h-.09a1.65 1.65 0 0 0-1.51 1z"/>')}<span>Settings</span></div>
          </div>
        </div>
      </nav>
    </div>

    <div class="sb-user">
      <div class="avatar">LU</div>
      <div class="sb-user-meta">
        <div class="sb-user-name">Locked User<i></i></div>
        <div class="sb-user-email mono">locked.user@northstar.io</div>
      </div>
    </div>
  </aside>

  <div class="dash-main">
    <header class="dash-header">
      <div class="hdr-left">
        <span class="hdr-title">Overview</span>
        <span class="env-pill">Production</span>
      </div>
      <div class="hdr-right">
        <div class="hdr-search">
          <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><circle cx="11" cy="11" r="8"/><line x1="21" y1="21" x2="16.65" y2="16.65"/></svg>
          <span>Search workspace…</span>
        </div>
        <div class="hdr-chip">
          <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="#64748B" stroke-width="1.8"><rect x="3" y="4" width="18" height="18" rx="2"/><line x1="16" y1="2" x2="16" y2="6"/><line x1="8" y1="2" x2="8" y2="6"/><line x1="3" y1="10" x2="21" y2="10"/></svg>
          <span>Last 30 days</span>
        </div>
        <div class="hdr-btn">+ New Report</div>
      </div>
    </header>

    <main class="dash-body">
      <section class="kpi-grid" aria-label="Key metrics">
        <div class="kpi-card">
          <div class="kpi-top"><span>Monthly Revenue</span></div>
          <div class="kpi-val">$148,920</div>
          <div class="kpi-foot"><span class="delta-up">+14.2%</span><span>vs prior 30d</span></div>
        </div>
        <div class="kpi-card">
          <div class="kpi-top"><span>Active Sessions</span></div>
          <div class="kpi-val">2,847</div>
          <div class="kpi-foot"><span class="delta-up">+8.6%</span><span>428 concurrent</span></div>
        </div>
        <div class="kpi-card">
          <div class="kpi-top"><span>Auth Success</span></div>
          <div class="kpi-val">99.4%</div>
          <div class="kpi-foot"><span class="delta-blue">Stable</span><span>1.2M checks</span></div>
        </div>
        <div class="kpi-card">
          <div class="kpi-top"><span>API Latency (p95)</span></div>
          <div class="kpi-val">42 ms</div>
          <div class="kpi-foot"><span class="delta-up">-6 ms</span><span>US-West</span></div>
        </div>
      </section>

      <section class="content-grid">
        <div class="panel">
          <div class="panel-head">
            <div>
              <div class="panel-title">Workspace Throughput</div>
              <div class="panel-sub">Authenticated requests per day · Apr 1 – Apr 30</div>
            </div>
            <div class="legend">
              <span><i style="background:#2563EB"></i>Current 30d</span>
              <span><i style="background:#CBD5E1"></i>Previous</span>
            </div>
          </div>

          <div class="chart-wrap">
            <svg width="100%" height="218" viewBox="0 0 436 218" fill="none" aria-label="Throughput chart">
              <defs>
                <linearGradient id="blueArea" x1="0" y1="16" x2="0" y2="188" gradientUnits="userSpaceOnUse">
                  <stop offset="0%" stop-color="#2563EB" stop-opacity="0.26"/>
                  <stop offset="75%" stop-color="#3B82F6" stop-opacity="0.06"/>
                  <stop offset="100%" stop-color="#3B82F6" stop-opacity="0"/>
                </linearGradient>
              </defs>

              <!-- Gridlines -->
              <g stroke="#F1F5F9" stroke-width="1">
                <line x1="34" y1="24" x2="424" y2="24"/>
                <line x1="34" y1="65" x2="424" y2="65"/>
                <line x1="34" y1="106" x2="424" y2="106"/>
                <line x1="34" y1="147" x2="424" y2="147"/>
                <line x1="34" y1="188" x2="424" y2="188" stroke="#E2E8F0"/>
              </g>

              <!-- Y-axis labels -->
              <g fill="#94A3B8" font-size="10" font-family="Segoe UI, system-ui, sans-serif">
                <text x="0" y="28">100k</text>
                <text x="5" y="69">75k</text>
                <text x="5" y="110">50k</text>
                <text x="5" y="151">25k</text>
                <text x="16" y="191">0</text>
              </g>

              <!-- Prior period dashed line -->
              <path
                d="M34 156 C76 148, 104 142, 146 132 C188 122, 224 134, 266 116 C308 98, 352 104, 424 84"
                stroke="#CBD5E1"
                stroke-width="1.75"
                stroke-dasharray="4 4"
                stroke-linecap="round"
              />

              <!-- Area fill -->
              <path
                d="M34 138 C70 130, 96 108, 134 114 C172 120, 200 84, 240 80 C278 76, 304 42, 342 46 C374 49, 396 58, 424 34 L424 188 L34 188 Z"
                fill="url(#blueArea)"
              />

              <!-- Active blue line -->
              <path
                d="M34 138 C70 130, 96 108, 134 114 C172 120, 200 84, 240 80 C278 76, 304 42, 342 46 C374 49, 396 58, 424 34"
                stroke="#2563EB"
                stroke-width="2.6"
                stroke-linecap="round"
                stroke-linejoin="round"
              />

              <!-- Highlight vertical guide & dot -->
              <line x1="342" y1="46" x2="342" y2="188" stroke="#93C5FD" stroke-width="1" stroke-dasharray="3 3"/>
              <circle cx="342" cy="46" r="7" fill="#2563EB" opacity="0.18"/>
              <circle cx="342" cy="46" r="4" fill="#FFFFFF" stroke="#2563EB" stroke-width="2.4"/>

              <!-- Clean tooltip pill -->
              <g transform="translate(268, 12)">
                <rect width="122" height="24" rx="5" fill="#0F172A"/>
                <text x="10" y="15.5" fill="#94A3B8" font-size="10" font-family="Segoe UI, system-ui, sans-serif">Apr 24</text>
                <text x="50" y="15.5" fill="#FFFFFF" font-size="10.5" font-weight="600" font-family="Segoe UI, system-ui, sans-serif">86,420 req</text>
              </g>

              <!-- X-axis labels -->
              <g fill="#94A3B8" font-size="10" font-family="Segoe UI, system-ui, sans-serif">
                <text x="34" y="206">Apr 1</text>
                <text x="124" y="206">Apr 8</text>
                <text x="216" y="206">Apr 15</text>
                <text x="310" y="206">Apr 22</text>
                <text x="394" y="206">Apr 30</text>
              </g>
            </svg>
          </div>

          <div class="chart-foot">
            <span>Peak daily volume: <strong>86,420</strong></span>
            <span>Avg response: <strong>38 ms</strong> · 99.98% uptime</span>
          </div>
        </div>

        <div class="panel">
          <div class="panel-head">
            <div>
              <div class="panel-title">Recent Sessions</div>
              <div class="panel-sub">Active workspace activity</div>
            </div>
            <span class="live-pill"><i></i>Live</span>
          </div>

          <div class="session-list">
            <div class="session-row">
              <div class="s-avatar" style="background:#EFF6FF;color:#1D4ED8">LU</div>
              <div class="s-meta">
                <div class="s-user">locked.user@northstar.io</div>
                <div class="s-act">Signed in · Web Console</div>
              </div>
              <span class="s-time now">Just now</span>
            </div>
            <div class="session-row">
              <div class="s-avatar" style="background:#F1F5F9;color:#334155">AM</div>
              <div class="s-meta">
                <div class="s-user">alex.morgan@northstar.io</div>
                <div class="s-act">Exported Q2 revenue CSV</div>
              </div>
              <span class="s-time">6m ago</span>
            </div>
            <div class="session-row">
              <div class="s-avatar" style="background:#F1F5F9;color:#334155">SK</div>
              <div class="s-meta">
                <div class="s-user">sara.kim@northstar.io</div>
                <div class="s-act">Updated SAML metadata</div>
              </div>
              <span class="s-time">18m ago</span>
            </div>
            <div class="session-row">
              <div class="s-avatar" style="background:#F1F5F9;color:#334155">DP</div>
              <div class="s-meta">
                <div class="s-user">dev.patel@northstar.io</div>
                <div class="s-act">Rotated service token</div>
              </div>
              <span class="s-time">42m ago</span>
            </div>
            <div class="session-row">
              <div class="s-avatar" style="background:#F1F5F9;color:#334155">EL</div>
              <div class="s-meta">
                <div class="s-user">elena.lin@northstar.io</div>
                <div class="s-act">Reviewed audit export</div>
              </div>
              <span class="s-time">1h ago</span>
            </div>
          </div>

          <div class="panel-foot">
            <span>4 regions active</span>
            <span class="mono">us-west-2</span>
          </div>
        </div>
      </section>
    </main>
  </div>
</div>`;
}

function buildDocument(bodyHtml, scriptHtml = "") {
  return `<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <title>Northstar Workspace</title>
  <style>${BASE_CSS}</style>
</head>
<body>
  ${bodyHtml}
  ${scriptHtml ? `<script>${scriptHtml}</script>` : ""}
</body>
</html>`;
}

async function waitTwoFrames(page) {
  await page.evaluate(
    () =>
      new Promise((resolve) =>
        requestAnimationFrame(() => requestAnimationFrame(resolve))
      )
  );
}

async function main() {
  fs.mkdirSync(mediaDir, { recursive: true });

  const executablePath = findCachedChromium();
  const browser = await chromium.launch({
    headless: true,
    ...(executablePath ? { executablePath } : {})
  });

  const tmpVideoDir = fs.mkdtempSync(path.join(os.tmpdir(), "casesnap-media-"));

  try {
    // 1. Capture crisp 960x540 PNG screenshots
    const shotContext = await browser.newContext({
      viewport: VIEWPORT,
      deviceScaleFactor: 1
    });
    await shotContext.route(/^https?:\/\//i, (route) => route.abort());
    const shotPage = await shotContext.newPage();

    const shots = [
      {
        file: "login.png",
        html: buildDocument(
          renderAuthView({
            email: "alex.morgan@northstar.io",
            password: "••••••••••••",
            locked: false
          })
        )
      },
      {
        file: "locked.png",
        html: buildDocument(
          renderAuthView({
            email: "locked.user@northstar.io",
            password: "••••••••••••",
            locked: true
          })
        )
      },
      {
        file: "dashboard.png",
        html: buildDocument(renderDashboardView({ hidden: false }))
      }
    ];

    for (const shot of shots) {
      await shotPage.setContent(shot.html, { waitUntil: "load" });
      await waitTwoFrames(shotPage);
      await shotPage.screenshot({
        path: path.join(mediaDir, shot.file),
        type: "png"
      });
    }
    await shotContext.close();

    // 2. Record short login -> erroneously signed-in dashboard WebM video
    const videoContext = await browser.newContext({
      viewport: VIEWPORT,
      deviceScaleFactor: 1,
      recordVideo: {
        dir: tmpVideoDir,
        size: VIEWPORT
      }
    });
    await videoContext.route(/^https?:\/\//i, (route) => route.abort());
    const videoPage = await videoContext.newPage();

    const replayScript = `
      const form = document.getElementById("login-form");
      const btn = document.getElementById("signin-btn");
      const loginView = document.getElementById("login-view");
      const dashView = document.getElementById("dashboard-view");

      form.addEventListener("submit", (e) => {
        e.preventDefault();
        btn.classList.add("loading");
        btn.disabled = true;
        btn.innerHTML = '<span class="spinner"></span><span>Signing in…</span>';
        setTimeout(() => {
          loginView.classList.add("view-hidden");
          dashView.classList.remove("view-hidden");
          dashView.classList.add("fade-in");
        }, 520);
      });
    `;

    const replayHtml = buildDocument(
      `${renderAuthView({ email: "", password: "", locked: false, interactive: true })}${renderDashboardView({ hidden: true })}`,
      replayScript
    );

    await videoPage.setContent(replayHtml, { waitUntil: "load" });
    await waitTwoFrames(videoPage);
    await videoPage.waitForTimeout(380);

    await videoPage.click("#email");
    await videoPage.type("#email", "locked.user@northstar.io", { delay: 26 });
    await videoPage.waitForTimeout(140);

    await videoPage.click("#password");
    await videoPage.type("#password", "Northstar!2026", { delay: 24 });
    await videoPage.waitForTimeout(200);

    await videoPage.click("#signin-btn");
    await videoPage.waitForSelector("#dashboard-view:not(.view-hidden)", { timeout: 5000 });
    await videoPage.waitForTimeout(1450);

    const video = videoPage.video();
    await videoPage.close();
    await video.saveAs(path.join(mediaDir, "replay.webm"));
    await videoContext.close();

    console.log("Generated preview media in", mediaDir);
  } finally {
    await browser.close();
    fs.rmSync(tmpVideoDir, { recursive: true, force: true });
  }
}

main().catch((err) => {
  console.error(err);
  process.exitCode = 1;
});
