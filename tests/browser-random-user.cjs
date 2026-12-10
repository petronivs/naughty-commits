const assert = require("node:assert/strict");
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || "../artifacts/browser/node_modules/playwright");

(async () => {
    const base = process.env.APP_URL || "http://127.0.0.1:5187/naughty-commits/";
    const browser = await chromium.launch({ headless: true, args: ["--no-sandbox"] });
    const context = await browser.newContext({ reducedMotion: "reduce", serviceWorkers: "block" });
    const page = await context.newPage();
    const errors = [];
    let picks = 0, searches = 0, aiRequests = 0, releasePick;
    const pendingPick = new Promise(resolve => { releasePick = resolve; });
    const headers = {
        "access-control-allow-origin": "*",
        "access-control-allow-methods": "GET, OPTIONS",
        "access-control-allow-headers": "*"
    };
    page.on("pageerror", error => errors.push(error.message));
    await context.route("https://openrouter.ai/**", async route => {
        aiRequests++;
        await route.abort();
    });
    await context.route("https://api.github.com/**", async route => {
        const request = route.request();
        if (request.method() === "OPTIONS") return route.fulfill({ status: 204, headers });
        assert.equal(request.headers().authorization, undefined);
        const url = new URL(request.url());
        if (url.pathname === "/users") {
            picks++;
            assert.equal(url.searchParams.get("per_page"), "20");
            assert.ok(Number(url.searchParams.get("since")) >= 0);
            assert.ok(Number(url.searchParams.get("since")) < 100000000);
            if (picks === 1) {
                await pendingPick;
                return route.fulfill({ status: 200, headers, json: [
                    { type: "Organization", login: "not-a-person" },
                    { type: "User", login: "picked-user" }
                ] });
            }
            if (picks === 2) return route.fulfill({
                status: 429, headers: { ...headers, "retry-after": "60" }, json: {}
            });
            return route.abort("internetdisconnected");
        }
        assert.equal(url.pathname, "/search/commits", "Picker must never scan repositories or events");
        searches++;
        assert.equal(url.searchParams.get("q"), "author:picked-user");
        return route.fulfill({ status: 200, headers, json: { items: [{
            sha: "abc", html_url: "https://github.com/test/repo/commit/abc",
            repository: { full_name: "test/repo" }, parents: [{ sha: "parent" }],
            commit: { message: "Document winter parcel delivery", author: { date: "2026-12-09T12:00:00-06:00" } }
        }] } });
    });
    try {
        assert.equal((await page.goto(`${base}?user=previous-user`)).status(), 200);
        const input = page.locator("#username");
        const picker = page.getByRole("button", { name: "Random GitHub user", exact: true });
        const audit = page.getByRole("button", { name: /Face Krampus/ });
        const demo = page.getByRole("button", { name: /Try a demo sinner/ });
        await picker.waitFor();
        assert.ok(await picker.isVisible(), "Desktop picker must be visible");
        assert.ok(await picker.evaluate(button => {
            const rect = button.getBoundingClientRect();
            return rect.width > 0 && rect.left >= 0 && rect.right <= innerWidth;
        }), "Desktop picker must fit within the viewport");
        assert.equal(await input.inputValue(), "previous-user");
        assert.equal(searches + picks + aiRequests, 0, "Query prefill must not run anything");
        await picker.focus();
        await page.keyboard.press("Enter");
        const busyPicker = page.getByRole("button", { name: "Drawing from GitHub…", exact: true });
        await busyPicker.waitFor();
        await page.waitForFunction(() => document.querySelector('[aria-busy="true"]'));
        assert.ok(await audit.isDisabled());
        assert.ok(await demo.isDisabled());
        assert.ok(await input.isDisabled());
        await busyPicker.evaluate(button => { button.click(); button.click(); });
        releasePick();
        await page.waitForFunction(() => document.querySelector("#username").value === "picked-user");
        await page.waitForFunction(() => document.activeElement?.id === "username");
        assert.equal(picks, 1, "Duplicate picker calls must be blocked");
        assert.equal(searches + aiRequests, 0, "Picking must not audit or invoke AI");
        assert.equal(await page.locator("#verdict-title").count(), 0);
        await page.setViewportSize({ width: 390, height: 844 });
        assert.ok(await picker.isVisible(), "Mobile picker must be visible");
        assert.ok(await picker.evaluate(button => {
            const rect = button.getBoundingClientRect();
            return rect.width > 0 && rect.left >= 0 && rect.right <= innerWidth;
        }), "Mobile picker must fit within the viewport");
        assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
        await audit.click();
        await page.locator("#verdict-title").waitFor();
        const previousVerdict = await page.locator(".verdict").innerText();
        assert.equal(searches, 1);
        await picker.click();
        await page.getByRole("alert").filter({ hasText: "GitHub has rationed" }).waitFor();
        assert.equal(await input.inputValue(), "picked-user");
        assert.equal(await page.locator(".verdict").innerText(), previousVerdict);
        assert.ok(await demo.isEnabled());
        assert.equal(picks, 2, "Rate limit must not trigger hidden retries");
        await page.getByRole("button", { name: "Draw another GitHub user", exact: true }).click();
        await page.getByRole("alert").filter({ hasText: "mountain road to GitHub" }).waitFor();
        assert.equal(await input.inputValue(), "picked-user");
        assert.equal(await page.locator(".verdict").innerText(), previousVerdict);
        await context.setOffline(true);
        await demo.click();
        await page.locator(".report-provenance").filter({ hasText: "Canned demo verdict" }).waitFor();
        assert.equal(picks, 3);
        assert.equal(searches, 1);
        assert.equal(aiRequests, 0);
        assert.deepEqual(errors, []);
        console.log(JSON.stringify({ picker: "keyboard-and-focus", mobile: "390px-no-overflow",
            failures: "rate-limit-and-offline-preserve-input-and-report",
            demo: "zero-network-after-error", picks, searches, aiRequests, browserErrors: errors.length }));
    } finally {
        releasePick();
        await browser.close();
    }
})().catch(error => { console.error(error); process.exitCode = 1; });
