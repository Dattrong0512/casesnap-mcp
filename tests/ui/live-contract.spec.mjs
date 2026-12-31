import { test, expect } from "@playwright/test";
import { startFixtureServer } from "./fixture.mjs";

test.describe("CaseSnap React Production Shell Contract", () => {
  let srv;
  test.beforeEach(async () => {
    srv = await startFixtureServer();
  });
  test.afterEach(async () => {
    await srv.close();
  });

  test("renders minimal shell without preview chrome and loads real runs", async ({
    page,
  }) => {
    const errors = [];
    page.on("pageerror", (e) => errors.push(e.message));
    await page.goto(srv.baseUrl, { waitUntil: "domcontentloaded" });

    await expect(page.getByTestId("brand-logo")).toBeVisible();
    await expect(page.getByTestId("project")).toBeVisible();
    await expect(page.getByTestId("sidebar-toggle")).toBeVisible();
    await expect(page.getByTestId("settings")).toBeVisible();
    await expect(page.getByTestId("nav-pipeline")).toBeVisible();
    await expect(page.getByTestId("nav-evidence")).toBeVisible();
    await expect(
      page.locator(
        "#sidebar-search, #btn-new-run, #btn-preview-menu, #run-picker",
      ),
    ).toHaveCount(0);
    await expect(page.locator("#sidebar-runs")).toContainText("SHOP-101");
    await expect(page.getByTestId("group-browser")).toBeVisible();
    await expect(page.getByTestId("group-unit")).toBeVisible();
    expect(await page.evaluate(() => window.caseSnapLive === true)).toBe(true);
    expect(errors).toEqual([]);
  });

  test("desktop fits a short run, responds to height and respects manual folding", async ({
    page,
  }) => {
    const cases = srv.fixture.pipelines.R001.cases;
    for (let i = 2; i <= 5; i++) cases.push({ ...cases[2], caseId: "U0" + i });
    await page.setViewportSize({ width: 1360, height: 780 });
    await page.goto(srv.baseUrl);
    const unit = page.getByTestId("group-unit");
    await expect(unit).toHaveAttribute("aria-expanded", "true");
    await expect(page.getByTestId("case-U05")).toBeInViewport();
    await expect(page.getByTestId("env-url")).toHaveCSS("font-size", "14px");
    await page.setViewportSize({ width: 1360, height: 600 });
    await expect(unit).toHaveAttribute("aria-expanded", "false");
    await page.setViewportSize({ width: 1550, height: 920 });
    await expect(unit).toHaveAttribute("aria-expanded", "true");
    expect(
      await page
        .getByTestId("profiles-open")
        .evaluate((el) => parseFloat(getComputedStyle(el).fontSize)),
    ).toBeGreaterThanOrEqual(15);
    await unit.getByRole("button", { name: /Unit Tests/ }).click();
    await page.getByTestId("nav-evidence").click();
    await expect(page.getByTestId("evidence-all")).toHaveAttribute(
      "aria-pressed",
      "true",
    );
    await expect(page.getByTestId("case-U05")).toBeVisible();
    await expect(page.getByTestId("detail-case-id")).toHaveText("B01");
    await page.getByTestId("issues").click();
    await page.getByTestId("nav-pipeline").click();
    await expect(unit).toHaveAttribute("aria-expanded", "false");
    await page.getByTestId("nav-evidence").click();
    await expect(page.getByTestId("issues")).toHaveAttribute(
      "aria-pressed",
      "true",
    );
  });

  test("pipeline prioritizes failures and restores folded groups after filtering", async ({
    page,
  }) => {
    const cases = srv.fixture.pipelines.R001.cases;
    for (let i = 2; i <= 15; i++) cases.push({ ...cases[2], caseId: "U" + i });
    srv.fixture.pipelines.R001.cases.reverse();
    await page.goto(srv.baseUrl);
    await expect(page.getByTestId("run-progress")).toBeVisible();
    await expect(page.getByTestId("stage-rail")).toContainText("Ticket");
    await page
      .getByTestId("stage-rail")
      .getByText("Ticket", { exact: true })
      .click();
    await expect(
      page.getByText("SHOP-101 · 2 AC", { exact: false }),
    ).toBeVisible();
    await expect(page.getByTestId("group-unit")).toHaveAttribute(
      "aria-expanded",
      "false",
    );
    await expect(page.getByTestId("group-browser")).toHaveAttribute(
      "aria-expanded",
      "true",
    );
    await expect(
      page.locator('[data-testid="case-B01"],[data-testid="case-B02"]').first(),
    ).toHaveAttribute("data-testid", "case-B01");
    await expect(page.getByRole("checkbox")).toHaveCount(0);
    await page.getByTestId("filter-failed").click();
    await expect(page.getByTestId("case-B02")).not.toBeVisible();
    await page.getByTestId("filter-all").click();
    await page.getByRole("searchbox").fill("clamps");
    await expect(page.getByTestId("case-U01")).toBeVisible();
    await page.getByRole("searchbox").clear();
    await expect(page.getByTestId("group-unit")).toHaveAttribute(
      "aria-expanded",
      "false",
    );
    await page
      .getByTestId("group-browser")
      .getByRole("button", { name: /Playwright Tests/ })
      .click();
    await page.getByTestId("nav-evidence").click();
    await expect(page.getByTestId("issues")).toHaveAttribute(
      "aria-pressed",
      "true",
    );
    await expect(
      page.getByTestId("case-B01").getByRole("checkbox"),
    ).toBeVisible();
    await page.getByTestId("nav-pipeline").click();
    await expect(page.getByTestId("group-browser")).toHaveAttribute(
      "aria-expanded",
      "false",
    );
  });

  test("a partial selection exports selected cases without offering run-wide deletion", async ({
    page,
  }) => {
    srv.fixture.pipelines.R001.cases[1].attempts[0].artifacts.push({
      artifactId: "art-shot-2",
      kind: "screenshot",
    });
    await page.goto(srv.baseUrl);
    await page.getByTestId("nav-evidence").click();
    await page.getByTestId("case-B01").getByRole("checkbox").check();
    await expect(page.getByTestId("btn-delete-evidence")).toHaveCount(0);
    await page.getByTestId("btn-export-open").click();
    await expect(
      page.getByTestId("export-dialog").getByLabel("Scope"),
    ).toHaveValue("case");
  });

  test("desktop settings separate appearance from project preferences", async ({
    page,
  }) => {
    srv.fixture.pipelines.R001.targetUrl = "http://localhost:5173/auth";
    await page.goto(srv.baseUrl);
    await expect(page.getByTestId("env-url")).toHaveAttribute(
      "href",
      "http://localhost:5173/auth",
    );
    await page.getByTestId("settings").click();
    const dialog = page.getByTestId("dialog-settings");
    await expect(dialog.getByTestId("theme-system")).toBeVisible();
    await expect(dialog.getByTestId("coverage-preference")).not.toBeVisible();
    await dialog.getByText("Project", { exact: true }).click();
    await expect(dialog.getByTestId("coverage-preference")).toHaveValue(
      "isolated",
    );
    await expect(dialog).not.toContainText(/git ignore|profiles|preview/i);
    await page.keyboard.press("Escape");
    await expect(dialog).not.toBeVisible();
  });

  test("a deep link shows the selected ticket's actual verdict even when there is a newer run", async ({
    page,
  }) => {
    srv.fixture.runs.unshift({
      ...srv.fixture.runs[0],
      runId: "R003",
      verdict: "Passed",
      updatedAt: "2026-12-30T15:00:00Z",
    });
    await page.goto(srv.baseUrl + "/runs/SHOP-101/R001");
    await expect(page.getByTestId("case-B01")).toBeVisible();
    const ticket = page
      .getByRole("navigation", { name: "Tickets" })
      .getByRole("button");
    await expect(ticket).toHaveCount(1);
    await expect(ticket).toHaveAttribute("aria-current", "page");
    await expect(ticket).toContainText("Failed");
  });

  test("new tickets arrive in an empty workspace and Evidence selects the first relevant case", async ({
    page,
  }) => {
    srv.fixture.emptyMode = true;
    await page.addInitScript(() => {
      window.caseSnapDesktop = { isDesktop: true };
    });
    srv.fixture.pipelines.R001.cases[0].status = "Passed";
    srv.fixture.pipelines.R001.cases.reverse();
    await page.goto(srv.baseUrl);
    await expect(page.getByTestId("empty-state")).toBeVisible();
    await expect(page.getByTestId("brand-logo")).toHaveAttribute(
      "src",
      "/app-icon.png",
    );
    await expect(
      page.getByTestId("empty-state").locator("img"),
    ).toHaveAttribute("src", "/casesnap.png");
    await expect(page.getByTestId("empty-state")).toContainText(
      "Connect AI client",
    );
    srv.fixture.emptyMode = false;
    await expect(page.getByTestId("env-url")).toHaveAttribute(
      "href",
      "http://localhost:5173/checkout",
      { timeout: 8000 },
    );
    await page.getByTestId("nav-evidence").click();
    await expect(page.getByTestId("evidence-all")).toHaveAttribute(
      "aria-pressed",
      "true",
    );
    await expect(page.getByTestId("detail-case-id")).toHaveText("B01");
    await page.getByTestId("detail-close").click();
    await page.getByTestId("nav-pipeline").click();
    await page.getByTestId("nav-evidence").click();
    await expect(page.getByTestId("detail-case-id")).toHaveCount(0);
    await page.getByTestId("project").selectOption("billing-api");
    await expect(page.getByTestId("evidence-all")).toHaveAttribute(
      "aria-pressed",
      "true",
    );
    await expect(page.getByTestId("case-U10")).toBeVisible();
  });

  test("account profile CRUD beside target URL clears password field", async ({
    page,
  }) => {
    await page.goto(srv.baseUrl, { waitUntil: "domcontentloaded" });
    await expect(page.getByTestId("env-url")).toHaveAttribute(
      "href",
      "http://localhost:5173/checkout",
    );
    const accountBtn = page.getByTestId("profiles-open");
    await expect(accountBtn).toContainText("QA Admin");

    await accountBtn.click();
    await expect(page.getByTestId("live-profiles-dialog")).toBeVisible();
    await page.getByTestId("profile-new").click();
    await page.getByTestId("profile-name").fill("Customer Role");
    await page.getByTestId("profile-username").fill("cust@local.test");
    await page.getByTestId("profile-password").fill("s3cr3t");
    await page.getByTestId("profile-save").click();
    await expect(page.getByTestId("profile-password")).toHaveValue("");
    await expect(accountBtn).toContainText("Customer Role");
  });

  test("switching projects waits for the registered account URL and discards late results", async ({
    page,
  }) => {
    await page.goto(srv.baseUrl);
    await expect(page.getByTestId("profiles-open")).toContainText("QA Admin");
    const billing = srv.fixture.pipelines.R002;
    billing.targetUrl = "http://localhost:5174/billing";
    let release;
    const gate = new Promise((resolve) => {
      release = resolve;
    });
    const delayed = page.waitForRequest("**/api/runs/R002/pipeline");
    await page.route("**/api/runs/R002/pipeline", async (route) => {
      await gate;
      await route.fulfill({ json: billing });
    });
    try {
      await page.getByTestId("project").selectOption("billing-api");
      await delayed;
      expect(await page.getByTestId("profiles-open").count()).toBe(0);
      await page.getByTestId("project").selectOption("shop-web");
      await expect(page.getByTestId("profiles-open")).toContainText("QA Admin");
    } finally {
      release();
    }
    await page.waitForLoadState("networkidle");
    await expect(page.getByTestId("env-url")).toHaveAttribute(
      "href",
      "http://localhost:5173/checkout",
    );
  });

  test("Evidence view auto-opens B01 with media derived from artifactId and live replay controls", async ({
    page,
  }) => {
    await page.goto(srv.baseUrl, { waitUntil: "domcontentloaded" });
    await page.getByTestId("nav-evidence").click();
    await expect(page.getByTestId("evidence-screen")).toBeVisible();
    await expect(page.getByTestId("evidence-all")).toHaveAttribute(
      "aria-pressed",
      "true",
    );
    await expect(page.getByTestId("detail-case-id")).toHaveText("B01");
    await expect(page.getByTestId("detail-shot-open")).toBeVisible();

    await page.getByTestId("detail-close").click();
    await page.getByTestId("nav-pipeline").click();
    await page.getByTestId("reproduce").first().click();
    await expect(page.getByTestId("repro-live")).toBeVisible();
    await page.getByTestId("repro-pause").click();
    await expect(page.getByTestId("repro-resume")).toBeVisible();
    await page.getByTestId("repro-resume").click();
    await expect(page.getByTestId("repro-pause")).toBeVisible();
    await page.getByTestId("repro-stop").click();
    await expect(page.getByTestId("repro-live")).toHaveCount(0);
    expect(srv.fixture.replayActions).toEqual([
      "start",
      "pause",
      "resume",
      "stop",
    ]);
  });

  test("coverage diff tooltip dismisses on first Escape and panel closes on second", async ({
    page,
  }) => {
    await page.goto(srv.baseUrl, { waitUntil: "domcontentloaded" });
    await page.getByTestId("coverage").click();
    await expect(page.getByTestId("coverage-panel")).toBeVisible();
    await page
      .locator('[data-testid="cov-line"][data-covered="true"]')
      .first()
      .hover();
    await expect(page.getByTestId("cov-tooltip")).toBeVisible();
    await page.keyboard.press("Escape");
    await expect(page.getByTestId("cov-tooltip")).toHaveCount(0);
    await expect(page.getByTestId("coverage-panel")).toBeVisible();
    await page.keyboard.press("Escape");
    await expect(page.getByTestId("coverage-panel")).toHaveCount(0);
  });

  test("export report, selection-aware evidence deletion, deep link, theme, mobile, empty, and 401", async ({
    page,
  }) => {
    await page.goto(srv.baseUrl, { waitUntil: "domcontentloaded" });
    await page.getByTestId("nav-evidence").click();
    await page.getByTestId("btn-export-open").click();
    await expect(page.getByTestId("export-dialog")).toBeVisible();
    await page.getByTestId("btn-export-submit").click();
    await expect(page.getByTestId("export-dialog")).toHaveCount(0);
    expect(srv.fixture.exportRequests.length).toBe(1);
    expect(srv.fixture.exportRequests[0].header).toBe("1");

    await expect(page.getByTestId("btn-delete-evidence")).toHaveCount(0);
    await page.getByTestId("case-B01").getByRole("checkbox").check();
    await page.getByTestId("btn-delete-evidence").click();
    await expect(page.getByTestId("confirm-dialog")).toBeVisible();
    await page.getByTestId("confirm-accept").click();
    await expect(page.getByTestId("evidence-incomplete-banner")).toBeVisible();
    expect(srv.fixture.deleteRequests.map((d) => d.confirm)).toEqual([
      false,
      true,
    ]);

    await page.goto(`${srv.baseUrl}/runs/SHOP-101/R001/evidence?case=B02`, {
      waitUntil: "domcontentloaded",
    });
    await expect(page.getByTestId("detail-case-id")).toHaveText("B02");

    await page.getByTestId("nav-pipeline").click();
    await page.getByTestId("expand-all").click();
    await expect(page.getByTestId("group-unit")).toHaveAttribute(
      "aria-expanded",
      "true",
    );
    await page.getByTestId("collapse-all").click();
    await expect(page.getByTestId("group-browser")).toHaveAttribute(
      "aria-expanded",
      "false",
    );

    const before = await page.locator("html").getAttribute("data-theme");
    await page.getByTestId("settings").click();
    await page
      .getByTestId(before === "dark" ? "theme-light" : "theme-dark")
      .click();
    expect(await page.locator("html").getAttribute("data-theme")).not.toBe(
      before,
    );
    await page.keyboard.press("Escape");

    await page.setViewportSize({ width: 390, height: 844 });
    expect(
      await page.evaluate(
        () => document.documentElement.scrollWidth > window.innerWidth + 1,
      ),
    ).toBe(false);

    srv.fixture.emptyMode = true;
    await page.goto(srv.baseUrl, { waitUntil: "domcontentloaded" });
    await expect(page.getByTestId("empty-state")).toBeVisible();

    srv.fixture.emptyMode = false;
    srv.fixture.unauthorizedMode = true;
    await page.goto(srv.baseUrl, { waitUntil: "domcontentloaded" });
    await expect(page.getByTestId("pairing-banner")).toBeVisible();
  });
});
