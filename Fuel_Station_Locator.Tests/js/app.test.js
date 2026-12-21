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
        dispatch(type) { (listeners[type] || []).forEach(fn => fn({ target: this, preventDefault() { } })); }
    }, initial);
}

// Element ids and initial states as in Components/Pages/Home.razor
function fakeDocument() {
    const byId = {
        addressInput: element(),
        locationStatus: element(),
        distance: element({ value: '20' }),
        submitBtn: element(),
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
        themeSelect: element()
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
    const window = element({ matchMedia: () => element({ matches: false }) });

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
        window, document, fetch,
        alert: message => alerts.push(message),
        localStorage: { getItem: () => null, setItem: () => { } },
        console: { log() { }, error() { } }
    });
    window.dispatch('DOMContentLoaded');

    const byId = id => document.getElementById(id);
    return {
        alerts,
        requests,
        byId,
        status: () => byId('locationStatus').innerHTML,
        table: () => byId('stationsTableBody').innerHTML,
        stationNames: () => [...byId('stationsTableBody').innerHTML.matchAll(/class="station-link"[^>]*>([^<]*)</g)]
            .map(m => m[1]),
        clickSort: key => document.headers.find(th => th.getAttribute('data-sort') === key).button.dispatch('click'),
        geocodes: () => requests.filter(r => r.url.startsWith('https://nominatim.openstreetmap.org/')),
        searches: () => requests.filter(r => r.url.startsWith('/fuel-finder/near')),
        submit(place) {
            byId('addressInput').value = place;
            window.submitData();
            return settle();
        },
        updateLocation(place) {
            byId('addressInput').value = place;
            window.updateLocation();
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
