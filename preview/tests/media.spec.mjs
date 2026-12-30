import { test, expect } from "../../tests/ui/node_modules/@playwright/test/index.mjs";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const mediaDir = fileURLToPath(new URL("../media", import.meta.url));
const MEDIA_ORIGIN = "http://casesnap-media.local";

const SCREENSHOTS = ["login.png", "locked.png", "dashboard.png"];
const VIDEO_FILE = "replay.webm";
const EXPECTED_WIDTH = 960;
const EXPECTED_HEIGHT = 540;

const PNG_MAGIC = Buffer.from([0x89, 0x50, 0x4e, 0x47]);
const WEBM_MAGIC = Buffer.from([0x1a, 0x45, 0xdf, 0xa3]);

async function mountMediaRoutes(page, files) {
  await page.route(`${MEDIA_ORIGIN}/**`, async (route) => {
    const url = new URL(route.request().url());
    const name = url.pathname.replace(/^\/+/, "");

    if (name === "index.html") {
      await route.fulfill({
        status: 200,
        contentType: "text/html; charset=utf-8",
        body: files.html
      });
      return;
    }

    const filePath = path.join(mediaDir, name);
    if (!fs.existsSync(filePath)) {
      await route.fulfill({ status: 404, body: "Not found" });
      return;
    }

    const body = fs.readFileSync(filePath);
    const contentType = name.endsWith(".webm") ? "video/webm" : "image/png";
    const range = route.request().headers()["range"];

    if (range) {
      const match = /^bytes=(\d+)-(\d*)$/.exec(range);
      if (match) {
        const start = Number(match[1]);
        const end = match[2] ? Math.min(Number(match[2]), body.length - 1) : body.length - 1;
        const chunk = body.subarray(start, end + 1);
        await route.fulfill({
          status: 206,
          contentType,
          headers: {
            "Accept-Ranges": "bytes",
            "Content-Range": `bytes ${start}-${end}/${body.length}`,
            "Content-Length": String(chunk.length)
          },
          body: chunk
        });
        return;
      }
    }

    await route.fulfill({
      status: 200,
      contentType,
      headers: {
        "Accept-Ranges": "bytes",
        "Content-Length": String(body.length)
      },
      body
    });
  });
}

test.describe("Preview media assets", () => {
  test("login, locked, and dashboard PNGs exist and decode at 960x540", async ({ page }) => {
    for (const file of SCREENSHOTS) {
      const filePath = path.join(mediaDir, file);
      expect(fs.existsSync(filePath), `Missing ${file}`).toBe(true);
      const data = fs.readFileSync(filePath);
      expect(data.length, `${file} should be non-empty`).toBeGreaterThan(1024);
      expect(data.subarray(0, 4).equals(PNG_MAGIC), `${file} should be a valid PNG`).toBe(true);
    }

    const imgs = SCREENSHOTS.map((f) => `<img data-file="${f}" src="/${f}">`).join("");
    await mountMediaRoutes(page, { html: `<!doctype html><html><body>${imgs}</body></html>` });
    await page.goto(`${MEDIA_ORIGIN}/index.html`, { waitUntil: "load" });

    const dimensions = await page.evaluate(async () => {
      const list = Array.from(document.querySelectorAll("img"));
      await Promise.all(list.map((img) => img.decode()));
      return list.map((img) => ({
        file: img.dataset.file,
        complete: img.complete,
        width: img.naturalWidth,
        height: img.naturalHeight
      }));
    });

    for (const info of dimensions) {
      expect(info.complete, `${info.file} failed to load`).toBe(true);
      expect(info.width, `${info.file} width`).toBe(EXPECTED_WIDTH);
      expect(info.height, `${info.file} height`).toBe(EXPECTED_HEIGHT);
    }
  });

  test("replay.webm exists and decodes video metadata at 960x540", async ({ page }) => {
    const filePath = path.join(mediaDir, VIDEO_FILE);
    expect(fs.existsSync(filePath), `Missing ${VIDEO_FILE}`).toBe(true);
    const data = fs.readFileSync(filePath);
    expect(data.length, `${VIDEO_FILE} should be non-empty`).toBeGreaterThan(1024);
    expect(data.subarray(0, 4).equals(WEBM_MAGIC), `${VIDEO_FILE} should be a valid WebM`).toBe(true);

    await mountMediaRoutes(page, {
      html: `<!doctype html><html><body><video id="replay" src="/${VIDEO_FILE}" preload="metadata" muted></video></body></html>`
    });
    await page.goto(`${MEDIA_ORIGIN}/index.html`, { waitUntil: "domcontentloaded" });

    const meta = await page.evaluate(
      () =>
        new Promise((resolve) => {
          const video = document.getElementById("replay");
          const finish = () =>
            resolve({
              error: video.error ? video.error.message || String(video.error.code) : null,
              readyState: video.readyState,
              width: video.videoWidth,
              height: video.videoHeight,
              duration: video.duration
            });
          if (video.readyState >= 1) return finish();
          video.addEventListener("loadedmetadata", finish, { once: true });
          video.addEventListener("error", finish, { once: true });
        })
    );

    expect(meta.error).toBeNull();
    expect(meta.readyState).toBeGreaterThanOrEqual(1);
    expect(meta.width).toBe(EXPECTED_WIDTH);
    expect(meta.height).toBe(EXPECTED_HEIGHT);
    expect(meta.duration === Infinity || meta.duration > 0.5).toBe(true);
  });
});
