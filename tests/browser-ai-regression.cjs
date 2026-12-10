const assert = require("node:assert/strict");
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || "../artifacts/browser/node_modules/playwright");

(async () => {
    const base = process.env.APP_URL || "https://petronivs.github.io/naughty-commits/";
    const browser = await chromium.launch({ headless: true, args: ["--no-sandbox"] });
    const context = await browser.newContext({ reducedMotion: "reduce", serviceWorkers: "block" });
    const page = await context.newPage();
    const errors = [];
    let githubRequests = 0;
    let aiRequests = 0;
    const placeholder = "test-only-placeholder-not-a-real-key";
    const headers = {
        "access-control-allow-origin": "*",
        "access-control-allow-methods": "GET, POST, OPTIONS",
        "access-control-allow-headers": "*"
    };
    const commits = ["fix", "UPDATE ROUTES", "Document retry behavior for failed winter parcel deliveries"]
        .map((message, index) => ({
            sha: `commit${index}`, html_url: `https://github.com/test/repo/commit/commit${index}`,
            repository: { full_name: "test/repo" }, parents: [{ sha: "parent" }],
            commit: { message, author: { date: "2026-12-09T12:00:00-06:00" } }
        }));
    page.on("pageerror", error => errors.push(error.message));
    await context.route("https://api.github.com/**", async route => {
        if (route.request().method() === "OPTIONS")
            return route.fulfill({ status: 204, headers });
        githubRequests++;
        assert.ok(route.request().url().includes("/search/commits?"), "Unexpected GitHub endpoint");
        return route.fulfill({ status: 200, headers, json: { items: commits } });
    });
    await context.route("https://openrouter.ai/**", async route => {
        const request = route.request();
        if (request.method() === "OPTIONS") return route.fulfill({ status: 204, headers });
        aiRequests++;
        assert.equal(request.url(), "https://openrouter.ai/api/v1/chat/completions");
        assert.equal(request.headers().authorization, `Bearer ${placeholder}`);
        const body = request.postDataJSON();
        assert.equal(body.model, "openrouter/free");
        assert.equal(body.max_tokens, 2048);
        assert.deepEqual(body.reasoning, { enabled: false, exclude: true });
        assert.deepEqual(body.provider, { require_parameters: true });
        assert.equal(body.response_format.type, "json_schema");
        assert.equal(body.response_format.json_schema.strict, true);
        assert.ok(!body.messages[1].content.includes(placeholder), "Key must not enter prompt data");
        const evidence = JSON.parse(body.messages[1].content).commits;
        assert.equal(evidence.length, 3);
        assert.deepEqual(evidence.map(commit => commit.commitId).sort(),
            ["test/repo:commit0", "test/repo:commit1", "test/repo:commit2"]);
        const schema = body.response_format.json_schema.schema;
        const targets = JSON.parse(body.messages[1].content);
        assert.deepEqual(schema.properties.best.items.properties.commitId.enum, targets.bestCommitIds);
        assert.equal(schema.properties.best.minItems, 3);
        assert.ok(schema.required.includes("best"));
        assert.deepEqual(schema.properties.worst.items.properties.commitId.enum.slice().sort(),
            evidence.map(commit => commit.commitId).sort());
        assert.equal(schema.properties.worst.minItems, evidence.length);
        assert.equal(schema.properties.worst.maxItems, evidence.length);
        if (aiRequests === 2) return route.fulfill({ status: 401, headers, json: { error: "Rejected" } });
        const worst = (aiRequests === 3 ? evidence.slice(0, 1) : evidence)
            .map((commit, index) => ({ commitId: commit.commitId, comment: `Mock oracle evidence number ${index + 1}.` }));
        const best = (aiRequests === 3 ? targets.bestCommitIds.slice(0, 1) : targets.bestCommitIds)
            .map((commitId, index) => ({ commitId, comment: `Santa appreciates parcel label ${index + 1}.` }));
        if (aiRequests === 3) best.push({ commitId: "unknown", comment: "Not evidence." },
            { commitId: best[0].commitId, comment: "Duplicate." });
        const content = JSON.stringify({ roast: "Mock oracle has inspected these parcels.", penance: "Label the next delivery clearly.", worst,
            ...(aiRequests === 4 ? {} : { best }) });
        return route.fulfill({ status: 200, headers, json: { choices: [{ message: { content } }] } });
    });
    try {
        assert.equal((await page.goto(base)).status(), 200);
        await page.locator("#username").fill("testuser");
        await page.getByRole("button", { name: /Face Krampus/ }).click();
        await page.locator("#verdict-title").waitFor();
        assert.match(await page.locator(".report-provenance").innerText(), /Built-in template roast/);
        assert.equal(githubRequests, 1);
        assert.equal(aiRequests, 0);
        assert.equal(new Set(await page.locator(".krampus-comment").allTextContents()).size, 3,
            "Local fallback comments must describe the individual commit");
        await page.locator(".settings summary").click();
        await page.locator("#api-key").fill(placeholder);
        await page.getByRole("button", { name: "Save key & enable AI", exact: true }).click();
        await page.getByText("Key stored · AI enabled", { exact: true }).waitFor();
        assert.ok(await page.locator("#use-ai").isChecked());
        assert.match(await page.locator(".settings-content .notice").innerText(), /not yet validated/);
        assert.equal(aiRequests, 0, "Saving a key must not imply a verified AI response");
        await page.getByRole("button", { name: /Face Krampus/ }).click();
        await page.getByText("Live AI roast via OpenRouter", { exact: false }).waitFor();
        assert.equal(githubRequests, 1, "Same-user rerun must reuse cached GitHub evidence");
        assert.equal(aiRequests, 1);
        assert.equal(await page.getByText("Live AI comment", { exact: true }).count(), 3);
        assert.equal(await page.locator(".santa-evidence").getByText("Live AI Santa comment", { exact: true }).count(), 3);
        assert.equal(await page.locator(".santa-evidence").getByText("Local rules-based Santa comment", { exact: true }).count(), 0);
        assert.deepEqual(await page.locator(".krampus-evidence .commit-score").allTextContents(),
            ["Naughty score: 55/100", "Naughty score: 25/100", "Naughty score: 0/100"]);
        assert.deepEqual(await page.locator(".santa-evidence .commit-score").allTextContents(),
            ["Naughty score: 0/100", "Naughty score: 25/100", "Naughty score: 55/100"]);
        assert.equal(await page.locator(".commit-score[aria-label^='Naughty score:']").count(), 6);
        assert.match(await page.locator(".verdict-topline").innerText(), /Cached GitHub evidence/);
        await page.getByRole("button", { name: /Face Krampus/ }).click();
        await page.getByRole("button", { name: "Retry AI using cached GitHub evidence", exact: true }).waitFor();
        assert.match(await page.locator(".roast").innerText(), /HTTP 401.*Replace or reconnect/);
        assert.match(await page.locator(".report-provenance").innerText(), /Built-in template roast/);
        assert.equal(githubRequests, 1);
        assert.equal(aiRequests, 2);
        await page.getByRole("button", { name: "Retry AI using cached GitHub evidence", exact: true }).click();
        await page.getByText("AI comments: Krampus 1/3; Santa 1/3. Others are local.", { exact: true }).waitFor();
        assert.equal(await page.getByText("Live AI comment", { exact: true }).count(), 1);
        assert.equal(await page.getByText("Local rules-based comment", { exact: true }).count(), 2);
        assert.equal(await page.getByText("Live AI Santa comment", { exact: true }).count(), 1);
        assert.equal(await page.getByText("Local rules-based Santa comment", { exact: true }).count(), 2);
        assert.equal(githubRequests, 1);
        assert.equal(aiRequests, 3);
        await page.getByRole("button", { name: /Face Krampus/ }).click();
        await page.getByText("AI comments: Krampus 3/3; Santa 0/3. Others are local.", { exact: true }).waitFor();
        assert.equal(await page.getByText("Live AI comment", { exact: true }).count(), 3);
        assert.equal(await page.getByText("Live AI Santa comment", { exact: true }).count(), 0);
        assert.equal(await page.getByText("Local rules-based Santa comment", { exact: true }).count(), 3);
        assert.equal(githubRequests, 1);
        assert.equal(aiRequests, 4);
        await context.setOffline(true);
        await page.getByRole("button", { name: /Try a demo sinner/ }).click();
        await page.locator(".report-provenance").filter({ hasText: "Canned demo verdict" }).waitFor();
        assert.equal(githubRequests, 1);
        assert.equal(aiRequests, 4, "Demo with an enabled stored key must remain zero-network");
        await context.setOffline(false);
        await page.getByRole("button", { name: "Disconnect & disable AI", exact: true }).click();
        await page.getByText("No key required", { exact: true }).waitFor();
        assert.ok(await page.evaluate(() => sessionStorage.getItem("naughty-commits.openrouter.key") === null));
        assert.deepEqual(errors, []);
        console.log(JSON.stringify({ mockedAi: "save-enables-same-user-rerun", githubRequests, aiRequests,
            outcomes: ["success", "actionable-401", "partial-comments-labeled", "missing-best-local-fallback"], enabledKeyOfflineDemo: "zero-network",
            disconnect: "key-cleared", browserErrors: errors.length }));
    } finally {
        await browser.close();
    }
})().catch(error => { console.error(error); process.exitCode = 1; });
