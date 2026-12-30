import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { runAuth123Acceptance, resolveDefaultExePath } from '../../scripts/accept-auth123.mjs';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const repoRoot = path.resolve(__dirname, '../..');

test('AUTH-123 end-to-end black-box MCP stdio acceptance across buggy and fixed revisions', async () => {
  const exePath = process.env.CASESNAP_EXE
    ? path.resolve(process.env.CASESNAP_EXE)
    : resolveDefaultExePath(repoRoot);

  assert.ok(
    exePath && fs.existsSync(exePath),
    `CaseSnap executable not found. Set CASESNAP_EXE to an absolute path. Checked: ${exePath}`
  );

  const report = await runAuth123Acceptance({
    exePath,
    keepTempData: true,
  });

  assert.equal(report.tools.length, 12);
  assert.ok(report.tools.includes('update_coverage'));

  // Run 1: buggy revision (7/7 complete, 6 pass, 1 fail E03, 2/3 AC passed)
  assert.equal(report.run1.pipeline.status, 'Completed');
  assert.equal(report.run1.pipeline.verdict, 'Failed');
  assert.equal(report.run1.pipeline.progress.totalCases, 7);
  assert.equal(report.run1.pipeline.progress.completedCases, 7);
  assert.equal(report.run1.pipeline.progress.passedCases, 6);
  assert.equal(report.run1.pipeline.progress.failedCases, 1);
  assert.equal(report.run1.pipeline.progress.acTotal, 3);
  assert.equal(report.run1.pipeline.progress.acPassed, 2);
  assert.ok(report.run1.evidence.e03HasScreenshot, 'Run 1 E03 must have screenshot');
  assert.ok(report.run1.evidence.e03HasTrace, 'Run 1 E03 must have trace');
  assert.ok(report.run1.evidence.e03HasVideo, 'Run 1 E03 must have video');

  // Run 2: fixed revision (7/7 complete, 7 pass, 0 fail, 3/3 AC passed)
  assert.equal(report.run2.pipeline.status, 'Completed');
  assert.equal(report.run2.pipeline.verdict, 'Passed');
  assert.equal(report.run2.pipeline.progress.totalCases, 7);
  assert.equal(report.run2.pipeline.progress.completedCases, 7);
  assert.equal(report.run2.pipeline.progress.passedCases, 7);
  assert.equal(report.run2.pipeline.progress.failedCases, 0);
  assert.equal(report.run2.pipeline.progress.acTotal, 3);
  assert.equal(report.run2.pipeline.progress.acPassed, 3);
  assert.ok(report.run2.evidence.allBrowserHaveScreenshot, 'Run 2 browser cases must all have screenshots');
  assert.ok(report.run2.evidence.allUnitHaveLog, 'Run 2 unit cases must all have logs');

  // Run 1 preserved after Run 2
  assert.equal(report.preservation.run1Verdict, 'Failed');
  assert.equal(report.preservation.run1E03ArtifactsIntact, true);

  // Offline HTML & ZIP exports exist and validated
  for (const run of ['run1', 'run2']) {
    const ex = report.exports[run];
    assert.ok(fs.existsSync(ex.htmlPath), `${run} HTML export must exist on disk`);
    assert.ok(fs.existsSync(ex.zipPath), `${run} ZIP export must exist on disk`);
    assert.equal(ex.zipValid, true);
  }

  // Temp data directory preserved for manual UI inspection & host stopped cleanly
  assert.ok(fs.existsSync(report.dataDir), 'Isolated data directory must be kept for manual UI inspection');
  assert.equal(report.stopExitCode, 0, 'CaseSnap host must stop cleanly via `<exe> stop`');
});
