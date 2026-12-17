/* Reading screen: background EAN scan -> quantity -> save in XL. Sheet product picker and item preview with delete. */
(function () {
    'use strict';

    var Inv = window.Inv;
    var $ = function (id) { return document.getElementById(id); };

    var main = $('reading');
    var readingId = main.getAttribute('data-reading');
    var warehouse = main.getAttribute('data-warehouse');
    var backUrl = main.getAttribute('data-back');
    var apiBase = 'api/readings/' + readingId;

    var stepScan = $('step-scan'), stepQty = $('step-qty');
    var eanField = $('ean'), qtyField = $('qty');
    var formEan = $('form-ean'), toggleManual = $('toggle-manual');
    var panelProducts = $('panel-products'), panelPreview = $('panel-preview');

    var product = null;
    var items = [];
    var sheetProducts = null;
    var saving = false;
    var searching = false;
    var highlightedItemId = null;

    /* ---------- Manual code entry (hidden by default; the scanner works in the background) ---------- */

    function showManual(visible, focus) {
        formEan.hidden = !visible;
        toggleManual.setAttribute('aria-expanded', visible ? 'true' : 'false');
        $('toggle-manual-text').textContent = visible ? 'Schowaj wpisywanie kodu' : 'Wpisz kod ręcznie';
        try { localStorage.setItem('inw.manual', visible ? '1' : '0'); } catch (e) { }
        if (visible && focus) eanField.focus();
        if (!visible) { eanField.value = ''; if (document.activeElement === eanField) eanField.blur(); }
    }
    var manualSaved = null;
    try { manualSaved = localStorage.getItem('inw.manual'); } catch (e) { }
    showManual(manualSaved === '1', false);
    toggleManual.addEventListener('click', function () { showManual(formEan.hidden, true); });

    function updateScanStatus() {
        var scan = $('scan');
        var focused = document.hasFocus();
        scan.classList.toggle('scan-searching', searching);
        scan.classList.toggle('scan-inactive', !focused && !searching);
        $('scan-status').textContent = searching ? 'Szukanie towaru…'
            : focused ? 'Skaner jest gotowy'
            : 'Dotknij ekranu, aby skanować';
    }
    window.addEventListener('focus', updateScanStatus);
    window.addEventListener('blur', updateScanStatus);

    function focusStep() {
        if (!stepQty.hidden) qtyField.focus();
        else if (!formEan.hidden) eanField.focus();
        else if (document.activeElement && document.activeElement !== document.body && document.activeElement.blur) document.activeElement.blur();
    }

    /* ---------- Steps ---------- */

    function reset() {
        product = null;
        stepQty.hidden = true;
        stepScan.hidden = false;
        eanField.value = '';
        qtyField.value = '';
        focusStep();
    }

    function showError(message, element) {
        Inv.signalError();
        Inv.toast(message, 'error');
        var el = element || (stepQty.hidden ? stepScan : stepQty);
        el.classList.remove('shake'); void el.offsetWidth; el.classList.add('shake');
    }

    function showProduct(p) {
        product = p;
        $('product-code').textContent = p.code;
        $('product-name').textContent = p.name;
        $('product-unit').textContent = p.unit;
        var note = $('product-package');
        if (p.codeUnit) {
            note.innerHTML = 'Zeskanowano kod jednostki <strong>' + Inv.escape(p.codeUnit) + '</strong>' +
                (p.conversionFactor ? ' (1 ' + Inv.escape(p.codeUnit) + ' = ' + Inv.escape(Inv.formatNumber(p.conversionFactor)) + ' ' + Inv.escape(p.unit) + ')' : '') +
                '. Podaj ilość w <strong>' + Inv.escape(p.unit) + '</strong>.';
            note.hidden = false;
        } else {
            note.hidden = true;
        }
        stepScan.hidden = true;
        stepQty.hidden = false;
        qtyField.value = '';
        qtyField.focus();
        Inv.signalOk();
    }

    function findProduct(query) {
        Inv.hideToast();
        searching = true;
        updateScanStatus();
        return Inv.api('GET', apiBase + '/product?warehouse=' + encodeURIComponent(warehouse) + '&' + query)
            .then(function (p) {
                searching = false;
                updateScanStatus();
                showProduct(p);
            })
            .catch(function (e) {
                searching = false;
                updateScanStatus();
                stepQty.hidden = true;
                stepScan.hidden = false;
                showError(e.message, stepScan);
                if (!formEan.hidden) eanField.select();
            });
    }

    /* ---------- Scanner ---------- */

    function onScan(code) {
        if (document.querySelector('dialog[open]')) { Inv.signalError(); return; }
        if (searching || saving) { Inv.signalError(); Inv.toast('Chwila - trwa poprzednia operacja.', 'error'); return; }
        if (!panelProducts.hidden || !panelPreview.hidden) closePanels();
        // With an empty quantity the operator simply moves on to another product
        if (!stepQty.hidden && product && qtyField.value.trim()) {
            showError('Najpierw zapisz albo anuluj ' + product.code + '.');
            qtyField.focus();
            return;
        }
        if (!formEan.hidden) eanField.value = code;
        findProduct('ean=' + encodeURIComponent(code));
    }

    function onTyped(text) {
        if (document.querySelector('dialog[open]') || !panelProducts.hidden || !panelPreview.hidden) return;
        if (!stepQty.hidden) {
            qtyField.value = text;
            qtyField.focus();
        } else {
            showManual(true, true);
            eanField.value = text;
        }
    }

    Inv.scanner({ scan: onScan, typed: onTyped });

    formEan.addEventListener('submit', function (e) {
        e.preventDefault();
        var ean = eanField.value.trim();
        if (!ean) { eanField.focus(); return; }
        if (searching) return;
        findProduct('ean=' + encodeURIComponent(ean));
    });

    function parseQuantity(text) {
        text = text.replace(/\s/g, '').replace(',', '.');
        if (!text) return { error: 'Podaj ilość.' };
        if (/^\d{12,}$/.test(text)) return { error: 'To wygląda na kod EAN, a nie na ilość.' };
        if (!/^\d+(\.\d{1,4})?$/.test(text)) return { error: 'Błędna ilość.' };
        var value = parseFloat(text);
        if (!(value > 0)) return { error: 'Ilość musi być większa od zera.' };
        return { value: value };
    }

    $('form-qty').addEventListener('submit', function (e) {
        e.preventDefault();
        if (!product || saving) return;

        var parsed = parseQuantity(qtyField.value);
        if (parsed.error) {
            showError(parsed.error);
            qtyField.value = '';
            qtyField.focus();
            return;
        }

        var p = product;
        var quantity = qtyField.value.trim();
        saving = true;

        // The server compares the quantity with stock (blind counting) and answers 409 when it needs confirmation
        function send(confirmed) {
            return Inv.api('POST', apiBase + '/items', { productId: p.productId, quantity: quantity, warehouse: warehouse, confirmed: confirmed })
                .catch(function (e) {
                    if (e.status !== 409 || !e.data || !e.data.requiresConfirmation) throw e;
                    return Inv.confirm({
                        title: 'Sprawdź ilość',
                        html: 'Czy ilość <strong>' + Inv.escape(Inv.formatNumber(parsed.value)) + ' ' + Inv.escape(p.unit) +
                            '</strong> dla <strong>' + Inv.escape(p.code) + '</strong> jest poprawna?',
                        yes: 'Tak, zapisz',
                        no: 'Popraw'
                    }).then(function (ok) { return ok ? send(true) : null; });
                });
        }

        send(false)
            .then(function (result) {
                if (result === null) { qtyField.select(); return; }
                var item = result && result.item;
                Inv.signalSaved();
                var text = p.code + ' +' + Inv.formatNumber(parsed.value) + ' ' + p.unit;
                if (item && item.quantity !== parsed.value) text += ' · razem ' + Inv.formatNumber(item.quantity);
                Inv.toast(text, 'ok');
                reset();
                if (item) upsertItem(item); else return refreshItems(true);
            })
            .catch(function (e) {
                showError(e.message);
                qtyField.select();
            })
            .then(function () { saving = false; });
    });

    $('cancel').addEventListener('click', reset);

    /* ---------- Reading items ---------- */

    function itemHtml(item, withDelete) {
        return '<li class="item' + (item.id === highlightedItemId ? ' item-new' : '') + '">' +
            '<span class="item-no">' + item.lineNo + '.</span>' +
            '<span class="item-text"><strong>' + Inv.escape(item.code) + '</strong><span>' + Inv.escape(item.name) + '</span></span>' +
            '<span class="item-qty">' + Inv.escape(Inv.formatNumber(item.quantity)) + '<small>' + Inv.escape(item.unit) + '</small></span>' +
            (withDelete
                ? '<button class="icon-btn item-delete" type="button" data-delete="' + item.id + '" aria-label="Usuń ' + Inv.escape(item.code) + '" title="Usuń">' +
                  '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M4 7h16M10 11v6M14 11v6M6 7l1 12a2 2 0 0 0 2 2h6a2 2 0 0 0 2-2l1-12M9 7V4h6v3"/></svg></button>'
                : '') +
            '</li>';
    }

    // Recently saved items are remembered per device: XL sums into existing items, so line numbers say nothing about recency
    var recentKey = 'inw.recent.' + readingId;
    function recentIds() {
        try { return JSON.parse(localStorage.getItem(recentKey) || '[]'); } catch (e) { return []; }
    }
    function rememberRecent(id) {
        var ids = recentIds().filter(function (x) { return x !== id; });
        ids.unshift(id);
        try { localStorage.setItem(recentKey, JSON.stringify(ids.slice(0, 20))); } catch (e) { }
    }

    function renderItems() {
        $('item-count').textContent = items.length;
        var byId = {};
        items.forEach(function (i) { byId[i.id] = i; });
        var recent = recentIds().map(function (id) { return byId[id]; }).filter(Boolean);
        if (!recent.length) recent = items.filter(function (i) { return i.quantity > 0; });
        recent = recent.slice(0, 5);
        $('recent-list').innerHTML = recent.map(function (i) { return itemHtml(i, false); }).join('');
        $('recent-empty').hidden = recent.length > 0;

        if (!panelPreview.hidden) renderPreview();
    }

    var PREVIEW_LIMIT = 200;
    function renderPreview() {
        var list = $('preview-list');
        var query = $('preview-filter').value.trim().toLowerCase();
        var onlyCounted = $('only-counted').checked;
        var counted = items.filter(function (i) { return i.quantity > 0; }).length;
        $('preview-summary').textContent = items.length + ' ' + plural(items.length, 'pozycja', 'pozycje', 'pozycji') +
            ' · ' + counted + ' z ilością';

        var matches = items.slice().sort(function (a, b) { return b.lineNo - a.lineNo; }).filter(function (i) {
            if (onlyCounted && !(i.quantity > 0)) return false;
            return !query || i.code.toLowerCase().indexOf(query) >= 0 || i.name.toLowerCase().indexOf(query) >= 0;
        });
        var html = matches.slice(0, PREVIEW_LIMIT).map(function (i) { return itemHtml(i, true); }).join('');
        if (!items.length) html = '<li class="empty-small">Brak pozycji w odczycie.</li>';
        else if (!matches.length) html = '<li class="empty-small">Brak pozycji pasujących do wyszukiwania.</li>';
        else if (matches.length > PREVIEW_LIMIT) html += '<li class="empty-small">Pokazano ' + PREVIEW_LIMIT + ' z ' + matches.length + ' - doprecyzuj wyszukiwanie.</li>';
        list.innerHTML = html;
    }
    $('preview-filter').addEventListener('input', renderPreview);
    $('only-counted').addEventListener('change', renderPreview);
    $('preview-filter').addEventListener('keydown', function (e) {
        var first = $('preview-list').querySelector('button');
        if (e.key === 'ArrowDown' && first) { e.preventDefault(); first.focus(); }
    });

    // Polish plural forms: 1 pozycja, 2-4 pozycje, 5+ pozycji
    function plural(n, one, few, many) {
        if (n === 1) return one;
        var r10 = n % 10, r100 = n % 100;
        return r10 >= 2 && r10 <= 4 && (r100 < 12 || r100 > 14) ? few : many;
    }

    function upsertItem(item) {
        items = items.filter(function (i) { return i.id !== item.id; });
        items.unshift(item);
        highlightedItemId = item.id;
        rememberRecent(item.id);
        renderItems();
    }

    function refreshItems(highlightNew) {
        return Inv.api('GET', apiBase + '/items')
            .then(function (list) {
                var known = {};
                items.forEach(function (i) { known[i.id] = true; });
                highlightedItemId = null;
                if (highlightNew) {
                    for (var i = 0; i < list.length; i++) {
                        if (!known[list[i].id]) { highlightedItemId = list[i].id; break; }
                    }
                }
                items = list;
                renderItems();
            })
            .catch(function (e) {
                if (e.status === 404) { location.href = backUrl; return; }
                Inv.toast(e.message, 'error');
            });
    }

    $('preview-list').addEventListener('click', function (e) {
        var button = e.target.closest('[data-delete]');
        if (!button) return;
        var id = parseInt(button.getAttribute('data-delete'), 10);
        var item = items.filter(function (i) { return i.id === id; })[0];
        if (!item) return;

        Inv.confirm({
            title: 'Usunąć pozycję?',
            html: '<strong>' + Inv.escape(item.code) + '</strong> × ' + Inv.escape(Inv.formatNumber(item.quantity)) + ' ' + Inv.escape(item.unit) +
                '<br>' + Inv.escape(item.name),
            yes: 'Usuń',
            no: 'Anuluj',
            danger: true
        }).then(function (ok) {
            if (!ok) return;
            Inv.api('DELETE', apiBase + '/items/' + id)
                .then(function () {
                    Inv.toast('Usunięto ' + item.code, 'ok');
                    return refreshItems(false);
                })
                .then(function () {
                    var first = $('preview-list').querySelector('button');
                    (first || panelPreview.querySelector('[data-close-panel]')).focus();
                })
                .catch(function (err) { showError(err.message, panelPreview); });
        });
    });

    /* ---------- Panels ---------- */

    function openPanel(panel) {
        Inv.hideToast();
        panel.hidden = false;
        document.body.style.overflow = 'hidden';
    }

    function closePanels() {
        panelProducts.hidden = true;
        panelPreview.hidden = true;
        document.body.style.overflow = '';
        focusStep();
    }

    Array.prototype.forEach.call(document.querySelectorAll('[data-close-panel]'), function (b) {
        b.addEventListener('click', closePanels);
    });

    $('open-preview').addEventListener('click', function () {
        openPanel(panelPreview);
        $('preview-filter').value = '';
        renderPreview();
        var first = $('preview-list').querySelector('button');
        (first || panelPreview.querySelector('[data-close-panel]')).focus();
        refreshItems(false);
    });

    var productFilter = $('product-filter');
    var productList = $('product-list');
    var PRODUCT_LIMIT = 150;

    function renderProducts() {
        if (!sheetProducts) return;
        var query = productFilter.value.trim().toLowerCase();
        var matches = !query ? sheetProducts : sheetProducts.filter(function (p) {
            return p.code.toLowerCase().indexOf(query) === 0 ||
                p.name.toLowerCase().indexOf(query) >= 0 ||
                (p.ean && p.ean === query);
        });
        var html = matches.slice(0, PRODUCT_LIMIT).map(function (p) {
            return '<li><button class="product-option" type="button" data-product="' + p.productId + '">' +
                '<strong>' + Inv.escape(p.code) + '</strong><span>' + Inv.escape(p.name) + '</span></button></li>';
        }).join('');
        if (!matches.length) html = '<li class="empty-small">Brak towarów pasujących do „' + Inv.escape(productFilter.value.trim()) + '”.</li>';
        else if (matches.length > PRODUCT_LIMIT) html += '<li class="empty-small">Pokazano ' + PRODUCT_LIMIT + ' z ' + matches.length + ' - doprecyzuj wyszukiwanie.</li>';
        productList.innerHTML = html;
    }

    $('open-products').addEventListener('click', function () {
        openPanel(panelProducts);
        productFilter.value = '';
        productFilter.focus();
        if (sheetProducts) { renderProducts(); return; }
        productList.innerHTML = '<li class="empty-small">Wczytywanie…</li>';
        Inv.api('GET', apiBase + '/products')
            .then(function (list) { sheetProducts = list; renderProducts(); })
            .catch(function (e) { productList.innerHTML = ''; showError(e.message, panelProducts); });
    });

    productFilter.addEventListener('input', renderProducts);
    productFilter.addEventListener('keydown', function (e) {
        var first = productList.querySelector('button');
        if (e.key === 'ArrowDown' && first) { e.preventDefault(); first.focus(); }
        if (e.key === 'Enter') {
            e.preventDefault();
            var buttons = productList.querySelectorAll('button');
            if (buttons.length === 1) buttons[0].click();
        }
    });

    productList.addEventListener('click', function (e) {
        var button = e.target.closest('[data-product]');
        if (!button) return;
        panelProducts.hidden = true;
        document.body.style.overflow = '';
        findProduct('productId=' + encodeURIComponent(button.getAttribute('data-product')));
    });

    /* ---------- Esc: close panel / cancel / clear / go back ---------- */

    document.addEventListener('keydown', function (e) {
        if (e.key !== 'Escape' && e.key !== 'Esc') return;
        if (document.querySelector('dialog[open]')) return;
        e.preventDefault();
        if (!panelProducts.hidden || !panelPreview.hidden) closePanels();
        else if (!stepQty.hidden) reset();
        else if (!formEan.hidden && eanField.value) { eanField.value = ''; eanField.focus(); }
        else if (!formEan.hidden) showManual(false, false);
        else location.href = backUrl;
    });

    updateScanStatus();
    refreshItems(false);
})();
