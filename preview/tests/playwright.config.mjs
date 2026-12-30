import { defineConfig } from "../../tests/ui/node_modules/@playwright/test/index.mjs";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const __dirname = path.dirname(fileURLToPath(import.meta.url));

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

const executablePath = findCachedChromium();
const baseURL = process.env.PREVIEW_BASE_URL || "http://127.0.0.1:47831/";

export default defineConfig({
  testDir: __dirname,
  testMatch: "*.spec.mjs",
  timeout: 35_000,
  expect: { timeout: 8_000 },
  fullyParallel: false,
  workers: 1,
  reporter: [["list"]],
  use: {
    baseURL,
    browserName: "chromium",
    headless: true,
    viewport: { width: 1360, height: 860 },
    launchOptions: executablePath ? { executablePath } : {}
  }
});
