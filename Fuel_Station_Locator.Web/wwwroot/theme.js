// Runs in <head>, before app.js. A separate file because the Content-Security-Policy blocks inline scripts.
(function () {
    var pref = 'auto';
    try { pref = localStorage.getItem('theme') || 'auto'; } catch (e) { }
    var dark = pref === 'dark' || (pref === 'auto' && window.matchMedia('(prefers-color-scheme: dark)').matches);
    document.documentElement.setAttribute('data-bs-theme', dark ? 'dark' : 'light');
})();
