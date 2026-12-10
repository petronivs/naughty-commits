const assert = require("node:assert/strict");
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || "../artifacts/browser/node_modules/playwright");

(async () => {
    const base = process.env.APP_URL || "https://petronivs.github.io/naughty-commits/";
    const browser = await chromium.launch({ headless: true, args: ["--no-sandbox"] });
    const context = await browser.newContext({ reducedMotion: "reduce" });
    const page = await context.newPage();
    const errors = [];
    const apiRequests = [];
    page.on("pageerror", error => errors.push(error.message));
    page.on("request", request => {
        if (/api\.github\.com|openrouter\.ai/.test(request.url())) apiRequests.push(request.url());
    });
    try {
        assert.equal((await page.goto(base)).status(), 200);
        await page.getByRole("button", { name: /Try a demo sinner/ }).waitFor();
        await page.evaluate(async () => {
            const registration = await navigator.serviceWorker.ready;
            if (!registration.active) throw new Error("No active offline worker");
        });
        await page.waitForFunction(() => navigator.serviceWorker.controller !== null);
        const manifest = await page.evaluate(async () => {
            const response = await fetch(document.querySelector('link[rel="manifest"]').href);
            return response.json();
        });
        assert.equal(manifest.scope, "./");
        assert.equal(manifest.start_url, "./");
        const scope = await page.evaluate(async () => (await navigator.serviceWorker.ready).scope);
        assert.equal(scope, base);
        const cdp = await context.newCDPSession(page);
        const { installabilityErrors } = await cdp.send("Page.getInstallabilityErrors");
        assert.deepEqual(installabilityErrors, [], "Chromium must find no PWA installability errors");
        await page.getByRole("button", { name: /Try a demo sinner/ }).click();
        await page.locator("#verdict-title").waitFor();
        assert.equal(await page.locator("#verdict-title").textContent(), "Birch Switch");
        assert.equal(await page.locator(".krampus-evidence .commit-card").count(), 3);
        assert.equal(await page.locator(".santa-card").count(), 3);
        assert.match(await page.locator(".score").getAttribute("aria-label"), /55 out of 100/);
        assert.equal(apiRequests.length, 0, "Fictional demo must make zero API/auth calls");
        await page.screenshot({ path: "artifacts/desktop-demo.png", fullPage: true });

        await page.setViewportSize({ width: 390, height: 844 });
        assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth),
            "Mobile viewport must not horizontally overflow");
        await page.screenshot({ path: "artifacts/mobile-demo.png", fullPage: true });

        await context.setOffline(true);
        await page.goto(`${base}?user=offline-sinner`);
        await page.getByRole("button", { name: /Try a demo sinner/ }).waitFor();
        assert.equal(await page.locator("#username").inputValue(), "offline-sinner");
        await page.getByRole("button", { name: /Try a demo sinner/ }).click();
        await page.locator("#verdict-title").waitFor();
        assert.equal(await page.locator(".krampus-evidence .commit-card").count(), 3);
        assert.equal(await page.locator(".santa-card").count(), 3);
        assert.equal(apiRequests.length, 0, "Offline demo must not attempt API/auth calls");
        await page.goto(`${base}offline-route?user=offline-sinner`);
        await page.getByText("That trail ends in a snowdrift.", { exact: false }).waitFor({ timeout: 5000 }).catch(async () => {
            assert.match(await page.locator("body").innerText(), /not found|snowdrift|lost/i);
        });
        await context.setOffline(false);
        await page.goto(`${base}?user=petronivs&error=access_denied`);
        await page.getByRole("button", { name: /Try a demo sinner/ }).waitFor();
        await page.waitForFunction(() => !new URL(location.href).searchParams.has("error"));
        assert.equal(new URL(page.url()).searchParams.get("user"), "petronivs");
        assert.equal(apiRequests.length, 0, "Opening callback/share link must not start an audit");
        await page.getByRole("button", { name: /Face Krampus/ }).click();
        await page.waitForFunction(() => document.querySelector("#verdict-title") || document.querySelector('[role="alert"]'),
            { timeout: 45000 });
        assert.ok(apiRequests.some(url => url.startsWith("https://api.github.com/search/commits?")));
        assert.ok(!apiRequests.some(url => url.includes("openrouter.ai")), "No-key audit must not invoke AI");
        const verdict = await page.locator("#verdict-title").count();
        const liveResult = verdict ? await page.locator(".report-provenance").innerText()
            : await page.locator('[role="alert"]').innerText();
        if (process.env.REQUIRE_REAL_DATA === "1") {
            assert.ok(verdict, `Expected real GitHub audit: ${liveResult}`);
            assert.match(liveResult, /Built-in template roast/);
            assert.ok(await page.locator(".commit-card").count() > 0);
        }
        assert.deepEqual(errors, [], "No unhandled browser exceptions");
        console.log(JSON.stringify({ pwa: "active-scoped-worker-installable", demo: "zero-network",
            mobile: "390px-no-overflow", offline: "reload-query-and-deep-navigation",
            authCallback: "cleaned-with-user-retained", liveResult, browserErrors: errors.length }));
    } finally {
        await browser.close();
    }
})().catch(error => { console.error(error); process.exitCode = 1; });
