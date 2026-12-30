// Pages of the demo in a real browser: node tests/ui/ui.js (needs PLAYWRIGHT = folder of the playwright package, .NET and the built pages)
'use strict';
const { spawn } = require('node:child_process');
const { mkdtempSync, rmSync } = require('node:fs');
const { tmpdir } = require('node:os');
const path = require('node:path');
const { chromium } = require(process.env.PLAYWRIGHT || 'playwright');

const base = `http://127.0.0.1:${process.env.PORT || 5196}`;
const wait = ms => new Promise(done => setTimeout(done, ms));
let failures = 0;
const ok = (name, good, info = '') => { if (!good) failures++; console.log(good ? 'ok  ' : 'FAIL', name, good ? '' : info); };
async function until(name, check, seconds = 20) {
    let last;
    for (let i = 0; i < seconds * 5; i++) {
        try { last = await check(); if (last === true) return ok(name, true); } catch (error) { last = error.message; }
        await wait(200);
    }
    ok(name, false, String(last).slice(0, 300));
}

(async () => {
    const data = mkdtempSync(path.join(tmpdir(), 'seen-ui-'));
    const program = path.join(__dirname, '../../src/SeenMap.Server/bin/Release/net10.0/Abgesucht.dll');
    let server;
    const startServer = async () => {
        server = spawn('dotnet', [program, '--demo', `--data=${data}`, `--urls=${base}`], { stdio: 'ignore' });
        for (let i = 0; i < 60 && !(await fetch(`${base}/api/session`).catch(() => null)); i++) await wait(300);
    };
    await startServer();
    const browser = await chromium.launch();
    try {
        const context = await browser.newContext({ viewport: { width: 1400, height: 900 }, locale: 'de-DE', timezoneId: 'Europe/Berlin' });
        await context.route('https://tile.openstreetmap.org/**', route => route.fulfill({ contentType: 'image/svg+xml', body: '<svg xmlns="http://www.w3.org/2000/svg" width="256" height="256"/>' }));
        const page = await context.newPage();
        const problems = [];
        let quiet = false;
        page.on('pageerror', error => problems.push(error.message));
        page.on('console', message => { if (message.type() === 'error' && !quiet && !/status of 422/.test(message.text())) problems.push(message.text()); });
        const side = () => page.innerText('.live-side');
        const count = selector => page.locator(selector).count();

        // ---- Search area ----
        await page.goto(base);
        await until('asks for the corners first', async () => /Tippe die Ecken/.test(await side()));
        await page.mouse.click(800, 300);
        await until('first corner', async () => (await count('.map-corner')) === 1 && /Noch 2 Ecken/.test(await side()));
        await page.click('text=Suche starten');
        await until('one corner is no area', async () => /mindestens drei Ecken/.test(await side()));
        await page.mouse.dblclick(1000, 600);
        await wait(700);
        ok('double tap only zooms', (await count('.map-corner')) === 1);
        await page.click('text=Ecke 1 löschen');
        await page.click('text=Kartenausschnitt nehmen');
        await until('section of the map', async () => (await count('.map-corner')) === 4 && /4 Ecken/.test(await side()));
        await page.click('text=Suche starten');
        await until('too large is refused', async () => /größer als 20 km²/.test(await side()));
        await page.click('text=Alle löschen');
        await page.click('text=Aus UAV-BOS nehmen');
        await page.click('.taking .gap:has-text("Suchsektor B")');
        await until('area from UAV-BOS', async () => (await count('.map-corner')) === 5 && /27,2 ha/.test(await side()));
        // A tap on a side sets a corner there, a tap on a corner chooses it
        await page.click('text=Alles zeigen');
        await wait(400);
        const at = async i => { const box = await page.locator('.map-corner').nth(i).boundingBox(); return [box.x + 17, box.y + 17]; };
        const [p, q] = [await at(1), await at(2)];
        await page.mouse.click((p[0] + q[0]) / 2, (p[1] + q[1]) / 2);
        await until('corner on a side', async () => (await count('.map-corner')) === 6 && Math.abs((await at(2))[1] - (p[1] + q[1]) / 2) < 5 && /Ecke 3 löschen/.test(await side()));
        await page.locator('.map-corner').nth(4).click();
        await until('corner is chosen', async () => /Ecke 5 löschen/.test(await side()));
        await page.click('text=Ecke 5 löschen');
        await until('and deleted', async () => (await count('.map-corner')) === 5);
        await page.click('text=Alle löschen');
        // Crossing lines, near enough for a real area
        await page.click('text=Beispiel nehmen');
        await page.click('text=Alles zeigen');
        await wait(500);
        const corner = i => page.locator('.map-corner').nth(i).boundingBox();
        const [a, b] = [await corner(0), await corner(1)];
        await page.mouse.move(a.x + 17, a.y + 17);
        await page.mouse.down();
        await page.mouse.move(b.x + 60, b.y - 60, { steps: 8 });
        await page.mouse.up();
        await until('corner was moved', async () => Math.abs((await corner(0)).x - b.x - 43) < 6);
        await page.click('text=Suche starten');
        await until('crossing lines are refused', async () => /kreuzen sich/.test(await side()));
        await page.click('text=Alle löschen');
        await page.click('text=Beispiel nehmen');
        await page.click('button:has-text("15 min")');
        await until('beginning is told', async () => /wird nachgeladen/.test(await side()));
        await page.click('text=Suche starten');

        // ---- Result ----
        await until('share is shown', async () => /[1-9]\d % gut gesehen/.test(await page.innerText('.result h1')));
        await until('picture lies on the map', async () => (await count('.seen-picture')) === 1);
        ok('field names on the map', (await count('.field-name')) > 20);
        ok('what the cameras can not do is told', /kann in ein abgesuchtes Feld zurücklaufen/.test(await side()));
        await until('drones with their view', async () => (await count('.map-drone')) === 2 && (await count('.view-edge')) === 2);
        ok('drone says how well it searches', /Florian Übung 1\s+zählt/.test(await side()), await page.innerText('.drones'));
        ok('gaps are listed', (await count('.gap')) > 0);
        await page.locator('.gap').first().click();
        await until('gap is marked', async () => (await count('.gap-edge')) === 1);
        await page.click('text=Alles zeigen');
        await wait(500);

        // ---- Who looked here? ----
        await page.mouse.click(1000, 450);
        await until('spot is answered', async () => /gesehen|Hier hat keine/.test(await page.innerText('.map-box')));
        // The box belongs to what was chosen last
        await page.click('.field-key:has-text("A1")');
        await until('field instead of the spot', async () => /Feld A1/.test(await page.innerText('.map-box')) && (await count('.map-spot')) === 0);
        await page.fill('#tick-note', 'Trupp 3');
        await page.mouse.click(1000, 450);
        await until('spot instead of the field', async () => !/Feld A1/.test(await page.innerText('.map-box')) && (await count('.map-spot')) === 1);
        await page.locator('.gap').first().click();
        await until('no box for a gap', async () => (await count('.map-box')) === 0);

        // ---- Tick by hand ----
        await page.click('.field-key:has-text("A1")');
        await until('field opens', async () => /Feld A1/.test(await page.innerText('.field-box')));
        ok('typed note is still there', (await page.inputValue('#tick-note')) === 'Trupp 3');
        await page.fill('#tick-note', 'Trupp 2 zu Fuß');
        await page.click('text=Feld A1 abhaken');
        await until('field is ticked', async () => /Zu Fuß abgesucht: Trupp 2 zu Fuß/.test(await page.innerText('.field-box')) && /✓/.test(await page.innerText('.field-key:has-text("A1")')));
        ok('ticked does not count as seen', /zu Fuß abgesucht, 1 Feld abgehakt/.test(await side()));
        await page.click('text=Haken wieder entfernen');
        await until('and back', async () => /Feld A1 abhaken/.test(await page.innerText('.field-box')));
        await page.click('.field-box >> text=Schließen');

        // ---- Drones ----
        await page.locator('.drone:has-text("Übung 2") button').click();
        await until('drone does not count', async () => /gehört nicht zu dieser Suche/.test(await page.innerText('.drones')) && (await count('.view-edge')) === 1);
        await page.locator('.drone:has-text("Übung 2") button').click();
        await until('drone counts again', async () => (await count('.view-edge')) === 2);

        // ---- One picture is lost on its way ----
        quiet = true;
        let lost = 0;
        await page.route('**/api/picture**', route => (lost++ === 0 ? route.abort() : route.continue()));
        await until('lost and loaded again', async () => lost > 2, 30);
        await until('only one picture stays', async () => (await count('.seen-picture')) === 1);
        await page.unroute('**/api/picture**');
        quiet = false;

        // ---- Another device ----
        const other = await context.newPage();
        await other.goto(base);
        await until('second screen shows the same', async () => /gut gesehen/.test(await other.innerText('.live-side')));
        await page.click('text=Angaben ändern');
        await until('form has the area', async () => (await count('.map-corner')) === 5);
        // A drone that is left out does not take the drawing away from somebody
        await other.locator('.drone:has-text("Übung 2") button').click();
        await until('drone is left out there', async () => /gehört nicht/.test(await other.innerText('.drones')));
        await wait(3500);
        ok('form stays open', (await count('.map-corner')) === 5);
        await other.locator('.drone:has-text("Übung 2") button').click();
        await other.click('text=Angaben ändern');
        await other.click('button:has-text("beide")');
        await other.click('text=Übernehmen');
        await until('change is shown there', async () => /Wärmebild und Tageslichtbild/.test(await other.innerText('.live-side')));
        await until('open form is closed with a note', async () => /Jemand hat die Angaben inzwischen/.test(await page.innerText('.notices')));
        await page.click('text=Verstanden');

        // ---- UAV-BOS ----
        await page.click('text=Nach UAV-BOS übertragen');
        await until('mission is offered', async () => /Übung Personensuche/.test(await page.innerText('.change')));
        await page.click('.change >> button:has-text("Übertragen")');
        await until('is transferred', async () => /Übertragen, Stand/.test(await page.innerText('.change')), 40);
        await page.click('text=Nicht mehr übertragen');
        await page.click('.change >> text=Entfernen');
        await until('is removed', async () => /Missionen|bitte wählen|Mission/.test(await page.innerText('.change')) && !/Übertragen, Stand/.test(await page.innerText('.change')), 40);
        const [download] = await Promise.all([page.waitForEvent('download'), page.click('text=Als KML speichern')]);
        ok('KML has a name', /^Abgesucht .*\.kml$/.test(download.suggestedFilename()), download.suggestedFilename());

        // ---- Connection lost ----
        quiet = true;
        server.kill();
        await until('silence is told', async () => /Keine Verbindung zum Server seit/.test(await page.innerText('.notices')), 30);
        await startServer();
        quiet = false;
        await until('goes on after a restart', async () => !(await count('.notices')) && /% gut gesehen/.test(await page.innerText('.result h1')), 30);

        // ---- End ----
        await page.click('text=Suche beenden');
        await page.click('text=Für alle beenden');
        await until('result stays', async () => /Beendet heute/.test(await side()) && /gut gesehen/.test(await side()));
        await until('end reaches the other device', async () => /Beendet heute/.test(await other.innerText('.live-side')), 15);
        await page.click('text=Wieder öffnen');
        await until('opened again', async () => /Suche beenden/.test(await side()));
        await page.click('text=Suche beenden');
        await page.click('text=Für alle beenden');
        await page.click('text=Neue Suche');
        await until('new form is empty', async () => (await count('.map-corner')) === 0 && /Tippe die Ecken/.test(await side()));
        await page.click('text=Suche starten');
        await until('without an area', async () => /m² gut gesehen|ha gut gesehen/.test(await page.innerText('.result h1')) && /Ohne Suchgebiet/.test(await side()));
        ok('own search is not one of somebody else', !(await count('.notices')), (await count('.notices')) && await page.innerText('.notices'));
        ok('nothing of the search before', (await count('.seen-picture')) <= 1);
        await page.click('.app-nav >> text=Einstellungen');
        await until('settings in the demo', async () => /nichts einzustellen/.test(await page.innerText('main')));

        // ---- Phone, light and dark ----
        for (const scheme of ['light', 'dark']) {
            const phone = await browser.newContext({ viewport: { width: 360, height: 740 }, locale: 'de-DE', timezoneId: 'Europe/Berlin', colorScheme: scheme, hasTouch: true, isMobile: true });
            const small = await phone.newPage();
            await small.goto(base);
            await small.waitForSelector('.result');
            const wide = await small.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
            ok(`phone ${scheme}: nothing is wider than the screen`, wide <= 0, wide);
            const tiny = await small.evaluate(() => [...document.querySelectorAll('button, a.btn, a.nav-item, summary, input')].filter(element => element.offsetParent && !element.closest('.leaflet-control') && element.getBoundingClientRect().height < 32 && element.type !== 'checkbox').map(element => element.textContent.trim()));
            ok(`phone ${scheme}: everything can be touched`, tiny.length === 0, tiny.join(', '));
            await phone.close();
        }
        ok('no mistakes in the console', problems.length === 0, problems.join(' | '));
    } finally {
        await browser.close();
        server.kill();
        await wait(500);
        rmSync(data, { recursive: true, force: true });
    }
    console.log(`${failures} failures`);
    process.exit(failures ? 1 : 0);
})();
