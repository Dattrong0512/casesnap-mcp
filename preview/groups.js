/* ==========================================================================
   Collapsible Group Sorting, Expansion State & Duplicate Failure Clustering
   ========================================================================== */

export function statusKey(status) {
  return String(status || 'Pending').trim().toLowerCase();
}

export function casePriority(status) {
  const k = statusKey(status);
  if (k === 'failed') return 0;
  if (k === 'blocked') return 1;
  if (k === 'running') return 2;
  if (k === 'pending' || k === 'waiting') return 3;
  return 4; // passed
}

export function parseDurationMs(value) {
  const str = String(value || '').trim().toLowerCase();
  if (!str || str === '—' || str === '-') return 0;
  const msMatch = str.match(/^([\d.]+)\s*ms$/);
  if (msMatch) return Number(msMatch[1]) || 0;
  const sMatch = str.match(/^([\d.]+)\s*s$/);
  if (sMatch) return (Number(sMatch[1]) || 0) * 1000;
  const mMatch = str.match(/^(\d+)m\s*([\d.]+)s$/);
  if (mMatch) return (Number(mMatch[1]) * 60 + Number(mMatch[2])) * 1000;
  return 0;
}

export function formatDurationMs(ms) {
  if (!Number.isFinite(ms) || ms <= 0) return '—';
  if (ms < 1000) return `${Math.round(ms)}ms`;
  if (ms < 60000) return `${(ms / 1000).toFixed(1)}s`;
  const mins = Math.floor(ms / 60000);
  const secs = Math.round((ms % 60000) / 1000);
  return `${mins}m ${secs}s`;
}

export function hasArtifact(item) {
  return Boolean(item && !item.deleted && (item.image || item.video || item.trace));
}

export function buildCaseGroups(cases) {
  const indexed = cases.map((item, index) => ({ item, index }));
  const buckets = {
    browser: [],
    unit: []
  };

  for (const entry of indexed) {
    const key = entry.item.type === 'Browser' ? 'browser' : 'unit';
    buckets[key].push(entry);
  }

  const meta = {
    browser: { key: 'browser', label: 'Playwright Tests', icon: 'app-window', testid: 'group-browser', order: 0 },
    unit: { key: 'unit', label: 'Unit Tests', icon: 'flask-conical', testid: 'group-unit', order: 1 }
  };

  const groups = [];
  for (const key of ['browser', 'unit']) {
    const list = buckets[key];
    if (list.length === 0) continue;

    // Stable sort within group: Failed > Blocked > Running > Pending > Passed
    list.sort((a, b) => {
      const diff = casePriority(a.item.status) - casePriority(b.item.status);
      return diff !== 0 ? diff : a.index - b.index;
    });

    const counts = { total: list.length, failed: 0, blocked: 0, running: 0, pending: 0, passed: 0 };
    let durationMs = 0;
    for (const { item } of list) {
      const k = statusKey(item.status);
      if (k === 'failed') counts.failed += 1;
      else if (k === 'blocked') counts.blocked += 1;
      else if (k === 'running') counts.running += 1;
      else if (k === 'passed') counts.passed += 1;
      else counts.pending += 1;
      durationMs += parseDurationMs(item.duration);
    }

    let priority = 4;
    if (counts.failed > 0) priority = 0;
    else if (counts.blocked > 0) priority = 1;
    else if (counts.running > 0) priority = 2;
    else if (counts.pending > 0) priority = 3;

    groups.push({
      ...meta[key],
      priority,
      counts,
      duration: formatDurationMs(durationMs),
      cases: list.map((e) => e.item)
    });
  }

  // Group priority: Failed > Blocked > Running > Pending > Passed-only
  groups.sort((a, b) => (a.priority !== b.priority ? a.priority - b.priority : a.order - b.order));
  return groups;
}

export function defaultGroupExpanded(group, run) {
  if (group.counts.failed > 0 || group.counts.blocked > 0 || group.counts.running > 0) {
    return true;
  }
  const rk = statusKey(run?.status);
  if (group.counts.pending > 0 && (rk === 'running' || rk === 'waiting')) {
    return true;
  }
  return false;
}

export function getExpansionBucket(store, run, view) {
  const scopeKey = `${run.ticket}:${run.id}:${view}`;
  if (!store.has(scopeKey)) store.set(scopeKey, new Map());
  return store.get(scopeKey);
}

export function isGroupExpanded(store, run, view, group, forceOpen = false) {
  if (forceOpen) return true;
  const bucket = getExpansionBucket(store, run, view);
  if (bucket.has(group.key)) return bucket.get(group.key);
  return defaultGroupExpanded(group, run);
}

export function setGroupExpanded(store, run, view, groupKey, expanded) {
  const bucket = getExpansionBucket(store, run, view);
  bucket.set(groupKey, Boolean(expanded));
}

export function setAllGroupsExpanded(store, run, view, groups, expanded) {
  const bucket = getExpansionBucket(store, run, view);
  for (const g of groups) {
    bucket.set(g.key, Boolean(expanded));
  }
}

/* ==========================================================================
   Duplicate Failure Clustering (Evidence View)
   Groups only when normalized (errorCode, failureCategory, environment, failureContext)
   all exist and match across >= 2 failed/blocked cases.
   ========================================================================== */

function normalizedClusterKey(item) {
  const k = statusKey(item.status);
  if (k !== 'failed' && k !== 'blocked') return null;
  const code = String(item.errorCode || '').trim().toUpperCase();
  const cat = String(item.failureCategory || '').trim().toLowerCase();
  const env = String(item.environment || '').trim().toLowerCase();
  const ctx = String(item.failureContext || '').trim().toLowerCase();
  if (!code || !cat || !env || !ctx) return null;
  return `${code}|${cat}|${env}|${ctx}`;
}

export function partitionEvidenceClusters(cases) {
  const keyCounts = new Map();
  for (const item of cases) {
    const key = normalizedClusterKey(item);
    if (key) keyCounts.set(key, (keyCounts.get(key) || 0) + 1);
  }

  const entries = [];
  const emittedClusters = new Map();

  for (const item of cases) {
    const key = normalizedClusterKey(item);
    if (key && keyCounts.get(key) >= 2) {
      let cluster = emittedClusters.get(key);
      if (!cluster) {
        cluster = {
          kind: 'cluster',
          key,
          reason: item.error || item.errorCode,
          errorCode: item.errorCode,
          status: item.status,
          cases: []
        };
        emittedClusters.set(key, cluster);
        entries.push(cluster);
      }
      cluster.cases.push(item);
    } else {
      entries.push({ kind: 'case', item });
    }
  }

  return entries;
}
