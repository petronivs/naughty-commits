# Work Routing

Exactly four specialists; do not spawn Scribe, Ralph, Rai, Fact Checker, or other
agents. Lead coordinates integration and records decisions without extra agents.

## Routing Table

| Work Type | Route To | Examples |
|---|---|---|
| Architecture and contracts | Lead | Models, Interfaces, startup, project/solution, App/imports, source index, instructions, team config |
| UI | Frontend | Pages, Layout, Components, app.css, js/ui.js |
| Browser services | Services | All Services implementations, optional js/auth.js |
| Verification and release | Quality & Deploy | tests, workflows, README, manifest/icons, service-worker files |

Full paths and contract reference: root `AGENTS.md`.
Handoff freezes exclusive ownership. Request explicit transfer before touching
another owner's files. All interface/API changes route through Lead.
Baseline delivery first; never introduce a backend or external asset CDN.
No recursive delegation or additional agents. Public repository creation and
main/Pages publication are authorized; only Quality & Deploy performs git/remote operations.
