// The demo's language, decided before the app starts: the visitor's choice stored by the header switcher
// (localStorage "tuisyen-demo-lang"), else the browser's languages mapped like the real server does
// (any en -> en, any ms -> ms, zh -> zh-Hans unless Traditional: Hant / TW / HK / MO), else English.
// Program.cs reads it with tuisyenDemo.lang() and checks it again. The demo centre's own saved data is under a
// different key and is never touched here.
(function () {
  'use strict';
  var known = ['en', 'ms', 'zh-Hans'];

  function fromBrowser(list) {
    for (var i = 0; i < list.length; i++) {
      var parts = String(list[i] || '').toLowerCase().split('-');
      if (parts[0] === 'en') return 'en';
      if (parts[0] === 'ms') return 'ms';
      if (parts[0] === 'zh' && !parts.slice(1).some(function (p) { return ['hant', 'tw', 'hk', 'mo'].indexOf(p) >= 0; })) return 'zh-Hans';
    }
    return null;
  }

  var stored = null;
  try { stored = window.localStorage.getItem('tuisyen-demo-lang'); } catch (e) { stored = null; }
  var lang = known.indexOf(stored) >= 0 ? stored : (fromBrowser(navigator.languages || [navigator.language]) || 'en');
  document.documentElement.lang = lang;

  // The few words shown before the app has loaded.
  var boot = {
    'en': ['browser-only demo', 'Loading the demo centre\u2026 (about 3.3 MB, first visit only)', 'Something went wrong in the demo.', 'Reload', 'Dismiss'],
    'ms': ['demo dalam pelayar sahaja', 'Memuatkan pusat demo\u2026 (kira-kira 3.3 MB, lawatan pertama sahaja)', 'Ada masalah dalam demo ini.', 'Muat semula', 'Tutup'],
    'zh-Hans': ['仅在浏览器中运行的演示', '正在加载演示中心\u2026\u2026（约 3.3 MB，仅首次访问需要）', '演示出了点问题。', '重新加载', '关闭'],
  }[lang];
  function set(selector, text) { var el = document.querySelector(selector); if (el) el.textContent = text; }
  set('.booting .what', boot[0]);
  set('.booting .sub', boot[1]);
  set('#blazor-error-ui .what', boot[2]);
  set('#blazor-error-ui .reload', boot[3]);
  var dismiss = document.querySelector('#blazor-error-ui .dismiss');
  if (dismiss) dismiss.setAttribute('aria-label', boot[4]);

  window.tuisyenDemo = { lang: function () { return lang; } };
}());
