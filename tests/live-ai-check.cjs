// Opt-in: credentials remain memory-only. No provider text, traces, HAR or screenshots.
delete process.env.DEBUG;
delete process.env.PWDEBUG;
const fs = require("node:fs");
const { chromium } = require("../artifacts/browser/node_modules/playwright");
const endpoint = "https://openrouter.ai/api/v1/chat/completions";
let browser, stage = "configuration";
(async () => {
    const config = JSON.parse(fs.readFileSync("openrouter.test.local.json", "utf8"));
    fs.chmodSync("openrouter.test.local.json", 0o600);
    if (typeof config.apiKey !== "string" || !config.apiKey.trim()) throw new Error();
    const model = config.model || "openrouter/free";
    if (typeof model !== "string" || /\s/.test(model) ||
        !(model === "openrouter/free" || model.length > 5 && model.endsWith(":free"))) throw new Error();
    const username = config.username || "petronivs";
    if (!/^[A-Za-z0-9][A-Za-z0-9-]{0,38}$/.test(username)) throw new Error();
    browser = await chromium.launch({ headless: true, args: ["--no-sandbox"] });
    const context = await browser.newContext({ reducedMotion: "reduce", serviceWorkers: "block" });
    const page = await context.newPage();
    let attempts = 0, invalidRequest = false;
    const responses = [];
    await context.route("https://openrouter.ai/**", async route => {
        const request = route.request();
        if (request.url() === endpoint && request.method() === "OPTIONS") return route.continue();
        if (request.url() !== endpoint || request.method() !== "POST" || ++attempts > 2) return route.abort();
        try {
            const body = request.postDataJSON();
            const data = JSON.parse(body.messages[1].content);
            const ids = data.commits.map(c => c.commitId);
            const schema = body.response_format.json_schema;
            if (body.model !== model || body.reasoning.enabled !== false || body.reasoning.exclude !== true ||
                body.provider.require_parameters !== true || schema.strict !== true ||
                !schema.schema.required.includes("best") || ids.length > 6 || new Set(ids).size !== ids.length ||
                !data.worstCommitIds.every(id => ids.includes(id)) || !data.bestCommitIds.every(id => ids.includes(id)))
                throw new Error();
        } catch { invalidRequest = true; return route.abort(); }
        return route.continue();
    });
    page.on("response", async response => {
        if (response.url() !== endpoint || response.request().method() !== "POST") return;
        const summary = { status: response.status(), requestedModel: model };
        responses.push(summary);
        try {
            const body = await response.json();
            const selected = body.model;
            summary.selectedModel = typeof selected === "string" && selected.length < 160 &&
                /^[a-z0-9][a-z0-9._-]*\/[a-z0-9._:/-]+$/i.test(selected) && !selected.includes(config.apiKey)
                ? selected : "unavailable";
            const finish = body.choices?.[0]?.finish_reason;
            summary.finishReason = ["stop", "length", "content_filter", "error", "tool_calls"].includes(finish) ? finish : "unknown";
        } catch { summary.finishReason = "unavailable"; }
    });
    stage = "page";
    await page.goto(process.env.APP_URL || "https://petronivs.github.io/naughty-commits/", { timeout: 45000 });
    await page.getByRole("button", { name: /Try a demo sinner/ }).waitFor({ timeout: 45000 });
    await page.locator("details.settings").evaluate(element => { element.open = true; });
    stage = "settings";
    await page.locator("#api-key").fill(config.apiKey.trim());
    await page.getByRole("button", { name: "Save key & enable AI", exact: true }).click();
    await page.waitForFunction(() => document.querySelector("#api-key")?.value === "" && !document.querySelector("#api-key")?.disabled);
    await page.locator("#ai-model").fill(model);
    await page.getByRole("button", { name: "Save preferences", exact: true }).click();
    await page.waitForFunction(() => !document.querySelector("#ai-model")?.disabled);
    await page.locator("#username").fill(username);
    stage = "audit";
    await page.getByRole("button", { name: /Face Krampus/ }).click();
    await page.waitForFunction(() => document.querySelector("#verdict-title") || document.querySelector('[role="alert"]'), null, { timeout: 65000 });
    const worstAi = await page.locator(".krampus-evidence").getByText("Live AI comment", { exact: true }).count();
    const bestAi = await page.locator(".santa-evidence").getByText("Live AI Santa comment", { exact: true }).count();
    const worstLocal = await page.getByText("Local rules-based comment", { exact: true }).count();
    const bestLocal = await page.getByText("Local rules-based Santa comment", { exact: true }).count();
    const words = async selector => (await page.locator(selector).allTextContents())
        .join(" ").replace(/↳/g, "").trim().split(/\s+/).filter(Boolean).length;
    const krampusWords = await words(".roast,.krampus-comment,.penance p");
    const santaWords = await words(".santa-comment");
    const cards = await page.locator(".commit-card").count();
    const scores = await page.locator(".commit-score[aria-label^='Naughty score:']").count();
    const pass = !invalidRequest && attempts >= 1 && attempts <= 2 && worstAi === 3 && bestAi === 3 &&
        worstLocal === 0 && bestLocal === 0 && cards === scores && krampusWords < 120 && santaWords <= 60;
    console.log(JSON.stringify({ pass, inferenceAttempts: attempts, responses, worstAi, bestAi, worstLocal, bestLocal }));
    if (!pass) process.exitCode = 1;
})().catch(() => {
    console.log(JSON.stringify({ failed: true, stage, reason: "sanitized-live-check-failure" }));
    process.exitCode = 1;
}).finally(async () => { if (browser) await browser.close(); });
