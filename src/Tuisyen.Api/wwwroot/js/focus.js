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

// The page's interactive circuit is up: its buttons work now. Browser tests wait for this.
window.tuisyenInteractive = () => {
  document.body.dataset.interactive = location.pathname;
};
