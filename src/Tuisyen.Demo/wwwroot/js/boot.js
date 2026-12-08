// Starts the demo, and gets past the short window right after a deploy when Cloudflare's edge nodes do not all serve
// the new version yet. index.html (new) then names _framework/dotnet.<new fingerprint>.js, but the request for it can
// reach a node that still has the old version, where that file does not exist: the single-page fallback answers with
// the OLD index.html (200, text/html), and the browser's integrity check blocks it ("Failed to start platform").
// Seen on 2026-12-09: the blocked "dotnet.js" hashed exactly to the previous version's index.html.
// A reload a moment later loads one consistent version, so: reload once, then show the normal error bar.
// The last retry time is kept per tab (sessionStorage) so a lasting problem never becomes a reload loop.
(function () {
  'use strict';
  var key = 'tuisyen-demo-boot-retry';
  var retryWindowMs = 60000; // at most one automatic reload per tab per minute
  var reloadDelayMs = 1500;

  function now() { return Date.now(); }
  function lastRetry() {
    try { return Number(window.sessionStorage.getItem(key)) || 0; } catch (e) { return now(); } // no storage: never retry
  }
  function remember(value) {
    try {
      if (value === null) window.sessionStorage.removeItem(key); else window.sessionStorage.setItem(key, String(value));
    } catch (e) { /* storage off: nothing to remember */ }
  }
  function showError() {
    var bar = document.getElementById('blazor-error-ui');
    if (bar) bar.style.display = 'block';
  }

  function failed(error) {
    if (now() - lastRetry() > retryWindowMs) {
      remember(now());
      window.setTimeout(function () { window.location.reload(); }, reloadDelayMs);
      return;
    }
    showError();
    if (window.console) window.console.error('tuisyen demo could not start', error);
  }

  // Blazor.start() runs its start-up in an async Promise executor: when the runtime fails to load, the error comes out
  // as an unhandled rejection ("Failed to start platform. ...") and the returned promise never settles. Listen for it.
  var settled = false;
  function onceFailed(error) { if (!settled) { settled = true; failed(error); } }
  window.addEventListener('unhandledrejection', function (event) {
    var reason = event.reason;
    var message = reason && reason.message ? String(reason.message) : String(reason);
    if (message.indexOf('Failed to start platform') !== 0) return;
    event.preventDefault(); // handled here: retried, or logged below with the error bar
    onceFailed(reason);
  });

  var started;
  try { started = window.Blazor.start(); } catch (e) { onceFailed(e); return; }
  Promise.resolve(started).then(function () { if (!settled) { settled = true; remember(null); } }, onceFailed);
}());
