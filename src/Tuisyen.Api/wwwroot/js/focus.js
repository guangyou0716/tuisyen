// Used by FocusingComponent (interactive pages that change in place).

// Puts the keyboard focus on an element by id. Blazor Server runs a component's after-render step when the
// browser has acknowledged a render, so under load the request can arrive one render early, before the element
// (e.g. the result notice) is on the page: then wait for it to appear, for a few seconds at most. A newer
// request replaces a waiting one.
let waiting = null;
window.tuisyenFocus = id => {
  waiting?.disconnect();
  waiting = null;
  const now = document.getElementById(id);
  if (now) {
    now.focus();
    return;
  }
  const observer = new MutationObserver(() => {
    const el = document.getElementById(id);
    if (el) {
      observer.disconnect();
      waiting = null;
      el.focus();
    }
  });
  observer.observe(document.body, { childList: true, subtree: true, attributes: true, attributeFilter: ['id'] });
  waiting = observer;
  setTimeout(() => { if (waiting === observer) { observer.disconnect(); waiting = null; } }, 3000);
};

// The page's interactive circuit is up: its buttons work now. Browser tests wait for this mark before they click or
// run axe. The live page starts again from scratch after the prerendered one, so its first render can be the
// Loading line (data-loading: no h1, no form yet) while it reads the database again; then the mark waits until that
// line is gone. Watching the page itself, not the component's fields, because the component's state can already be
// loaded a moment before the browser shows it.
let loadingWatch = null;
window.tuisyenInteractive = () => {
  loadingWatch?.disconnect();
  loadingWatch = null;
  const path = location.pathname;
  const mark = () => { document.body.dataset.interactive = path; };
  if (!document.querySelector('[data-loading]')) {
    mark();
    return;
  }
  const observer = new MutationObserver(() => {
    if (location.pathname !== path) {
      observer.disconnect(); // left the page before it loaded; the next page marks itself
    } else if (!document.querySelector('[data-loading]')) {
      observer.disconnect();
      mark();
    } else {
      return;
    }
    if (loadingWatch === observer) loadingWatch = null;
  });
  observer.observe(document.body, { childList: true, subtree: true });
  loadingWatch = observer;
};
