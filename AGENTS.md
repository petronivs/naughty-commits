# Naughty Commits — instructions and local reference

## Mission
Ship a standalone .NET 10 Blazor WebAssembly PWA to GitHub Pages in a two-hour
hackathon. No backend. A working deployed demo takes precedence over completeness.
Adam Miller (@petronivs) confirmed exactly four specialists: Lead, Frontend,
Services, Quality & Deploy. Do not activate other agents or optional built-ins.
Existing unused built-in charter files are shipped framework assets, not teammates.
Do not modify `.github/agents/squad.agent.md`. No external fonts or asset CDNs.

## Build and run
SDK: `10.0.115` (`global.json`). Root project: `NaughtyCommits.csproj`;
solution: `NaughtyCommits.sln`; namespace: `NaughtyCommits`.

```sh
dotnet build NaughtyCommits.csproj
dotnet run --project NaughtyCommits.csproj -- --urls http://localhost:5173 --pathbase=/naughty-commits
dotnet publish NaughtyCommits.csproj -c Release -o artifacts/publish
```

Browse `http://localhost:5173/naughty-commits/`.
Publish output is `artifacts/publish/wwwroot`.
The source `wwwroot/index.html` base is `/naughty-commits/`; manifest/icon URLs
are relative. Quality must configure the published worker's scope and
navigation fallback in its SOURCE before publish. Never mutate fingerprinted
assets after publishing. Copying published `index.html` to `404.html` is allowed.
Adam explicitly authorized creating PUBLIC `petronivs/naughty-commits`,
initializing `main`, pushing, and configuring Pages GitHub Actions.
Only Quality & Deploy may initialize git, create the remote, commit, or push.

## Ownership (exclusive after scaffold handoff)
| Specialist | Files |
|---|---|
| Lead | `Models/*`, `Interfaces/*`, `Program.cs`, root project/solution/global.json, `App.razor`, `_Imports.razor`, `wwwroot/index.html`, `.gitignore`, `AGENTS.md`, `CLAUDE.md`, team configuration |
| Frontend | `Pages/*`, `Layout/*`, `Components/*`, `wwwroot/css/app.css`, `wwwroot/js/ui.js` |
| Services | ALL `Services/*` implementations, optionally `wwwroot/js/auth.js` |
| Quality & Deploy | `tests/*`, `.github/workflows/*`, `README.md`, `wwwroot/manifest.webmanifest`, icons, `wwwroot/service-worker*` |

Do not edit another owner's files without explicit transfer. Shared worktree:
never stash, reset, restore, clean, or remove peers' files. No nested delegation.
Services owns replacing the intentionally incomplete offline `BootstrapServices`
in `Services/ServiceCollectionExtensions.cs`. All scaffold files are handed off
to the owners above after Lead's baseline verification.

## Frozen shared contracts
Authoritative source: `Models/AuditModels.cs` (`NaughtyCommits.Models`) and
`Interfaces/IAuditServices.cs` (`NaughtyCommits.Interfaces`). Change only by Lead
coordination. Records use positional constructors and init properties:

```csharp
CommitRecord(string Id, string Sha, string Url, string Repository, string Message,
    DateTimeOffset AuthoredAt, IReadOnlyList<string> ParentShas)
// Computed: string FirstLine; bool IsMerge.
AuditError(AuditErrorKind Kind, string Message, DateTimeOffset? RetryAt = null)
RandomUserResult(string? Username, AuditError? Error = null)
// Computed: bool IsSuccess (nonblank Username and null Error).
CommitFetchResult(IReadOnlyList<CommitRecord> Commits, CommitSource Source, AuditError? Error = null)
// Computed: bool IsSuccess.
ScoredCommit(CommitRecord Commit, int NaughtyPoints, IReadOnlyList<string> Reasons, string Comment)
AuditScore(int Score, NaughtyRank Rank, int EvaluatedCommitCount, IReadOnlyList<ScoredCommit> WorstCommits)
// Init property: IReadOnlyList<ScoredCommit> BestCommits = [] (local Santa comments).
RoastCommitComment(string CommitId, string Comment)
RoastVerdict(string Roast, string Penance, bool IsFallback,
    IReadOnlyList<RoastCommitComment>? CommitComments = null,
    IReadOnlyList<RoastCommitComment>? BestCommitComments = null)
AuditReport(string Username, AuditScore Score, RoastVerdict Verdict, DateTimeOffset GeneratedAt, CommitSource Source)
AuditRequest(string Username, bool UseDemo = false, bool ForceRefresh = false)
AuditResult(AuditReport? Report, AuditError? Error = null, bool FromCache = false)
// Computed: bool IsSuccess.
AuthResult(bool IsSuccess, string? Error = null)
AuditSettings(bool UseAiRoast = false, string AiModel = "openrouter/free")
```

- `AuditErrorKind`: `InvalidUsername`, `UnknownUser`, `NoCommits`, `RateLimited`,
  `Offline`, `Unexpected`. Expected failures return typed results, not raw exceptions.
  Successful audit: nonnull Report, null Error. Failed audit: null Report, nonnull Error.
- `CommitSource`: `Search`, `RepositoryFallback`, `Demo`.
- `NaughtyRank`: `SuspiciouslyNice`, `LumpOfCoal`, `BirchSwitch`, `InTheSack`.
- `NaughtyRanks.FromScore(int)` maps 0–24, 25–49, 50–74, 75–100 respectively;
  `rank.DisplayName()` yields "Suspiciously Nice", "Lump of Coal", "Birch Switch",
  "In the Sack". Services must return score clamped to 0–100.
- Commit ID must be stable and repository-qualified (e.g. `owner/repo:sha`);
  repository is `owner/repo`. Retain the complete original message, parents,
  original URL, and author `DateTimeOffset` including its own offset.
- WorstCommits contains at most three nonmerge commits, with deterministic tie
  handling and a comment for each. EvaluatedCommitCount excludes merges.
- BestCommits contains up to three lowest-scoring commits from the same scoring
  pass, ascending points with stable input-order ties. It may overlap WorstCommits.
  Its ScoredCommit clones have separate local Santa comments based only on rule
  evidence. Both card lists display their original C# NaughtyPoints/100.
- `IRoastService` receives worst and best targets (up to three each), deduplicated
  into at most six input records within the existing 15-record ceiling.
  Santa uses the SAME OpenRouter request, with separate role-specific ID schemas.
  Optional verdict `CommitComments` maps AI comments by stable `CommitId` to
  those known input commits only. Services drops unknown/duplicate IDs; Frontend
  uses a matching verdict comment or falls back to `ScoredCommit.Comment`.
  Optional `BestCommitComments` analogously maps Santa comments only to known best
  IDs; missing/invalid comments retain per-card labeled local Santa fallbacks.
- `AuditSettings.AiModel` defaults to `openrouter/free`; constructor and init
  reject anything except that exact ID or a nonblank ID ending in `:free`.
  There is no configurable endpoint. Services must send inference only to
  `https://openrouter.ai/api/v1/chat/completions`, never a user-supplied URL.

All async methods accept trailing optional
`CancellationToken cancellationToken = default`:

| Interface | Methods (return type followed by signature) |
|---|---|
| `IGitHubCommitService` | `Task<CommitFetchResult> GetCommitsAsync(string username, CancellationToken cancellationToken = default)`; `Task<RandomUserResult> GetRandomUserAsync(CancellationToken cancellationToken = default)` |
| `ICommitScoringService` | `AuditScore Score(IReadOnlyList<CommitRecord> commits)` |
| `IRoastService` | `Task<RoastVerdict> RoastAsync(string username, AuditScore score, CancellationToken cancellationToken = default)` |
| `IAuthSettingsService` | `Task<AuditSettings> GetSettingsAsync(...)`; `Task SaveSettingsAsync(AuditSettings settings, ...)`; `Task<string?> GetApiKeyAsync(...)`; `Task SetApiKeyAsync(string? apiKey, ...)`; `Task<AuthResult> StartSignInAsync(...)`; `Task<AuthResult> CompleteSignInAsync(...)` |
| `IAuditCache` | `Task<AuditReport?> GetAsync(string username, bool useDemo, ...)`; `Task SetAsync(AuditReport report, bool useDemo, ...)`; `Task ClearAsync(...)` |
| `IAuditService` | `Task<AuditResult> AuditAsync(AuditRequest request, CancellationToken cancellationToken = default)` |
| `IDemoAuditService` | `Task<AuditReport> GetReportAsync(string username, CancellationToken cancellationToken = default)` |

DI: `Program.cs` registers scoped `HttpClient` with app base address, then calls
`builder.Services.AddNaughtyCommitsServices()` from `NaughtyCommits.Services`.
Services must preserve that extension and register all seven interfaces scoped.
Frontend should inject `IAuditService`, `IAuthSettingsService`, and
`IGitHubCommitService` for username-only random discovery; no concrete service
dependency. Models/interfaces are imported into Razor globally.
Services and Frontend dynamically import ES modules via `IJSRuntime`:
`import("./js/auth.js")` and `import("./js/ui.js")`, respectively. Export module
functions rather than relying on globals; no index script tags are required.
Preserve the source index base path `/naughty-commits/`.

## Behavior requirements for owners
- GitHub: public commit search by author username, newest first, latest 50.
  Fallback to at most three recently pushed public repositories; never use events.
  Distinguish unknown user, no commits, rate limit, and offline.
  Use GitHub absolute API URLs: injected HttpClient's base is the app, not GitHub.
  Random user discovery makes one public `/users?since=...&per_page=20` request,
  selecting a valid `User` login only. It fills the input without auditing or AI;
  empty samples return a typed error. It is not a uniform sample of all GitHub users.
- C# scoring must be deterministic, skip merges, and inspect first message line.
  Naughty: vague fix/wip/stuff/asdf, fewer than 10 chars, near-duplicate consecutive
  messages, CAPS, swear words, author-local hour 0–4 inclusive.
  Nice: descriptive/conventional messages. Use `AuthoredAt.Hour`, not UTC hour.
  Ordering and tie handling must be explicitly tested.
- Roast must always have a built-in no-key fallback verdict and penance.
  Optional AI must never make the core audit fail. No keys required for demo.
- Demo uses fictional commits and a canned verdict, with ZERO network calls.
- Cache audit reports for the browser session, case-insensitive username keys,
  separate demo/live entries; `ForceRefresh` bypasses reads.
- Auth is optional OpenRouter PKCE, NOT GitHub authentication. GitHub calls remain
  public/unauthenticated. The OpenRouter key is stored only in `sessionStorage`,
  never localStorage, source/config/telemetry, audit cache, or URLs. A null/blank
  `SetApiKeyAsync` clears it. Never read `.env` or key material. No committed secrets.
  `StartSignInAsync` creates an S256 challenge, stores its verifier in
  sessionStorage BEFORE redirecting to `https://openrouter.ai/auth`, and returns
  success when navigation is initiated; it must not claim authentication complete.
  `CompleteSignInAsync` reads the current navigation URI (no arguments), exchanges
  the callback code at `https://openrouter.ai/api/v1/auth/keys` using the surviving
  verifier, stores the key, and consumes/clears the verifier. Remove callback code
  and auth error parameters from the URL with history replacement even on failure,
  retaining the app base path. No code means success/no-op. Expected PKCE/storage/
  provider failures return `AuthResult(false, safeMessage)`, never secrets.
  Frontend calls completion once on startup and renders Error on failure;
  success has null Error. Cancellation propagates normally.
  Cancellation should propagate normally, not be misclassified as offline.
- UI: username form, loading state, accessible typed errors/retry, 0–100 score,
  rank, roast, three worst commits/comments, penance, demo option.

## Local memory and reference index
- Local integration credentials: `openrouter.test.local.json` at the project root,
  outside `wwwroot`, gitignored and excluded from project inputs. The user may
  populate `apiKey` for authorized OpenRouter testing; `model` defaults to
  `openrouter/free` and `username` selects the public GitHub account. Test code may
  load this file directly, but never display its contents, echo the key, include
  it in tool arguments or logs, copy it into browser assets, or commit it.
- Team: `.squad/team.md`; routing/ownership: `.squad/routing.md`.
- Own charter: `.squad/agents/{lead,frontend,services,quality-deploy}/charter.md`.
- Shared decisions: `.squad/decisions.md`; propose new decisions in
  `.squad/decisions/inbox/{owner}-{slug}.md` (do not overwrite shared decisions).
- Casting is maintained by supported `node .squad/squad.mjs cast --name NAME
  --role ROLE`, which atomically updates registry/history and commit marker.
  Do not hand-edit `.squad/casting/registry.json` or `history.json`.
- Bootstrap decision/handoff: `.squad/decisions/inbox/lead-bootstrap-contracts.md`.
- No model overrides requested. No additional specialists authorized.

## Concise next prompts
- Frontend: "Implement owned UI using IAuditService/IAuthSettingsService and frozen
  Models; loading/errors/demo/results, responsive accessible styling, no service edits."
- Services: "Replace BootstrapServices behind AddNaughtyCommitsServices; implement
  frozen interfaces, deterministic scoring, GitHub search/fallback, session cache,
  no-key roast and zero-network fictional demo. Own all Services/*."
- Quality & Deploy: "Add targeted contract/scoring/demo tests and README; configure
  source worker scope/fallback, manifest/icons and Pages workflow. Publish without
  postpublish hashed-asset changes; verify /naughty-commits/ and offline navigation."
