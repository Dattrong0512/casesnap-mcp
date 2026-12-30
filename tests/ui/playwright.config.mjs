import { defineConfig } from "@playwright/test";
import fs from "node:fs";
import path from "node:path";

function findCachedChromium() {
  if (process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE_PATH) {
    return process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE_PATH;
  }
  const baseDir = process.env.LOCALAPPDATA
    ? path.join(process.env.LOCALAPPDATA, "ms-playwright")
    : path.join(process.env.HOME || "", ".cache", "ms-playwright");
  if (!fs.existsSync(baseDir)) return undefined;

  const entries = fs.readdirSync(baseDir)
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

export default defineConfig({
  testDir: ".",
  testMatch: "**/*.spec.mjs",
  timeout: 30_000,
  expect: { timeout: 7_000 },
  fullyParallel: true,
  reporter: [["list"]],
  use: {
    browserName: "chromium",
    headless: true,
    viewport: { width: 1360, height: 860 },
    launchOptions: executablePath ? { executablePath } : {}
  }
});
