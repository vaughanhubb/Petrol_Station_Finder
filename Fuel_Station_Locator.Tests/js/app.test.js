// Front-end tests for wwwroot/app.js. Run: node --test Fuel_Station_Locator.Tests/js/app.test.js
// APP_JS_PATH runs the same tests against another copy of app.js.
'use strict';

const test = require('node:test');
const assert = require('node:assert');
const vm = require('node:vm');
const fs = require('node:fs');
const path = require('node:path');

const appPath = process.env.APP_JS_PATH ||
    path.join(__dirname, '../../Fuel_Station_Locator.Web/wwwroot/app.js');
const appScript = new vm.Script(fs.readFileSync(appPath, 'utf8'), { filename: appPath });

// ---- Fake DOM: only what app.js touches ----

function element(initial) {
    const listeners = {};
    const attributes = {};
    const classes = new Set();
    return Object.assign({
        value: '', innerHTML: '', textContent: '', title: '', hidden: false, disabled: false, style: {},
        classList: {
            add: c => classes.add(c),
            remove: c => classes.delete(c),
            toggle: (c, on) => (on ? classes.add(c) : classes.delete(c))
        },
        setAttribute: (name, value) => { attributes[name] = String(value); },
        getAttribute: name => (name in attributes ? attributes[name] : null),
        addEventListener: (type, fn) => { (listeners[type] = listeners[type] || []).push(fn); },
        dispatch(type, target) { (listeners[type] || []).forEach(fn => fn({ target: target || this, preventDefault() { } })); }
    }, initial);
}

// Element ids and initial states as in Components/Pages/Home.razor
function fakeDocument() {
    const byId = {
        addressInput: element(),
        locationStatus: element(),
        distance: element({ value: '20' }),
        submitBtn: element(),
        updateLocationBtn: element(),
        exportCsvBtn: element({ disabled: true }),
        pageSize: element({ value: '15' }),
        stationsTable: element(),
        stationsTableBody: element(),
        paginationBar: element({ hidden: true }),
        pageInfo: element(),
        pagination: element(),
        brandFilterBtn: element({ disabled: true }),
        brandFilterPanel: element({ hidden: true }),
        brandFilterSearch: element(),
        brandSelectAll: element(),
        brandSelectNone: element(),
        brandFilterList: element(),
        themeSelect: element(),
        stationModal: element(),
        stationModalTitle: element(),
        stationModalSubtitle: element(),
        stationModalBody: element(),
        stationModalUpdated: element(),
        stationModalMap: element()
    };
    const headers = ['name', 'distance', 'address', 'postcode', 'brand', 'petrol', 'diesel'].map(key => {
        const th = element();
        th.setAttribute('data-sort', key);
        th.button = element({ closest: () => th });
        return th;
    });
    return Object.assign(element(), {
        documentElement: element(),
        headers,
        byId,
        getElementById: id => byId[id] || null,
        querySelectorAll: selector => {
            if (selector === '#stationsTable th[data-sort]') return headers;
            if (selector === '#stationsTable th[data-sort] .sort-btn') return headers.map(th => th.button);
            throw new Error('Unexpected selector: ' + selector);
        }
    });
}

// ---- Page under test ----

// Lets all pending promise callbacks run (setImmediate fires after the microtask queue drains)
const settle = () => new Promise(resolve => setImmediate(resolve));

function loadPage() {
    const document = fakeDocument();
    const requests = [];
    const alerts = [];
    const consoleLines = [];
    const record = (...args) => consoleLines.push(args.map(a => (typeof a === 'object' ? JSON.stringify(a) : String(a))).join(' '));
    const bootstrap = { Modal: { getOrCreateInstance: () => ({ show() { } }) } };
    const window = element({ bootstrap, matchMedia: () => element({ matches: false }) });

    function fetch(url) {
        return new Promise((resolve, reject) => {
            requests.push({
                url,
                reply(body, status = 200) {
                    resolve({ ok: status >= 200 && status < 300, status, json: () => Promise.resolve(body) });
                    return settle();
                },
                drop() {
                    reject(new TypeError('Failed to fetch'));
                    return settle();
                }
            });
        });
    }

    appScript.runInNewContext({
        window, document, fetch, bootstrap,
        alert: message => alerts.push(message),
        localStorage: { getItem: () => null, setItem: () => { } },
        console: { log: record, error: record }
    });
    window.dispatch('DOMContentLoaded');

    const byId = id => document.getElementById(id);
    return {
        alerts,
        consoleLines,
        requests,
        byId,
        addElement: (id, el) => { document.byId[id] = el; },
        status: () => byId('locationStatus').innerHTML,
        table: () => byId('stationsTableBody').innerHTML,
        stationNames: () => [...byId('stationsTableBody').innerHTML.matchAll(/class="station-link"[^>]*>([^<]*)</g)]
            .map(m => m[1]),
        clickSort: key => document.headers.find(th => th.getAttribute('data-sort') === key).button.dispatch('click'),
        geocodes: () => requests.filter(r => r.url.startsWith('https://nominatim.openstreetmap.org/')),
        searches: () => requests.filter(r => r.url.startsWith('/fuel-finder/near')),
        submit(place) {
            byId('addressInput').value = place;
            byId('submitBtn').dispatch('click');
            return settle();
        },
        updateLocation(place) {
            byId('addressInput').value = place;
            byId('updateLocationBtn').dispatch('click');
            return settle();
        }
    };
}

const ALPHA = { place: 'Alpha Town', coords: [{ lat: '51.1', lon: '-1.1' }] };
const BRAVO = { place: 'Bravo City', coords: [{ lat: '52.2', lon: '-2.2' }] };

const station = (name, distanceMiles) => ({ nodeId: name, name, distanceMiles });

// Submits a search and answers its geocoding request. Returns the station search request it sent.
async function startSearch(page, { place, coords }) {
    await page.submit(place);
    await page.geocodes().at(-1).reply(coords);
    return page.searches().at(-1);
}

function assertShowsOnlyBravo(page) {
    assert.deepStrictEqual(page.stationNames(), ['Bravo Fuel']);
    assert.match(page.status(), /Found 1 station\(s\) within 20 miles of Bravo City/);
    assert.doesNotMatch(page.status(), /Alpha/);
}

// ---- Criterion 1 ----

test('AC1: a late success from an earlier search does not replace the newer results', async () => {
    const page = loadPage();
    const a = await startSearch(page, ALPHA);
    const b = await startSearch(page, BRAVO);

    await b.reply([station('Bravo Fuel', 1)]);
    await a.reply([station('Alpha Fuel', 1), station('Alpha Two', 2)]);

    assertShowsOnlyBravo(page);
});

// ---- Criterion 2 ----

test('AC2: a late HTTP 502 from an earlier search keeps the newer results and status', async () => {
    const page = loadPage();
    const a = await startSearch(page, ALPHA);
    const b = await startSearch(page, BRAVO);

    await b.reply([station('Bravo Fuel', 1)]);
    await a.reply({ title: 'Bad Gateway' }, 502);

    assertShowsOnlyBravo(page);
    assert.doesNotMatch(page.table(), /Error/);
});

// ---- Criterion 3 ----

const lateGeocodes = {
    'finds the place': request => request.reply(ALPHA.coords),
    'finds nothing': request => request.reply([]),
    'fails with HTTP 502': request => request.reply(null, 502),
    'fails on the network': request => request.drop()
};

for (const [outcome, answer] of Object.entries(lateGeocodes)) {
    for (const newerResolved of [true, false]) {
        const newerState = newerResolved ? 'resolved' : 'still pending';
        test(`AC3: earlier geocoding ${outcome} after a newer search started (newer ${newerState})`, async () => {
            const page = loadPage();
            await page.submit(ALPHA.place);
            await page.submit(BRAVO.place);
            const [geoA, geoB] = page.geocodes();
            if (newerResolved) await geoB.reply(BRAVO.coords);
            const statusBefore = page.status();
            const tableBefore = page.table();
            const searchesBefore = page.searches().length;

            await answer(geoA);

            assert.strictEqual(page.searches().length, searchesBefore, 'earlier search sent a station request');
            assert.strictEqual(page.status(), statusBefore);
            assert.strictEqual(page.table(), tableBefore);
        });
    }
}

// ---- Criterion 4 ----

async function pageWithResults() {
    const page = loadPage();
    const request = await startSearch(page, ALPHA);
    await request.reply([station('Zulu Fuel', 1), station('Mike Fuel', 2)]);
    return page;
}

test('AC4: after a failed second search, sorting keeps the error and does not restore old rows', async () => {
    const page = await pageWithResults();
    const second = await startSearch(page, BRAVO);
    await second.reply({ detail: 'Upstream unavailable' }, 502);

    page.clickSort('name');
    page.clickSort('distance');

    assert.match(page.table(), /Error: API error \(HTTP 502\): Upstream unavailable/);
    assert.deepStrictEqual(page.stationNames(), []);
    assert.strictEqual(page.byId('exportCsvBtn').disabled, true);
    assert.strictEqual(page.byId('paginationBar').hidden, true);
});

test('AC4: sorting while the second search is loading does not restore old rows', async () => {
    const page = await pageWithResults();
    await startSearch(page, BRAVO);

    page.clickSort('name');

    assert.match(page.table(), /Loading live prices/);
    assert.deepStrictEqual(page.stationNames(), []);
});

// ---- Criterion 5 ----

test('AC5: a single successful search shows the station names and the entered place', async () => {
    const page = await pageWithResults();

    assert.deepStrictEqual(page.stationNames(), ['Zulu Fuel', 'Mike Fuel']);
    assert.match(page.status(), /Found 2 station\(s\) within 20 miles of Alpha Town/);
});

test('AC5 boundary: an empty result shows the no-stations message and leaves export disabled', async () => {
    const page = loadPage();
    const request = await startSearch(page, ALPHA);
    await request.reply([]);

    assert.match(page.table(), /No fuel stations found within 20 miles/);
    assert.match(page.status(), /Found 0 station\(s\) within 20 miles of Alpha Town/);
    assert.strictEqual(page.byId('exportCsvBtn').disabled, true);
});

test('AC5 invalid input: a blank location alerts and sends no request', async () => {
    const page = loadPage();
    await page.submit('   ');

    assert.strictEqual(page.alerts.length, 1);
    assert.strictEqual(page.requests.length, 0);
});

// ---- Criterion 6 ----

test('AC6: clicking a sort header after a successful search reorders the rows', async () => {
    const page = await pageWithResults();

    page.clickSort('name');
    assert.deepStrictEqual(page.stationNames(), ['Mike Fuel', 'Zulu Fuel']);

    page.clickSort('name');
    assert.deepStrictEqual(page.stationNames(), ['Zulu Fuel', 'Mike Fuel']);
});

// ---- Superseded search: error path ----

test('when a newer search fails to geocode, the table does not stay on the loading message', async () => {
    const page = loadPage();
    const a = await startSearch(page, ALPHA);
    await page.submit(BRAVO.place);
    await page.geocodes().at(-1).reply([]);
    await a.reply([station('Alpha Fuel', 1)]);

    assert.match(page.status(), /Failed to geocode/);
    assert.doesNotMatch(page.table(), /Loading live prices/);
});

for (const [outcome, answer] of Object.entries(lateGeocodes)) {
    test(`Update Location geocoding ${outcome} after a newer search: the search keeps the status`, async () => {
        const page = loadPage();
        await page.updateLocation(ALPHA.place);
        const [late] = page.geocodes();
        const b = await startSearch(page, BRAVO);
        await b.reply([station('Bravo Fuel', 1)]);

        await answer(late);

        assertShowsOnlyBravo(page);
    });
}

// ---- Failure status, privacy, focus and escaping ----

test('a failed search does not leave the status on "Searching near"', async () => {
    const page = loadPage();
    const request = await startSearch(page, ALPHA);
    await request.reply(null, 502);

    assert.match(page.status(), /Search failed/);
});

test('the console does not show the place or its coordinates', async () => {
    const page = loadPage();
    await page.updateLocation(ALPHA.place);
    await page.geocodes().at(-1).reply(ALPHA.coords);
    await page.submit(ALPHA.place);
    await page.searches().at(-1).reply(null, 502);
    await page.submit('Nowhere Lane');
    await page.geocodes().at(-1).reply([]);

    assert.ok(page.consoleLines.length > 0);
    assert.doesNotMatch(page.consoleLines.join('\n'), /Alpha Town|51\.1|Nowhere Lane/);
});

test('changing page moves the focus to the button of the new current page', async () => {
    const page = loadPage();
    const request = await startSearch(page, ALPHA);
    await request.reply(Array.from({ length: 20 }, (_, i) => station('Fuel ' + i, i)));

    const pagination = page.byId('pagination');
    let focused = null;
    pagination.querySelector = selector => {
        assert.strictEqual(selector, '.active button');
        const label = pagination.innerHTML.match(/page-item active"[^>]*><button[^>]*data-page="(\d+)"/)[1];
        return { focus: () => { focused = label; } };
    };
    page.byId('stationsTable').scrollIntoView = () => { };
    const pageTwo = element();
    pageTwo.setAttribute('data-page', '2');
    pagination.dispatch('click', { closest: () => pageTwo });

    assert.strictEqual(focused, '2');
});

test('opening hours from gov.uk are escaped in the details window', async () => {
    const page = loadPage();
    const request = await startSearch(page, ALPHA);
    const hours = { open: '<img ', close: '<b>xx', is24Hours: false };
    await request.reply([{ ...station('Alpha Fuel', 1), openingTimes: { usualDays: { monday: hours }, bankHoliday: hours } }]);

    const link = element();
    link.setAttribute('data-node', 'Alpha Fuel');
    page.byId('stationsTableBody').dispatch('click', { closest: () => link });

    const body = page.byId('stationModalBody').innerHTML;
    assert.strictEqual(body.match(/&lt;img /g).length, 2);
    assert.doesNotMatch(body, /<img |<b>xx/);
});

test('"Show all brands" moves the focus to the brand filter button', async () => {
    const page = loadPage();
    const showAll = element();
    page.addElement('showAllBrandsBtn', showAll);
    const list = page.byId('brandFilterList');
    list.querySelectorAll = () => [...list.innerHTML.matchAll(/data-brand="([^"]*)"/g)]
        .map(m => ({ getAttribute: () => m[1] }));
    let focused = false;
    page.byId('brandFilterBtn').focus = () => { focused = true; };
    const request = await startSearch(page, ALPHA);
    await request.reply([station('Alpha Fuel', 1)]);

    page.byId('brandSelectNone').dispatch('click');
    assert.match(page.table(), /No stations match/);
    showAll.dispatch('click');

    assert.deepStrictEqual(page.stationNames(), ['Alpha Fuel']);
    assert.strictEqual(focused, true);
});
