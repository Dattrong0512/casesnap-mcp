import { test, expect } from "@playwright/test";
import { startFixtureServer } from "./fixture.mjs";

let srv;
test.beforeEach(async () => { srv = await startFixtureServer(); });
test.afterEach(async () => { await srv.close(); });

test("configure a project before its first run and switch between URL-scoped accounts", async ({ page }) => {
  const id = name => page.getByTestId(name);
  const urls = ["https://portal.test", "https://admin.test"];
  const projects = { activeProjectId: null, projects: [] };
  srv.fixture.emptyMode = true;
  await page.route("**/api/projects**", async route => {
    const req = route.request();
    if (req.method() === "POST") {
      const { projectId, url, activeUrl, urls } = req.postDataJSON();
      projects.activeProjectId = projectId;
      if (urls) projects.projects = [{ projectId, urls, activeUrl }];
      else projects.projects[0].activeUrl = url;
    }
    await route.fulfill({ json: projects });
  });
  const accounts = new Map();
  await page.route("**/api/profiles**", async route => {
    const req = route.request();
    const data = req.method() === "POST" ? req.postDataJSON() : Object.fromEntries(new URL(req.url()).searchParams);
    expect(data.projectId).toBe("checkout");
    const key = data.url.replace(/\/$/, "");
    const saved = accounts.get(key) || { profiles: [] };
    if (data.name) {
      saved.activeId = String(saved.profiles.length + 1);
      saved.profiles.push({ id: saved.activeId, name: data.name, role: data.role, username: data.username, note: data.note, hasPassword: !!data.password });
      accounts.set(key, saved);
    } else if (data.id) saved.activeId = data.id;
    await route.fulfill({ json: saved });
  });

  await page.goto(srv.baseUrl);
  await page.getByRole("button", { name: "New project" }).click({ timeout: 3000 });
  await page.getByLabel("Project name").fill("checkout");
  await page.getByLabel("Project URL 1").fill(urls[0]);
  await page.getByRole("button", { name: "Add URL" }).click();
  await page.getByLabel("Project URL 2").fill(urls[1]);
  await page.getByRole("button", { name: "Create project" }).click();
  await expect(id("project")).toHaveValue("checkout");
  await expect(id("empty-state")).toContainText("checkout");
  await id("profiles-open").click();
  for (const role of ["Admin", "Reader"]) {
    await id("profile-new").click();
    await id("profile-name").fill("Portal " + role);
    await id("profile-role").fill(role);
    await id("profile-username").fill(role.toLowerCase());
    await id("profile-password").fill("local-test");
    await id("profile-note").fill("Use " + role);
    await id("profile-save").click();
    await expect(id("profiles-open")).toContainText("Portal " + role);
  }
  await id("profile-account").selectOption("1");
  await expect(id("profile-note")).toHaveValue("Use Admin");
  await id("profile-url").selectOption({ label: urls[1] });
  await expect(id("profile-username")).toHaveValue("");
  await expect(id("profile-note")).toHaveValue("");
  await expect(id("profile-password")).toHaveValue("");
  await page.keyboard.press("Escape");
  await expect(id("env-url")).toHaveAttribute("href", urls[1] + "/");
  await page.reload();
  await expect(id("profiles-open")).toContainText("Choose account");
  await id("profiles-open").click();
  await id("profile-url").selectOption({ label: urls[0] });
  await expect(id("profile-name")).toHaveValue("Portal Admin");
});
test("inspect a filtered result, navigate between visible tests and export that selection", async ({ page }) => {
  const id = name => page.getByTestId(name);
  const cases = srv.fixture.pipelines.R001.cases;
  cases.push({ ...cases[2], caseId: "U02", status: "Blocked", title: "Check empty input",
    attempts: [{ summary: "No fixture", expected: "Empty", actual: "Unverified", diagnostics: ["Fixture missing"] }] });
  await page.goto(srv.baseUrl);
  await id("case-U02").click();
  await expect(page.getByRole("table")).toContainText("Unverified");
  await page.getByRole("button", { name: "Next test" }).click();
  await expect(id("detail-case-id")).toHaveText("U01");
  await id("filter-blocked").click();
  await expect(id("detail-case-id")).toHaveText("U02");
  await expect(page.getByRole("button", { name: "Next test" })).toBeDisabled();
  await id("nav-evidence").click();
  await id("issues").click();
  await page.getByLabel("Select visible tests").check();
  await expect(id("btn-export-open")).toHaveText("Export (2)");
  await id("btn-export-open").click();
  await id("btn-export-submit").click();
  await expect(id("export-dialog")).toHaveCount(0);
  expect(srv.fixture.exportRequests[0].body.caseIds).toEqual(["B01", "U02"]);
  await page.getByRole("button", { name: "Clear" }).click();
  await page.getByRole("searchbox").fill("No fixture");
  await expect(id("detail-case-id")).toHaveText("U02");
  await page.getByRole("tab", { name: "Test output" }).click();
  await expect(id("detail-panel")).toContainText("Fixture missing");
});

test("media and replay tabs show separate captures and handle unavailable evidence", async ({ page }) => {
  const id = name => page.getByTestId(name);
  srv.fixture.replayState.history.push({ id: "r1", status: "Passed", summary: "Redirect worked",
    artifacts: [{ artifactId: "replay-shot", kind: "screenshot", fileName: "rerun.png" }] });
  await page.goto(srv.baseUrl);
  await id("nav-evidence").click();
  await id("with-media").click();
  await expect(id("case-U01")).toHaveCount(0);
  await page.getByRole("tab", { name: /Media/ }).click();
  await expect(id("detail-shot-open").locator("img")).toHaveAttribute("src", /art-shot-1/);
  await id("detail-shot-open").click();
  await expect(page.getByRole("dialog", { name: "Screenshot viewer" })).toBeVisible();
  await page.keyboard.press("Escape");
  await page.getByRole("button", { name: "Video", exact: true }).click();
  await expect(page.getByText(/cannot be decoded/)).toBeVisible();
  await expect(page.getByRole("link", { name: "Trace" })).toHaveAttribute("href", /art-trace-1/);
  await page.getByRole("tab", { name: /History/ }).click();
  await expect(id("detail-panel")).toContainText("Redirect worked");
  await page.getByRole("button", { name: "Replay #1 media" }).click();
  await expect(id("detail-shot-open").locator("img")).toHaveAttribute("src", /replay-shot/);
  await expect(id("detail-case-status")).toHaveText("Failed");
  await page.getByRole("button", { name: "Original run" }).click();
  await expect(id("detail-shot-open").locator("img")).toHaveAttribute("src", /art-shot-1/);
});
