# Naughty Commits

**[Open the live app](https://petronivs.github.io/naughty-commits/)** — let Krampus
audit your public GitHub commit messages. No account or API key required.
Try the clearly fictional demo; install the PWA to revisit it offline after the
first successful online load.

**Random GitHub user** draws a real public account and fills the username only.
It never starts an audit or AI request: choose **Face Krampus** when ready.
No GitHub sign-in is needed. A draw can have no public commits; rate limits and
offline errors preserve your previous name and verdict. The bounded account
sample is not uniform across all GitHub users.

Four Squad specialists built this static .NET 10 Blazor WebAssembly app:
Lead froze the contracts, Frontend built the verdict experience, Services built
GitHub retrieval and deterministic scoring, and Quality & Deploy covered tests,
offline support and GitHub Pages delivery. No backend or external asset CDN.

## Run locally

Install the SDK selected by `global.json` (10.0.115), then:

```sh
dotnet build NaughtyCommits.csproj
dotnet run --project NaughtyCommits.csproj -- --urls http://localhost:5173 --pathbase=/naughty-commits
# Browse http://localhost:5173/naughty-commits/
dotnet test tests/NaughtyCommits.Tests/NaughtyCommits.Tests.csproj
dotnet publish NaughtyCommits.csproj -c Release -o artifacts/publish
```

GitHub Actions publishes `artifacts/publish/wwwroot` to Pages on pushes to main.
The source base path and service worker target `/naughty-commits/`. Published
fingerprinted assets are never patched; only `index.html` is copied to `404.html`.
The development worker deliberately does not enable offline caching.

### Browser smoke test

The optional Playwright check exercises the live demo, desktop/mobile layout,
offline reload and deep navigation, callback cleanup, and a real no-key audit.

```sh
npm install --prefix artifacts/browser --no-save playwright
PLAYWRIGHT_BROWSERS_PATH="$PWD/artifacts/browsers" artifacts/browser/node_modules/.bin/playwright install chromium
mkdir -p artifacts/browser-runtime
TMPDIR="$PWD/artifacts/browser-runtime" PLAYWRIGHT_BROWSERS_PATH="$PWD/artifacts/browsers" REQUIRE_REAL_DATA=1 node tests/browser-smoke.cjs
```

Set `APP_URL` to test another published instance with the same base path.
`REQUIRE_REAL_DATA=1` requires GitHub success; omit it to permit a typed rate-limit
or offline error. Browser artifacts/screenshots stay in ignored `artifacts/`.

For the mocked AI activation/cache regression (no real credentials or API calls):

```sh
TMPDIR="$PWD/artifacts/browser-runtime" PLAYWRIGHT_BROWSERS_PATH="$PWD/artifacts/browsers" node tests/browser-ai-regression.cjs
```

For the mocked random-user picker check (keyboard/focus, desktop/mobile,
no automatic audit/AI, preserved input/verdict on errors and offline demo):

```sh
APP_URL=https://petronivs.github.io/naughty-commits/ TMPDIR="$PWD/artifacts/browser-runtime" PLAYWRIGHT_BROWSERS_PATH="$PWD/artifacts/browsers" node tests/browser-random-user.cjs
```

Release verification: 123 unit cases and Release publish pass. The random-user
and AI regression browsers use intercepted endpoints, not live inference.
Headless Chromium
verified a real public GitHub audit without a key, zero-network demo, mobile
layout, offline reload/navigation, callback cleanup, and no PWA installability
errors. Three authorized real-provider browser audits of the patched local build
each returned HTTP 200, three known AI comments, no local fallbacks and zero
reasoning tokens. All selected the same free model; cross-model diversity has
not been verified.
A real OAuth exchange and OS-level app installation have not been verified.

### Optional authorized live AI check

The original free-router failure returned HTTP 200 but exhausted its 450-token
budget on reasoning, leaving no visible JSON. Requests now explicitly disable
optional reasoning (`reasoning.enabled=false`, `exclude=true`), require supported
parameters (`provider.require_parameters=true`), and request strict JSON schema
with the supplied commit IDs as the only allowed IDs.

The initial budget is 2,048 tokens. Truncation or malformed JSON permits one
compact corrective attempt with 4,096 tokens: at most two requests total,
sharing one 25-second deadline. HTTP errors, network failures and timeouts are
not retried. Exhaustion has a specific safe fallback notice rather than being
silently presented as a live roast. Provider capacity, mandatory reasoning or
unsupported structured output can still cause local fallback; only free models
are requested, and no paid fallback is used.

Only with explicit authorization, populate the gitignored root
`openrouter.test.local.json` using the `apiKey`, optional `model` (free models
only), and optional public `username` fields. Never put this file in `wwwroot`,
commit it, or print its contents. The opt-in harness reads credentials directly
into memory, disables debug logging and emits only sanitized status/counts;
it creates no screenshots or traces. It is not run by the deployment workflow.
This command makes a real provider request:

```sh
TMPDIR="$PWD/artifacts/browser-runtime" PLAYWRIGHT_BROWSERS_PATH="$PWD/artifacts/browsers" MAX_INFERENCE_ATTEMPTS=1 node tests/live-ai-check.cjs
```

Set `APP_URL` to target a separately published patched build. Browser/runtime
prerequisites are the same as the smoke tests above. No live key belongs in
command arguments or environment variables.

## Privacy and limits

- GitHub requests are public and unauthenticated: latest 50 matching commits,
  with a fallback limited to three recently pushed public repositories. Search
  indexing, empty histories, network failures and public API rate limits apply.
- Deterministic local scoring is entertainment, not a judgment of developer
  quality. Merge commits are excluded and author-local time is preserved.
  Each commit starts at 10: vague wording +25, under ten characters +20,
  consecutive near-duplicate +20, CAPS +15, profanity +20, local midnight–04:59
  +10, descriptive subject −15, conventional prefix −10. Only first lines count.
  Per-commit scores are clamped to 0–100, then averaged and rounded away from
  zero at midpoints. Worst-three ties preserve input order.
- Optional AI sends at most three selected public commit messages, repository-
  qualified commit IDs, scores and rule reasons to **OpenRouter**. Enable it only if comfortable with OpenRouter and
  the selected model provider receiving that data. Without AI, a built-in roast
  is available. The fictional demo never needs network/API credentials.
- OpenRouter sign-in is optional PKCE OAuth, not GitHub login. A pasted or OAuth
  API key is stored in browser `sessionStorage` only, not localStorage or source.
  Settings and credentials use tab-scoped sessionStorage; report caching is
  in memory and resets on page reload. Closing the tab ends its credential
  session; clearing the key disconnects it. Browser storage restrictions
  can prevent sign-in. Only `openrouter/free` and `:free` model IDs are accepted;
  provider quotas and availability still apply.
- **Save key & enable AI** stores the key and enables subsequent real AI audits;
  it does not validate the key or send evidence immediately. “Key stored” is not
  proof of a successful AI request. Run the username again: cached GitHub
  evidence is reused but the verdict is regenerated using current settings.
  The result labels live AI versus local fallback comments. Provider rejection,
  rate limits, timeouts and invalid responses show actionable local-fallback
  notices; **Retry AI using cached GitHub evidence** retries without refetching
  GitHub. Disconnecting clears the key and disables AI. A stored key never
  changes the zero-network fictional demo.
- The PWA caches app/runtime files, not GitHub/OpenRouter API responses or auth
  callbacks. Offline mode supports the fictional demo, not fresh GitHub audits.
