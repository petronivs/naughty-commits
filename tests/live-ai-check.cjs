// Opt-in only: reads the gitignored local credential file directly into memory.
// Never enables screenshots, HAR, tracing, provider-body logging, or error dumps.
delete process.env.DEBUG;
delete process.env.PWDEBUG;
const fs = require("node:fs");
const { chromium } = require("../artifacts/browser/node_modules/playwright");
const endpoint = "https://openrouter.ai/api/v1/chat/completions";
let stage = "configuration";
let browser;

(async () => {
    const config = JSON.parse(fs.readFileSync("openrouter.test.local.json", "utf8"));
    fs.chmodSync("openrouter.test.local.json", 0o600);
    if (typeof config.apiKey !== "string" || !config.apiKey.trim()) throw new Error();
    const model = config.model || "openrouter/free";
    if (typeof model !== "string" || /\s/.test(model) ||
        !(model === "openrouter/free" || model.length > 5 && model.endsWith(":free"))) throw new Error();
    const username = config.username || "petronivs";
    if (!/^[A-Za-z0-9][A-Za-z0-9-]{0,38}$/.test(username)) throw new Error();
    const base = process.env.APP_URL || "https://petronivs.github.io/naughty-commits/";
    stage = "browser";
    browser = await chromium.launch({ headless: true, args: ["--no-sandbox"] });
    const context = await browser.newContext({ reducedMotion: "reduce" });
    const page = await context.newPage();
    const responses = [];
    let attempts = 0;
    const maxAttempts = Math.min(3, Math.max(1, Number(process.env.MAX_INFERENCE_ATTEMPTS) || 3));
    await page.route("https://openrouter.ai/**", async route => {
        const request = route.request();
        if (request.url() !== endpoint || request.method() !== "POST" || ++attempts > maxAttempts)
            return route.abort();
        try {
            const body = request.postDataJSON();
            if (body.model !== model) return route.abort();
        } catch { return route.abort(); }
        return route.continue();
    });
    page.on("response", async response => {
        if (response.url() !== endpoint) return;
        const summary = { status: response.status() };
        responses.push(summary);
        try {
            const request = response.request().postDataJSON();
            summary.requestedModel = request.model;
            summary.maxTokens = Number.isFinite(request.max_tokens) ? request.max_tokens : null;
            summary.reasoningEnabled = typeof request.reasoning?.enabled === "boolean" ? request.reasoning.enabled : null;
            summary.requiresParameters = request.provider?.require_parameters === true;
            summary.schemaRequested = request.response_format?.type === "json_schema";
            const data = JSON.parse(request.messages.find(message => message.role === "user").content);
            const allowed = new Set(data.commits.map(commit => commit.commitId));
            const shas = new Set(data.commits.map(commit => commit.commitId.split(":").at(-1)));
            summary.sentCommits = allowed.size;
            const envelope = await response.json();
            summary.selectedModel = typeof envelope.model === "string" && envelope.model.length < 160 &&
                /^[a-z0-9][a-z0-9._-]*\/[a-z0-9._:/-]+$/i.test(envelope.model) && !envelope.model.includes(config.apiKey)
                ? envelope.model : "unavailable";
            summary.hasError = Boolean(envelope.error);
            const choice = envelope.choices?.[0];
            const finish = choice?.finish_reason;
            summary.finishReason = ["stop", "length", "content_filter", "error", "tool_calls"].includes(finish) ? finish : "unknown";
            const content = choice?.message?.content;
            summary.contentType = typeof content;
            summary.contentIsNull = content === null;
            summary.contentIsArray = Array.isArray(content);
            summary.completionTokens = Number.isFinite(envelope.usage?.completion_tokens) ? envelope.usage.completion_tokens : null;
            summary.reasoningTokens = Number.isFinite(envelope.usage?.completion_tokens_details?.reasoning_tokens)
                ? envelope.usage.completion_tokens_details.reasoning_tokens : null;
            if (typeof content !== "string") return;
            summary.contentChars = content.length;
            summary.fenced = content.trim().startsWith("```");
            let parsed;
            try {
                parsed = JSON.parse(content.trim().replace(/^```(?:json)?\s*\n?/i, "").replace(/```\s*$/, ""));
            } catch { summary.jsonValid = false; return; }
            summary.jsonValid = true;
            summary.roastString = typeof parsed.roast === "string";
            summary.penanceString = typeof parsed.penance === "string";
            summary.worstArray = Array.isArray(parsed.worst);
            if (!summary.worstArray) return;
            summary.worstCount = parsed.worst.length;
            summary.exactKnownIds = parsed.worst.filter(commit => allowed.has(commit?.commitId)).length;
            summary.shaOnlyIds = parsed.worst.filter(commit => shas.has(commit?.commitId)).length;
            summary.knownAlternateIdFields = parsed.worst.filter(commit =>
                allowed.has(commit?.commit_id) || allowed.has(commit?.id)).length;
            summary.commentStrings = parsed.worst.filter(commit => typeof commit?.comment === "string").length;
        } catch { summary.shapeUnreadable = true; }
    });
    stage = "deployed-page";
    const navigation = await page.goto(base, { timeout: 45000 });
    await page.getByRole("button", { name: /Try a demo sinner/ }).waitFor({ timeout: 45000 });
    const saveButton = page.getByRole("button", { name: /Save key/ });
    await page.locator("details.settings").evaluate(element => { element.open = true; });
    stage = "explicit-key-consent";
    const explicitEnableConsent = /enable AI/i.test(await saveButton.innerText());
    if (!explicitEnableConsent) {
        console.log(JSON.stringify({ navigationStatus: navigation.status(), explicitEnableConsent: false,
            reason: "deployed-app-predates-explicit-enable-fix", inferenceAttempts: 0 }));
        return;
    }
    await page.locator("#api-key").fill(config.apiKey.trim());
    await saveButton.click();
    await page.waitForFunction(() => document.querySelector("#api-key")?.value === "" &&
        !document.querySelector("#api-key")?.disabled);
    await page.locator("#ai-model").fill(model);
    await page.getByRole("button", { name: "Save preferences", exact: true }).click();
    await page.waitForFunction(() => !document.querySelector("#ai-model")?.disabled);
    const aiEnabled = await page.locator("#use-ai").isChecked();
    await page.locator("#username").fill(username);
    stage = "live-audit";
    await page.getByRole("button", { name: /Face Krampus/ }).click();
    await page.waitForFunction(() => document.querySelector("#verdict-title") || document.querySelector('[role="alert"]'),
        { timeout: 65000 });
    await page.waitForTimeout(500);
    const prose = await page.locator(".roast").textContent().catch(() => "");
    const comments = await page.locator(".krampus-evidence .commit-card > .fine-print").allTextContents();
    const provenance = await page.locator(".report-provenance").innerText().catch(() => "");
    const penance = await page.locator(".penance p").textContent().catch(() => "");
    const spokenComments = await page.locator(".krampus-comment").allTextContents();
    const voiceWords = [prose, penance, ...spokenComments.map(comment => comment.replace(/^↳\s*/, ""))]
        .join(" ").trim().split(/\s+/).filter(Boolean).length;
    console.log(JSON.stringify({
        navigationStatus: navigation.status(), explicitEnableConsent, aiEnabled,
        inferenceAttempts: attempts, responses,
        displayedLiveRoast: provenance.includes("Live AI roast"),
        displayedAiComments: comments.filter(comment => comment.includes("Live AI comment")).length,
        displayedLocalComments: comments.filter(comment => comment.includes("Local rules-based comment")).length,
        displayedHttpCode: prose.match(/HTTP (400|401|402|403|404|408|429|500|502|503|504)/)?.[1] || null,
        displayedTimeout: /timed out|25-second/.test(prose),
        displayedParseFailure: /invalid JSON|unreadable/.test(prose),
        displayedBudgetFailure: /output\/reasoning limit|output budget/.test(prose),
        voiceWords,
        auditError: await page.locator('[role="alert"]').count() > 0
    }));
})().catch(() => {
    console.log(JSON.stringify({ failed: true, stage, reason: "sanitized-live-check-failure" }));
    process.exitCode = 1;
}).finally(async () => { if (browser) await browser.close(); });
