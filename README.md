# Naughty Commits

**[Open the live app](https://petronivs.github.io/naughty-commits/)** — let Krampus
audit your public GitHub commit messages. No account or API key required.
Try the clearly fictional demo; install the PWA to revisit it offline after the
first successful online load.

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

## Privacy and limits

- GitHub requests are public and unauthenticated: latest 50 matching commits,
  with a fallback limited to three recently pushed public repositories. Search
  indexing, empty histories, network failures and public API rate limits apply.
- Deterministic local scoring is entertainment, not a judgment of developer
  quality. Merge commits are excluded and author-local time is preserved.
- Optional AI sends the username and at most three selected public commit
  messages to **OpenRouter**. Enable it only if comfortable with OpenRouter and
  the selected model provider receiving that data. Without AI, a built-in roast
  is available. The fictional demo never needs network/API credentials.
- OpenRouter sign-in is optional PKCE OAuth, not GitHub login. A pasted or OAuth
  API key is stored in browser `sessionStorage` only, not localStorage or source.
  Settings/reports are session-scoped. Closing the browser session removes its
  credentials; clearing the key disconnects it. Browser storage restrictions
  can prevent sign-in. Only `openrouter/free` and `:free` model IDs are accepted;
  provider quotas and availability still apply.
- The PWA caches app/runtime files, not GitHub/OpenRouter API responses or auth
  callbacks. Offline mode supports the fictional demo, not fresh GitHub audits.
