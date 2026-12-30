export function statusPage(title: string, message: string, showRetry = false): string {
  const esc = (s: string) =>
    s.replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c] || c));

  const html = `<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<style>
  body {
    margin: 0; height: 100vh; display: grid; place-items: center;
    background: #fafafa; color: #18181b;
    font-family: 'Segoe UI', system-ui, sans-serif;
  }
  .card {
    max-width: 420px; padding: 28px; border-radius: 10px;
    border: 1px solid #e4e4e0; background: #fff; text-align: center;
  }
  h1 { margin: 0 0 8px; font-size: 16px; }
  p { margin: 0 0 18px; font-size: 13px; color: #5c5c63; line-height: 1.5; }
  .row { display: flex; gap: 8px; justify-content: center; }
  a {
    display: inline-block; padding: 7px 14px; border-radius: 6px;
    font-size: 12.5px; font-weight: 500; text-decoration: none;
    border: 1px solid #e4e4e0; color: #18181b; background: #fff;
  }
  a.primary { background: #18181b; color: #fff; border-color: #18181b; }
</style>
</head>
<body>
  <div class="card">
    <h1>${esc(title)}</h1>
    <p>${esc(message)}</p>
    ${showRetry ? '<div class="row"><a class="primary" href="casesnap://retry">Retry</a><a href="casesnap://quit">Quit</a></div>' : ''}
  </div>
</body>
</html>`;

  return `data:text/html;charset=utf-8,${encodeURIComponent(html)}`;
}
