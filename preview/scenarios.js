/* ==========================================================================
   CaseSnap Preview Scenarios (Pure Mock Data, Zero External Dependencies)
   ========================================================================== */

export const SAMPLE_PROMPT =
  'Use casesnap-mcp to test ticket AUTH-123 on http://localhost:5173, register unit and browser cases, and collect evidence.';

function buildMix50Cases() {
  const cases = [];

  // 20 Browser (Playwright) cases: 2 Failed, 1 Blocked, 1 Running, 1 Pending, 15 Passed
  const browserSpecs = [
    ['E01', 'Checkout submits with expired card warning', 'Failed', '2.6s', 'Expected inline card error banner, got HTTP 500 toast', 'assertion', './media/dashboard.png', './media/replay.webm', './media/e01-trace.zip', 'AC-1'],
    ['E02', 'Promo code discount recalculates tax total', 'Failed', '2.1s', 'Tax line did not refresh after coupon apply', 'assertion', './media/login.png', null, './media/e02-trace.zip', 'AC-2'],
    ['E03', 'Redirect to 3DS challenge frame', 'Blocked', '1.4s', 'Sandbox ACS endpoint timed out after 5000ms', 'unknown', null, null, null, 'AC-2'],
    ['E04', 'Persist cart items across tab reload', 'Running', '—', null, 'normal', null, null, null, 'AC-3'],
    ['E05', 'Show free-shipping threshold progress bar', 'Pending', '—', null, 'normal', null, null, null, 'AC-3'],
    ['E06', 'Add single SKU from product card', 'Passed', '1.1s', null, 'normal', './media/login.png', null, null, 'AC-1'],
    ['E07', 'Increment quantity updates subtotal', 'Passed', '1.3s', null, 'normal', null, null, null, 'AC-1'],
    ['E08', 'Remove last item shows empty cart state', 'Passed', '0.9s', null, 'normal', null, null, null, 'AC-1'],
    ['E09', 'Switch currency selector to EUR', 'Passed', '1.2s', null, 'normal', null, null, null, 'AC-2'],
    ['E10', 'Validate required shipping postal code', 'Passed', '1.0s', null, 'normal', null, null, null, 'AC-2'],
    ['E11', 'Autocomplete saved billing address', 'Passed', '1.4s', null, 'normal', null, null, null, 'AC-2'],
    ['E12', 'Toggle gift receipt checkbox in drawer', 'Passed', '0.8s', null, 'normal', null, null, null, 'AC-3'],
    ['E13', 'Apply store credit balance partially', 'Passed', '1.5s', null, 'normal', null, null, null, 'AC-3'],
    ['E14', 'Keep selected delivery window on back nav', 'Passed', '1.2s', null, 'normal', null, null, null, 'AC-3'],
    ['E15', 'Display VAT breakdown for EU orders', 'Passed', '1.1s', null, 'normal', null, null, null, 'AC-4'],
    ['E16', 'Prevent duplicate submit on slow network', 'Passed', '1.7s', null, 'normal', null, null, null, 'AC-4'],
    ['E17', 'Render order confirmation receipt number', 'Passed', '1.3s', null, 'normal', null, null, null, 'AC-4'],
    ['E18', 'Download PDF invoice link opens viewer', 'Passed', '1.0s', null, 'normal', null, null, null, 'AC-4'],
    ['E19', 'Restore guest cart after sign-in merge', 'Passed', '1.6s', null, 'normal', null, null, null, 'AC-5'],
    ['E20', 'Keyboard navigation across checkout steps', 'Passed', '0.9s', null, 'normal', null, null, null, 'AC-5']
  ];

  for (const [id, name, status, duration, error, kind, image, video, trace, ac] of browserSpecs) {
    cases.push({
      id,
      name,
      type: 'Browser',
      status,
      duration,
      error,
      kind,
      image,
      video,
      trace,
      deleted: false,
      ac
    });
  }

  // 30 Unit cases: 2 Failed, 1 Running, 2 Pending, 25 Passed
  const unitNames = [
    'Calculate tiered shipping rate for domestic parcel',
    'Round fractional tax cents using half-even rule',
    'Reject negative discount amount in coupon parser',
    'Clamp cart item quantity to inventory limit',
    'Merge duplicate line items by SKU and variant',
    'Format minor currency units for JPY and USD',
    'Validate ISO-3166 country code in address',
    'Expire guest cart token after 7 days',
    'Compute prorated coupon split across items',
    'Normalize whitespace in promo code input',
    'Detect conflicting stackable discount rules',
    'Verify idempotency key uniqueness window',
    'Serialize order snapshot for webhook payload',
    'Mask primary account number in audit log',
    'Reject checkout payload with stale price hash',
    'Apply regional digital goods tax exemption',
    'Calculate gift card remaining balance',
    'Preserve line-item metadata during split shipment',
    'Map gateway decline code to user message',
    'Enforce minimum order total for promo code',
    'Recalculate totals after item removal',
    'Validate postal code format per country',
    'Parse multi-currency settlement exchange rate',
    'Guard against zero-amount payment intent',
    'Emit analytics event on order placement',
    'Sort shipping methods by estimated arrival',
    'Compute loyalty points earned on net subtotal',
    'Handle empty tax nexus table gracefully',
    'Sanitize customer delivery instructions text',
    'Verify HMAC signature on payment callback'
  ];

  unitNames.forEach((name, idx) => {
    const num = String(idx + 1).padStart(2, '0');
    let status = 'Passed';
    let duration = `${14 + ((idx * 7) % 38)}ms`;
    let error = null;
    let kind = 'normal';

    if (idx === 0) {
      status = 'Failed';
      duration = '42ms';
      error = 'Expected 1299 cents for 2kg parcel, received 1499';
      kind = 'assertion';
    } else if (idx === 1) {
      status = 'Failed';
      duration = '36ms';
      error = 'Half-even rounding drifted by 1 cent on 0.025 boundary';
      kind = 'assertion';
    } else if (idx === 2) {
      status = 'Running';
      duration = '—';
    } else if (idx === 3 || idx === 4) {
      status = 'Pending';
      duration = '—';
    }

    cases.push({
      id: `U${num}`,
      name,
      type: 'Unit',
      status,
      duration,
      error,
      kind,
      image: null,
      video: null,
      trace: null,
      deleted: false,
      ac: `AC-${(idx % 5) + 1}`
    });
  });

  return cases;
}

function createRevisionSnapshot(base, patch) {
  const stageOverrides = patch.stageOverrides || {};
  const caseOverrides = patch.caseOverrides || {};
  return {
    ...base,
    id: patch.id,
    status: patch.status,
    duration: patch.duration,
    acCovered: patch.acCovered ?? base.acCovered,
    acTotal: patch.acTotal ?? base.acTotal,
    activity: patch.activity,
    stages: base.stages.map((st) => ({
      ...st,
      ...(stageOverrides[st.id] || {})
    })),
    cases: base.cases.map((c) => ({
      ...c,
      ...(caseOverrides[c.id] || {}),
      deleted: false
    }))
  };
}

export function createInitialRuns() {
  const runs = [
    {
      id: 'R042',
      ticket: 'AUTH-123',
      title: 'Account Lockout',
      url: 'localhost:5173',
      status: 'Failed',
      project: 'my-app',
      group: 'Today',
      duration: '1m 32s',
      acCovered: 4,
      acTotal: 4,
      revisions: [
        { id: 'R042', label: 'R042 · Failed (current)', duration: '1m 32s' },
        { id: 'R041', label: 'R041 · Failed · 18m ago', duration: '1m 28s' },
        { id: 'R040', label: 'R040 · Passed · yesterday', duration: '1m 19s' }
      ],
      activity: 'Completed R042 · 6 passed, 1 failed (E03 assertion at step 4 of 5)',
      stages: [
        { id: 'ticket', label: 'Ticket', status: 'Passed', note: 'AUTH-123 · 4 acceptance criteria extracted (lockout threshold, banner, blocked login, cooldown).' },
        { id: 'context', label: 'Context', status: 'Passed', note: 'Synced 6 pages on localhost:5173 (/login, /dashboard, /account-locked).' },
        { id: 'plan', label: 'Plan', status: 'Passed', note: '7 cases registered (4 Unit, 3 Browser) · 4/4 acceptance criteria covered.' },
        { id: 'tests', label: 'Tests', status: 'Failed', note: '7/7 completed · 6 passed, 1 failed · E03 failed assertion on locked login.' },
        { id: 'report', label: 'Report', status: 'Passed', note: 'Evidence indexed · screenshot, replay video, and mock trace ready.' }
      ],
      cases: [
        {
          id: 'U01',
          name: 'Count failed login attempts',
          type: 'Unit',
          status: 'Passed',
          duration: '32ms',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-1'
        },
        {
          id: 'U02',
          name: 'Reject locked account token',
          type: 'Unit',
          status: 'Passed',
          duration: '48ms',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-2'
        },
        {
          id: 'U03',
          name: 'Reset counter after cooldown',
          type: 'Unit',
          status: 'Passed',
          duration: '29ms',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-4'
        },
        {
          id: 'U04',
          name: 'Emit lockout security audit event',
          type: 'Unit',
          status: 'Passed',
          duration: '41ms',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-4'
        },
        {
          id: 'E01',
          name: 'Login with wrong password',
          type: 'Browser',
          status: 'Passed',
          duration: '1.2s',
          error: null,
          kind: 'normal',
          image: './media/login.png',
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-1'
        },
        {
          id: 'E02',
          name: 'Lock banner after fifth failure',
          type: 'Browser',
          status: 'Passed',
          duration: '1.8s',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-2'
        },
        {
          id: 'E03',
          name: 'Login after account locked',
          type: 'Browser',
          status: 'Failed',
          duration: '2.4s',
          error: 'Locked account reached dashboard',
          kind: 'assertion',
          image: './media/dashboard.png',
          video: './media/replay.webm',
          trace: './media/e03-trace.zip',
          deleted: false,
          ac: 'AC-3'
        }
      ]
    },
    {
      id: 'R044',
      ticket: 'MIX-050',
      title: 'Checkout & Pricing Regression Suite',
      url: 'localhost:5173',
      status: 'Running',
      project: 'my-app',
      group: 'Today',
      duration: '2m 14s',
      acCovered: 4,
      acTotal: 5,
      revisions: [
        { id: 'R044', label: 'R044 · Running (50 cases)', duration: '2m 14s' }
      ],
      activity: 'Running MIX-050 · 45/50 completed (4 failed, 1 blocked, 2 running)',
      stages: [
        { id: 'ticket', label: 'Ticket', status: 'Passed', note: 'MIX-050 · 5 checkout & pricing acceptance criteria parsed.' },
        { id: 'context', label: 'Context', status: 'Passed', note: 'Synced 11 storefront & checkout routes on localhost:5173.' },
        { id: 'plan', label: 'Plan', status: 'Passed', note: '50 cases registered (30 Unit, 20 Browser).' },
        { id: 'tests', label: 'Tests', status: 'Running', note: '45/50 completed · 40 passed, 4 failed, 1 blocked, 2 running, 3 pending.' },
        { id: 'report', label: 'Report', status: 'Pending', note: 'Report will finalize once active cases finish.' }
      ],
      cases: buildMix50Cases()
    },
    {
      id: 'R045',
      ticket: 'UNIT-007',
      title: 'Token Rotation & Signature Checks',
      url: 'localhost:5173',
      status: 'Failed',
      project: 'my-app',
      group: 'Today',
      duration: '0m 22s',
      acCovered: 2,
      acTotal: 3,
      revisions: [
        { id: 'R045', label: 'R045 · Failed', duration: '0m 22s' }
      ],
      activity: 'Completed R045 · 2 unit failures, 3 browser checks passed',
      stages: [
        { id: 'ticket', label: 'Ticket', status: 'Passed', note: 'UNIT-007 · 3 token rotation acceptance criteria extracted.' },
        { id: 'context', label: 'Context', status: 'Passed', note: 'Synced /auth/refresh and /settings/sessions on localhost:5173.' },
        { id: 'plan', label: 'Plan', status: 'Passed', note: '7 cases registered (4 Unit, 3 Browser).' },
        { id: 'tests', label: 'Tests', status: 'Failed', note: '7/7 completed · 2 Unit failed, 3 Browser passed.' },
        { id: 'report', label: 'Report', status: 'Passed', note: 'Unit assertion diffs captured cleanly.' }
      ],
      cases: [
        {
          id: 'U01',
          name: 'Reject reused refresh token family',
          type: 'Unit',
          status: 'Failed',
          duration: '38ms',
          error: 'Revoked family token still returned 200 OK',
          kind: 'assertion',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-1'
        },
        {
          id: 'U02',
          name: 'Rotate signing key ID on grace expiry',
          type: 'Unit',
          status: 'Failed',
          duration: '44ms',
          error: 'Expected kid=v2 after grace window, got kid=v1',
          kind: 'assertion',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-2'
        },
        {
          id: 'U03',
          name: 'Verify clock skew tolerance of 30s',
          type: 'Unit',
          status: 'Passed',
          duration: '19ms',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-2'
        },
        {
          id: 'U04',
          name: 'Strip expired session cookie on logout',
          type: 'Unit',
          status: 'Passed',
          duration: '22ms',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-3'
        },
        {
          id: 'E01',
          name: 'Silent refresh keeps dashboard open',
          type: 'Browser',
          status: 'Passed',
          duration: '1.3s',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-1'
        },
        {
          id: 'E02',
          name: 'Revoke active device from session list',
          type: 'Browser',
          status: 'Passed',
          duration: '1.6s',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-2'
        },
        {
          id: 'E03',
          name: 'Sign out clears local auth state',
          type: 'Browser',
          status: 'Passed',
          duration: '1.1s',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-3'
        }
      ]
    },
    {
      id: 'R043',
      ticket: 'AUTH-124',
      title: 'Session Timeout Redirect',
      url: 'localhost:5173',
      status: 'Running',
      project: 'my-app',
      group: 'Today',
      duration: '0m 38s',
      acCovered: 2,
      acTotal: 3,
      revisions: [
        { id: 'R043', label: 'R043 · Running (live)', duration: '0m 38s' }
      ],
      activity: 'Running E02 · Waiting for idle session expiry redirect on localhost:5173…',
      stages: [
        { id: 'ticket', label: 'Ticket', status: 'Passed', note: 'AUTH-124 · 3 acceptance criteria parsed.' },
        { id: 'context', label: 'Context', status: 'Passed', note: 'Synced auth guard routes on localhost:5173.' },
        { id: 'plan', label: 'Plan', status: 'Passed', note: '5 cases registered (2 Unit, 3 Browser).' },
        { id: 'tests', label: 'Tests', status: 'Running', note: '3/5 completed · running E02 (Redirect to login on timeout).' },
        { id: 'report', label: 'Report', status: 'Pending', note: 'Waiting for remaining browser cases to complete.' }
      ],
      cases: [
        {
          id: 'U01',
          name: 'Expire idle JWT after 15 minutes',
          type: 'Unit',
          status: 'Passed',
          duration: '24ms',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-1'
        },
        {
          id: 'U02',
          name: 'Reject stale refresh cookie',
          type: 'Unit',
          status: 'Passed',
          duration: '31ms',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-1'
        },
        {
          id: 'E01',
          name: 'Keep active session alive on click',
          type: 'Browser',
          status: 'Passed',
          duration: '1.4s',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-2'
        },
        {
          id: 'E02',
          name: 'Redirect to login on timeout',
          type: 'Browser',
          status: 'Running',
          duration: '—',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-2'
        },
        {
          id: 'E03',
          name: 'Preserve return URL after re-login',
          type: 'Browser',
          status: 'Pending',
          duration: '—',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-3'
        }
      ]
    },
    {
      id: 'R039',
      ticket: 'PAY-042',
      title: 'Idempotent Refund Retry',
      url: 'localhost:5173',
      status: 'Passed',
      project: 'my-app',
      group: 'Today',
      duration: '0m 54s',
      acCovered: 3,
      acTotal: 3,
      revisions: [
        { id: 'R039', label: 'R039 · Passed', duration: '0m 54s' },
        { id: 'R038', label: 'R038 · Failed · 2h ago', duration: '1m 05s' }
      ],
      activity: 'Completed R039 · 4/4 cases passed with zero regressions',
      stages: [
        { id: 'ticket', label: 'Ticket', status: 'Passed', note: 'PAY-042 · 3 acceptance criteria parsed.' },
        { id: 'context', label: 'Context', status: 'Passed', note: 'Synced order drawer & refund modal on localhost:5173.' },
        { id: 'plan', label: 'Plan', status: 'Passed', note: '4 cases planned (2 Unit, 2 Browser) · 3/3 AC covered.' },
        { id: 'tests', label: 'Tests', status: 'Passed', note: '4/4 completed · all checks passed.' },
        { id: 'report', label: 'Report', status: 'Passed', note: 'Run finalized cleanly.' }
      ],
      cases: [
        {
          id: 'U01',
          name: 'Deduplicate refund idempotency key',
          type: 'Unit',
          status: 'Passed',
          duration: '19ms',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-1'
        },
        {
          id: 'U02',
          name: 'Reject refund exceeding captured amount',
          type: 'Unit',
          status: 'Passed',
          duration: '27ms',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-2'
        },
        {
          id: 'E01',
          name: 'Submit partial refund from order drawer',
          type: 'Browser',
          status: 'Passed',
          duration: '1.6s',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-2'
        },
        {
          id: 'E02',
          name: 'Double-click refund button submits once',
          type: 'Browser',
          status: 'Passed',
          duration: '1.9s',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-3'
        }
      ]
    },
    {
      id: 'R037',
      ticket: 'TLS-101',
      title: 'Staging HTTPS Certificate Check',
      url: 'https://192.168.1.24:5173',
      status: 'Blocked',
      project: 'my-app',
      group: 'Yesterday',
      duration: '0m 12s',
      acCovered: 1,
      acTotal: 2,
      revisions: [
        { id: 'R037', label: 'R037 · Blocked', duration: '0m 12s' }
      ],
      activity: 'Blocked at step 1 · ERR_CERT_COMMON_NAME_INVALID across 5 browser cases',
      stages: [
        { id: 'ticket', label: 'Ticket', status: 'Passed', note: 'TLS-101 · staging login verification over HTTPS.' },
        { id: 'context', label: 'Context', status: 'Passed', note: 'Target origin https://192.168.1.24:5173 registered.' },
        { id: 'plan', label: 'Plan', status: 'Passed', note: '6 cases planned (1 Unit, 5 Browser).' },
        { id: 'tests', label: 'Tests', status: 'Blocked', note: '5 browser cases blocked at step 1: Certificate does not match host.' },
        { id: 'report', label: 'Report', status: 'Passed', note: 'Structured navigation diagnostics preserved without masking root cause.' }
      ],
      cases: [
        {
          id: 'U01',
          name: 'Validate strict TLS hostname allowlist',
          type: 'Unit',
          status: 'Passed',
          duration: '21ms',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-1'
        },
        {
          id: 'E01',
          name: 'Open login page over staging IP',
          type: 'Browser',
          status: 'Blocked',
          duration: '0.8s',
          error: 'Certificate does not match host',
          errorCode: 'ERR_CERT_COMMON_NAME_INVALID',
          failureCategory: 'tls_certificate',
          environment: 'https://192.168.1.24:5173',
          failureContext: 'step-1:goto:/login',
          kind: 'cert',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-2'
        },
        {
          id: 'E02',
          name: 'Submit credentials on staging host',
          type: 'Browser',
          status: 'Blocked',
          duration: '0.6s',
          error: 'Certificate does not match host',
          errorCode: 'ERR_CERT_COMMON_NAME_INVALID',
          failureCategory: 'tls_certificate',
          environment: 'https://192.168.1.24:5173',
          failureContext: 'step-1:goto:/login',
          kind: 'cert',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-2'
        },
        {
          id: 'E03',
          name: 'Verify dashboard session cookie over HTTPS',
          type: 'Browser',
          status: 'Blocked',
          duration: '0.7s',
          error: 'Certificate does not match host',
          errorCode: 'ERR_CERT_COMMON_NAME_INVALID',
          failureCategory: 'tls_certificate',
          environment: 'https://192.168.1.24:5173',
          failureContext: 'step-1:goto:/login',
          kind: 'cert',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-2'
        },
        {
          id: 'E04',
          name: 'Load account profile route on staging IP',
          type: 'Browser',
          status: 'Blocked',
          duration: '0.5s',
          error: 'Certificate does not match host',
          errorCode: 'ERR_CERT_COMMON_NAME_INVALID',
          failureCategory: 'tls_certificate',
          environment: 'https://192.168.1.24:5173',
          failureContext: 'step-1:goto:/login',
          kind: 'cert',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-2'
        },
        {
          id: 'E05',
          name: 'Trigger sign-out redirect on staging host',
          type: 'Browser',
          status: 'Blocked',
          duration: '0.6s',
          error: 'Certificate does not match host',
          errorCode: 'ERR_CERT_COMMON_NAME_INVALID',
          failureCategory: 'tls_certificate',
          environment: 'https://192.168.1.24:5173',
          failureContext: 'step-1:goto:/login',
          kind: 'cert',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-2'
        }
      ]
    },
    {
      id: 'R036',
      ticket: 'WEB-204',
      title: 'Localhost Login Navigation',
      url: 'http://localhost:5173',
      status: 'Blocked',
      project: 'my-app',
      group: 'Yesterday',
      duration: '0m 18s',
      acCovered: 1,
      acTotal: 2,
      revisions: [
        { id: 'R036', label: 'R036 · Blocked', duration: '0m 18s' }
      ],
      activity: 'Blocked at step 1 · Could not open page (DOM sync succeeded, navigation cause unconfirmed)',
      stages: [
        { id: 'ticket', label: 'Ticket', status: 'Passed', note: 'WEB-204 · verify login bootstrap on localhost:5173.' },
        { id: 'context', label: 'Context', status: 'Passed', note: 'DOM sync succeeded on http://localhost:5173/login.' },
        { id: 'plan', label: 'Plan', status: 'Passed', note: '3 cases planned (1 Unit, 2 Browser).' },
        { id: 'tests', label: 'Tests', status: 'Blocked', note: 'E01 blocked at step 1 · Could not open page (diagnostics attached).' },
        { id: 'report', label: 'Report', status: 'Passed', note: 'Navigation diagnostic signal retained separately from assertion results.' }
      ],
      cases: [
        {
          id: 'U01',
          name: 'Parse loopback origin allowlist',
          type: 'Unit',
          status: 'Passed',
          duration: '17ms',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-1'
        },
        {
          id: 'E01',
          name: 'Open localhost login route',
          type: 'Browser',
          status: 'Blocked',
          duration: '1.1s',
          error: 'Could not open page',
          kind: 'unknown',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-2'
        },
        {
          id: 'E02',
          name: 'Verify session bootstrap after load',
          type: 'Browser',
          status: 'Pending',
          duration: '—',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-2'
        }
      ]
    },
    {
      id: 'R046',
      ticket: 'DECL-001',
      title: 'Notification Preferences Save',
      url: 'localhost:5173',
      status: 'Passed',
      project: 'my-app',
      group: 'Yesterday',
      duration: '0m 44s',
      acCovered: 3,
      acTotal: 3,
      coverageDeclined: true,
      revisions: [
        { id: 'R046', label: 'R046 · Passed', duration: '0m 44s' }
      ],
      activity: 'Completed R046 · 5/5 cases passed',
      stages: [
        { id: 'ticket', label: 'Ticket', status: 'Passed', note: 'DECL-001 · 3 notification preference criteria parsed.' },
        { id: 'context', label: 'Context', status: 'Passed', note: 'Synced /settings/notifications on localhost:5173.' },
        { id: 'plan', label: 'Plan', status: 'Passed', note: '5 cases registered (3 Unit, 2 Browser).' },
        { id: 'tests', label: 'Tests', status: 'Passed', note: '5/5 completed · all checks passed.' },
        { id: 'report', label: 'Report', status: 'Passed', note: 'Run finalized cleanly.' }
      ],
      cases: [
        {
          id: 'U01',
          name: 'Serialize digest frequency enum',
          type: 'Unit',
          status: 'Passed',
          duration: '16ms',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-1'
        },
        {
          id: 'U02',
          name: 'Default quiet hours to user timezone',
          type: 'Unit',
          status: 'Passed',
          duration: '21ms',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-2'
        },
        {
          id: 'U03',
          name: 'Validate webhook channel URL format',
          type: 'Unit',
          status: 'Passed',
          duration: '18ms',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-3'
        },
        {
          id: 'E01',
          name: 'Toggle email alerts and persist reload',
          type: 'Browser',
          status: 'Passed',
          duration: '1.3s',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-1'
        },
        {
          id: 'E02',
          name: 'Save quiet hours window in settings',
          type: 'Browser',
          status: 'Passed',
          duration: '1.5s',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-2'
        }
      ]
    },
    {
      id: 'R035',
      ticket: 'USER-102',
      title: 'Profile Email Verification',
      url: 'localhost:5173',
      status: 'Waiting',
      project: 'my-app',
      group: 'Previous',
      duration: '—',
      acCovered: 0,
      acTotal: 3,
      revisions: [
        { id: 'R035', label: 'R035 · Waiting for agent', duration: '—' }
      ],
      activity: 'Waiting for agent · 3 cases registered, awaiting unit and browser execution',
      stages: [
        { id: 'ticket', label: 'Ticket', status: 'Passed', note: 'USER-102 · 3 acceptance criteria parsed.' },
        { id: 'context', label: 'Context', status: 'Passed', note: 'Synced /settings/profile on localhost:5173.' },
        { id: 'plan', label: 'Plan', status: 'Passed', note: '3 cases registered and waiting for connected AI agent.' },
        { id: 'tests', label: 'Tests', status: 'Pending', note: 'Waiting for agent to execute unit tests and report results.' },
        { id: 'report', label: 'Report', status: 'Pending', note: 'Will generate once execution finishes.' }
      ],
      cases: [
        {
          id: 'U01',
          name: 'Generate signed email verification token',
          type: 'Unit',
          status: 'Pending',
          duration: '—',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-1'
        },
        {
          id: 'U02',
          name: 'Invalidate token after single use',
          type: 'Unit',
          status: 'Pending',
          duration: '—',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-2'
        },
        {
          id: 'E01',
          name: 'Clear verification banner after link click',
          type: 'Browser',
          status: 'Pending',
          duration: '—',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-3'
        }
      ]
    },
    {
      id: 'R029',
      ticket: 'BILL-019',
      title: 'Prorated Seat Upgrade Invoice',
      url: 'localhost:4010',
      status: 'Passed',
      project: 'billing-api',
      group: 'Today',
      duration: '0m 41s',
      acCovered: 2,
      acTotal: 2,
      revisions: [
        { id: 'R029', label: 'R029 · Passed', duration: '0m 41s' }
      ],
      activity: 'Completed R029 · 3/3 billing checks passed',
      stages: [
        { id: 'ticket', label: 'Ticket', status: 'Passed', note: 'BILL-019 · mid-cycle seat upgrade calculation.' },
        { id: 'context', label: 'Context', status: 'Passed', note: 'Synced /billing/seats on localhost:4010.' },
        { id: 'plan', label: 'Plan', status: 'Passed', note: '3 cases planned (2 Unit, 1 Browser).' },
        { id: 'tests', label: 'Tests', status: 'Passed', note: '3/3 completed · all passed.' },
        { id: 'report', label: 'Report', status: 'Passed', note: 'Summary exported.' }
      ],
      cases: [
        {
          id: 'U01',
          name: 'Compute mid-cycle seat proration cents',
          type: 'Unit',
          status: 'Passed',
          duration: '14ms',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-1'
        },
        {
          id: 'U02',
          name: 'Keep tax rate stable on seat delta',
          type: 'Unit',
          status: 'Passed',
          duration: '22ms',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-1'
        },
        {
          id: 'E01',
          name: 'Confirm prorated line item in checkout',
          type: 'Browser',
          status: 'Passed',
          duration: '1.5s',
          error: null,
          kind: 'normal',
          image: null,
          video: null,
          trace: null,
          deleted: false,
          ac: 'AC-2'
        }
      ]
    }
  ];

  // Attach revision snapshots for AUTH-123 and PAY-042
  const authRun = runs.find((r) => r.ticket === 'AUTH-123');
  if (authRun) {
    const r041 = createRevisionSnapshot(authRun, {
      id: 'R041',
      status: 'Failed',
      duration: '1m 28s',
      acCovered: 3,
      activity: 'Completed R041 · 5 passed, 2 failed (E02 banner delay, E03 lockout bypass)',
      stageOverrides: {
        tests: { status: 'Failed', note: '7/7 completed · 5 passed, 2 failed · earlier failure before E02 banner fix.' },
        report: { status: 'Passed', note: 'Evidence indexed · earlier failed run snapshot preserved.' }
      },
      caseOverrides: {
        U01: { duration: '35ms' },
        U02: { duration: '51ms' },
        E01: { duration: '1.3s' },
        E02: {
          status: 'Failed',
          duration: '2.1s',
          error: 'Lock banner delayed past timeout',
          kind: 'assertion',
          image: './media/login.png',
          video: null,
          trace: null
        },
        E03: {
          status: 'Failed',
          duration: '2.2s',
          error: 'Lockout banner missing on locked retry',
          kind: 'assertion',
          image: './media/dashboard.png',
          video: null,
          trace: null
        }
      }
    });

    const r040 = createRevisionSnapshot(authRun, {
      id: 'R040',
      status: 'Passed',
      duration: '1m 19s',
      acCovered: 4,
      activity: 'Completed R040 · 7/7 cases passed (lockout banner verified)',
      stageOverrides: {
        tests: { status: 'Passed', note: '7/7 completed · all 7 cases passed on baseline rev 8c41f2.' },
        report: { status: 'Passed', note: 'Evidence indexed · baseline lockout screenshot verified.' }
      },
      caseOverrides: {
        U01: { duration: '30ms' },
        U02: { duration: '44ms' },
        U03: { duration: '27ms' },
        U04: { duration: '39ms' },
        E01: { duration: '1.1s' },
        E02: { duration: '1.7s' },
        E03: {
          status: 'Passed',
          duration: '1.8s',
          error: null,
          kind: 'normal',
          image: './media/locked.png',
          video: null,
          trace: null
        }
      }
    });

    authRun.snapshots = { R042: authRun, R041: r041, R040: r040 };
  }

  const payRun = runs.find((r) => r.ticket === 'PAY-042');
  if (payRun) {
    const r038 = createRevisionSnapshot(payRun, {
      id: 'R038',
      status: 'Failed',
      duration: '1m 05s',
      acCovered: 2,
      activity: 'Completed R038 · 3 passed, 1 failed (E02 duplicate refund submission)',
      stageOverrides: {
        tests: { status: 'Failed', note: '4/4 completed · 3 passed, 1 failed · E02 failed before debounce fix.' }
      },
      caseOverrides: {
        E02: {
          status: 'Failed',
          duration: '2.3s',
          error: 'Duplicate refund submitted on double-click',
          kind: 'assertion'
        }
      }
    });

    payRun.snapshots = { R039: payRun, R038: r038 };
  }

  return runs;
}
