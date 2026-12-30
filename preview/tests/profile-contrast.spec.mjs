import { test, expect } from "../../tests/ui/node_modules/@playwright/test/index.mjs";

const URL = "http://127.0.0.1:47831/#profiles";

function parseRgb(cssColor) {
  const m = cssColor.match(
    /rgba?\(\s*([\d.]+)\s*,\s*([\d.]+)\s*,\s*([\d.]+)(?:\s*,\s*([\d.]+))?\s*\)/i
  );
  if (!m) throw new Error(`Unsupported computed color: ${cssColor}`);
  return [Number(m[1]), Number(m[2]), Number(m[3])];
}

function relativeLuminance([r, g, b]) {
  const [rs, gs, bs] = [r, g, b].map((c) => {
    const s = c / 255;
    return s <= 0.03928 ? s / 12.92 : ((s + 0.055) / 1.055) ** 2.4;
  });
  return 0.2126 * rs + 0.7152 * gs + 0.0722 * bs;
}

function contrastRatio(fg, bg) {
  const l1 = relativeLuminance(parseRgb(fg));
  const l2 = relativeLuminance(parseRgb(bg));
  const [hi, lo] = l1 >= l2 ? [l1, l2] : [l2, l1];
  return (hi + 0.05) / (lo + 0.05);
}

test("profile-login button text has >= 4.5 contrast in light and dark themes", async ({ page }) => {
  await page.goto(URL, { waitUntil: "domcontentloaded" });

  const loginBtn = page.getByTestId("profile-login");
  await expect(loginBtn).toBeVisible();

  for (const theme of ["light", "dark"]) {
    await page.evaluate((t) => {
      document.documentElement.setAttribute("data-theme", t);
    }, theme);

    const { fg, bg } = await loginBtn.evaluate((btn) => {
      const textEl = btn.querySelector("span") || btn;
      return {
        fg: getComputedStyle(textEl).color,
        bg: getComputedStyle(btn).backgroundColor,
      };
    });

    expect(
      contrastRatio(fg, bg),
      `${theme} theme profile-login contrast (${fg} on ${bg})`
    ).toBeGreaterThanOrEqual(4.5);
  }
});
