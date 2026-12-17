/* Shared helpers: API, toasts, confirmations, background scanner, PWA.
   ES2017 only (no ?. or ??) for older warehouse terminal browsers. */
(function () {
    'use strict';

    var app = window.Inv = {};

    /* ---------- API ---------- */

    var pending = 0;
    function setBusy(busy) {
        pending += busy ? 1 : -1;
        document.body.classList.toggle('busy', pending > 0);
    }

    app.api = function (method, url, data) {
        var options = { method: method, credentials: 'same-origin', headers: { 'Accept': 'application/json' } };
        if (data !== undefined) {
            options.headers['Content-Type'] = 'application/json';
            options.body = JSON.stringify(data);
        }
        setBusy(true);
        return fetch(url, options)
            .catch(function () {
                throw new Error('Brak połączenia z serwerem. Sprawdź Wi-Fi.');
            })
            .then(function (response) {
                if (response.status === 401) {
                    location.href = document.baseURI + 'Login?ReturnUrl=' + encodeURIComponent(location.pathname + location.search);
                    throw new Error('Sesja wygasła - zaloguj się ponownie.');
                }
                return response.text().then(function (text) {
                    var json = null;
                    try { json = text ? JSON.parse(text) : null; } catch (e) { }
                    if (!response.ok) {
                        var error = new Error(json && json.message ? json.message : 'Błąd serwera (' + response.status + ').');
                        error.status = response.status;
                        error.data = json;
                        throw error;
                    }
                    return json;
                });
            })
            .then(function (result) { setBusy(false); return result; },
                  function (error) { setBusy(false); throw error; });
    };

    /* ---------- Vibration feedback ---------- */

    function vibrate(pattern) { if (navigator.vibrate) { try { navigator.vibrate(pattern); } catch (e) { } } }

    app.signalOk = function () { vibrate(40); };
    app.signalSaved = function () { vibrate([30, 40, 30]); };
    app.signalError = function () { vibrate([120, 60, 120]); };

    /* ---------- Toast ---------- */

    var icons = {
        ok: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="m5 12.5 4.5 4.5L19 7.5"/></svg>',
        error: '<svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="12" cy="12" r="9"/><path d="M12 7.5v5.5M12 16.5h.01"/></svg>',
        info: ''
    };
    var toastTimer = null;
    app.toast = function (text, kind) {
        var el = document.getElementById('toast');
        if (!el) return;
        kind = kind || 'info';
        el.className = 'toast toast-' + kind;
        el.innerHTML = icons[kind] || '';
        el.appendChild(document.createTextNode(text));
        el.hidden = false;
        el.style.animation = 'none'; void el.offsetWidth; el.style.animation = '';
        clearTimeout(toastTimer);
        toastTimer = setTimeout(function () { el.hidden = true; }, kind === 'error' ? 4500 : 2200);
    };
    app.hideToast = function () {
        var el = document.getElementById('toast');
        if (el) el.hidden = true;
    };

    /* ---------- Confirmation dialog (Enter = yes, Esc = no) ---------- */

    app.confirm = function (options) {
        return new Promise(function (resolve) {
            var dialog = document.createElement('dialog');
            dialog.className = 'confirm-dialog' + (options.danger ? ' danger' : '');
            dialog.innerHTML =
                '<form method="dialog">' +
                '<h2></h2><p></p>' +
                '<div class="btn-row">' +
                '<button class="btn btn-secondary" value="no" type="submit"></button>' +
                '<button class="btn ' + (options.danger ? 'btn-danger' : 'btn-primary') + '" value="yes" type="submit"></button>' +
                '</div></form>';
            dialog.querySelector('h2').textContent = options.title || 'Potwierdź';
            dialog.querySelector('p').innerHTML = options.html || '';
            dialog.querySelector('[value=no]').textContent = options.no || 'Nie';
            dialog.querySelector('[value=yes]').textContent = options.yes || 'Tak';
            document.body.appendChild(dialog);

            var previous = document.activeElement;
            dialog.addEventListener('close', function () {
                var confirmed = dialog.returnValue === 'yes';
                dialog.remove();
                if (previous && previous.focus) previous.focus();
                resolve(confirmed);
            });
            if (dialog.showModal) {
                dialog.showModal();
                // For destructive actions default to "cancel" so a stray Enter does nothing
                dialog.querySelector(options.danger ? '[value=no]' : '[value=yes]').focus();
            } else {
                dialog.remove();
                resolve(window.confirm((options.title || '') + '\n' + dialog.querySelector('p').textContent));
            }
        });
    };

    app.escape = function (s) {
        return String(s == null ? '' : s).replace(/[&<>"']/g, function (c) {
            return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c];
        });
    };

    var numberFormat = new Intl.NumberFormat('pl-PL', { maximumFractionDigits: 4 });
    app.formatNumber = function (n) { return numberFormat.format(n); };

    /* ---------- Background scanner ----------
       The scanner acts as a keyboard (HID / DataWedge keystroke output): it types very fast and ends with Enter or Tab.
       It is told apart from a person by typing speed, so a code is captured whichever element has focus.
       If the scanner typed into a text field, the field's previous value is restored.
       options.scan(code): a scanned code; options.typed(text): a person started typing with no field focused. */

    var SCANNER_MAX_GAP_MS = 60;
    var SCANNER_PAUSE_MS = 120;
    var SCANNER_MIN_LENGTH = 3;
    var SCANNER_NO_SUFFIX_MIN_LENGTH = 8;

    app.scanner = function (options) {
        var s = { buffer: '', gaps: [], last: 0, target: null, targetValue: null, timer: null };

        function isTextField(el) {
            return el && (el.tagName === 'TEXTAREA' || (el.tagName === 'INPUT' && !/^(checkbox|radio|button|submit)$/i.test(el.type)));
        }
        function isFast() {
            for (var i = 0; i < s.gaps.length; i++) if (s.gaps[i] >= SCANNER_MAX_GAP_MS) return false;
            return s.gaps.length >= SCANNER_MIN_LENGTH - 1;
        }
        function restoreTarget() {
            if (s.target && s.targetValue !== null && s.target.value !== s.targetValue) {
                s.target.value = s.targetValue;
                s.target.dispatchEvent(new Event('input', { bubbles: true }));
            }
        }
        function reset() {
            clearTimeout(s.timer);
            s.buffer = ''; s.gaps = []; s.target = null; s.targetValue = null;
        }
        function onPause() {
            var code = s.buffer, target = s.target;
            if (code.length >= SCANNER_NO_SUFFIX_MIN_LENGTH && isFast()) {
                restoreTarget();
                reset();
                options.scan(code);
                return;
            }
            reset();
            if (!code || target) return;
            // A long run of digits outside any field is more likely a slow scanner than a person
            if (code.length >= SCANNER_NO_SUFFIX_MIN_LENGTH && /^\d+$/.test(code)) options.scan(code);
            else if (options.typed) options.typed(code);
        }

        document.addEventListener('keydown', function (e) {
            if (e.ctrlKey || e.altKey || e.metaKey) return;
            var now = Date.now();
            var gap = now - s.last;

            if (e.key === 'Enter' || e.key === 'Tab') {
                if (s.buffer.length >= SCANNER_MIN_LENGTH && isFast() && gap < 150) {
                    e.preventDefault();
                    e.stopImmediatePropagation();
                    var code = s.buffer;
                    restoreTarget();
                    reset();
                    s.last = now;
                    options.scan(code);
                    return;
                }
                if (s.target) reset();
                return;
            }

            if (!e.key || e.key.length !== 1) return;

            if (gap > SCANNER_PAUSE_MS || !s.buffer) {
                if (s.buffer) onPause();
                s.buffer = ''; s.gaps = [];
                var active = document.activeElement;
                s.target = isTextField(active) ? active : null;
                s.targetValue = s.target ? s.target.value : null;
            } else {
                s.gaps.push(gap);
            }
            s.buffer += e.key;
            s.last = now;
            clearTimeout(s.timer);
            s.timer = setTimeout(onPause, SCANNER_PAUSE_MS);
        }, true);
    };

    /* ---------- Arrow key navigation in lists ---------- */

    document.addEventListener('keydown', function (e) {
        if (e.key !== 'ArrowDown' && e.key !== 'ArrowUp') return;
        var list = e.target.closest ? e.target.closest('[data-arrow-nav]') : null;
        if (!list) return;
        var items = Array.prototype.slice.call(list.querySelectorAll('a, button'));
        var i = items.indexOf(e.target);
        if (i < 0) return;
        var next = items[i + (e.key === 'ArrowDown' ? 1 : -1)];
        if (next) { e.preventDefault(); next.focus(); }
    });

    /* ---------- PWA: service worker, install, full screen ---------- */

    if ('serviceWorker' in navigator) {
        window.addEventListener('load', function () {
            navigator.serviceWorker.register(document.baseURI + 'sw.js', { scope: document.baseURI })
                .catch(function (e) { console.warn('Service worker:', e); });
        });
    }

    var standalone = window.matchMedia('(display-mode: fullscreen), (display-mode: standalone)').matches || navigator.standalone === true;
    var deferredInstall = null;

    window.addEventListener('beforeinstallprompt', function (e) {
        e.preventDefault();
        deferredInstall = e;
        var button = document.getElementById('install');
        if (button) button.hidden = false;
    });
    window.addEventListener('appinstalled', function () {
        var button = document.getElementById('install');
        if (button) button.hidden = true;
        app.toast('Aplikacja zainstalowana', 'ok');
    });

    document.addEventListener('DOMContentLoaded', function () {
        var install = document.getElementById('install');
        if (install) install.addEventListener('click', function () {
            if (!deferredInstall) return;
            deferredInstall.prompt();
            deferredInstall.userChoice.then(function () { deferredInstall = null; install.hidden = true; });
        });

        var fullscreen = document.getElementById('fullscreen');
        var root = document.documentElement;
        if (fullscreen && !standalone && (root.requestFullscreen || root.webkitRequestFullscreen)) {
            fullscreen.hidden = false;
            fullscreen.addEventListener('click', function () {
                if (document.fullscreenElement || document.webkitFullscreenElement) {
                    (document.exitFullscreen || document.webkitExitFullscreen).call(document);
                } else {
                    (root.requestFullscreen || root.webkitRequestFullscreen).call(root);
                }
            });
        }

        // Focus the first reading on touch/keypad devices so arrows and Enter work as in the old app
        var first = document.querySelector('.reading-list a');
        if (first && !window.matchMedia('(pointer: fine)').matches) {
            first.focus({ preventScroll: true });
        }
    });
})();
