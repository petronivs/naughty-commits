const assert = require("node:assert/strict");
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || "../artifacts/browser/node_modules/playwright");

(async () => {
    const base = process.env.APP_URL || "http://127.0.0.1:5187/naughty-commits/";
    const browser = await chromium.launch({ headless: true, args: ["--no-sandbox"] });
    const context = await browser.newContext({ reducedMotion: "reduce", serviceWorkers: "block" });
    const page = await context.newPage();
    const errors = [];
    let githubRequests = 0, aiRequests = 0;
    const messages = ["fix", "Update routes", "feat: validate parcels", "docs: winter ledger",
        "<img src=x onerror=alert(1)>", "MERGE winter branch"];
    const headers = { "access-control-allow-origin": "*", "access-control-allow-headers": "*" };
    page.on("pageerror", error => errors.push(error.message));
    await context.route("https://openrouter.ai/**", async route => { aiRequests++; await route.abort(); });
    await context.route("https://api.github.com/**", async route => {
        if (route.request().method() === "OPTIONS") return route.fulfill({ status: 204, headers });
        githubRequests++;
        assert.ok(route.request().url().includes("/search/commits?"));
        return route.fulfill({ status: 200, headers, json: { items: messages.map((message, index) => ({
            sha: `commit${index}`, html_url: `https://github.com/test/repo/commit/commit${index}`,
            repository: { full_name: "test/repo" }, parents: [{ sha: "parent" }],
            commit: { message, author: { date: "2026-12-09T12:00:00-06:00" } }
        })) } });
    });
    try {
        assert.equal((await page.goto(base)).status(), 200);
        await page.locator("#username").fill("testuser");
        await page.getByRole("button", { name: /Face Krampus/ }).click();
        await page.getByRole("heading", { name: "Santa’s rebuttal", exact: true }).waitFor();
        assert.deepEqual(await page.locator(".santa-card .commit-message").allTextContents(),
            ["“feat: validate parcels”", "“docs: winter ledger”", "“Update routes”"]);
        assert.equal(await page.locator(".krampus-evidence .commit-card").count(), 3);
        assert.equal(await page.getByText("Local rules-based Santa comment", { exact: true }).count(), 3);
        assert.equal(githubRequests, 1);
        assert.equal(aiRequests, 0);
        assert.equal(await page.locator(".commit-card img").count(), 0);
        assert.ok((await page.locator(".krampus-evidence").innerText()).includes("<img src=x onerror=alert(1)>"));
        const desktop = await page.locator(".evidence-columns").evaluate(element =>
            [...element.children].map(child => ({ x: child.offsetLeft, y: child.offsetTop })));
        assert.equal(desktop[0].y, desktop[1].y, "Desktop voices must sit alongside each other");
        assert.ok(desktop[1].x > desktop[0].x);
        await page.setViewportSize({ width: 390, height: 844 });
        const mobile = await page.locator(".evidence-columns").evaluate(element =>
            [...element.children].map(child => ({ x: child.offsetLeft, y: child.offsetTop })));
        assert.equal(mobile[0].x, mobile[1].x);
        assert.ok(mobile[1].y > mobile[0].y, "Mobile voices must stack");
        assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
        await page.getByRole("button", { name: /Face Krampus/ }).click();
        await page.getByText("Cached GitHub evidence", { exact: false }).waitFor();
        assert.equal(githubRequests, 1, "Santa must reuse the fetched sample");
        await context.setOffline(true);
        await page.getByRole("button", { name: /Try a demo sinner/ }).click();
        await page.locator(".report-provenance").filter({ hasText: "Canned demo verdict" }).waitFor();
        assert.equal(await page.locator(".santa-card").count(), 3);
        assert.equal(await page.locator(".santa-card .commit-message").first().innerText(),
            "“feat(sleigh): validate delivery routes before departure”");
        assert.equal(githubRequests, 1);
        assert.equal(aiRequests, 0);
        assert.deepEqual(errors, []);
        console.log(JSON.stringify({ santa: "correct-best-three-local-comments", desktop: "alongside",
            mobile: "390px-stacked-no-overflow", injection: "plain-text", demo: "zero-network",
            githubRequests, aiRequests, browserErrors: errors.length }));
    } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
