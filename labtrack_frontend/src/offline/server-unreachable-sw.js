const outagePage = "__LABTRACK_UNREACHABLE_HTML__";

self.addEventListener("install", (event) => {
  event.waitUntil(self.skipWaiting());
});

self.addEventListener("activate", (event) => {
  event.waitUntil(self.clients.claim());
});

self.addEventListener("fetch", (event) => {
  const { request } = event;
  if (request.mode !== "navigate" || request.method !== "GET") return;

  const url = new URL(request.url);
  if (url.origin !== self.location.origin || /^\/api(?:\/|$)/i.test(url.pathname)) return;

  event.respondWith(loadDashboard(request));
});

async function loadDashboard(request) {
  try {
    const response = await fetch(request, {
      cache: "no-store",
      signal: AbortSignal.timeout(8000),
    });
    if (![502, 503, 504].includes(response.status)) return response;
  } catch {
    // The dashboard host is unreachable.
  }

  return new Response(outagePage, {
    status: 503,
    headers: {
      "Content-Type": "text/html; charset=utf-8",
      "Cache-Control": "no-store",
      "Content-Security-Policy": "default-src 'none'; img-src data:; style-src 'unsafe-inline'; script-src 'sha256-__MASTER_STATUS_SCRIPT_HASH__'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'",
    },
  });
}
