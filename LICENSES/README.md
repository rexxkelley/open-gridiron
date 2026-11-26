# OpenGridiron Licensing Boundaries (Bootstrap Placeholder)

This directory defines the layered licensing boundaries established in `docs/MASTER_PLAN.md` (ADR-015) and `AGENTS.md`.

## Planned License Boundaries

| Scope | Path(s) | Intended License | Status |
|---|---|---|---|
| Simulation & SDK core | `src/OpenGridiron.Contracts/`, `src/OpenGridiron.Simulation/`, `src/OpenGridiron.Cli/`, `tests/` | `Apache-2.0` | Ratified in ADR-015; canonical `LICENSE` text pending founder approval |
| Official Godot desktop client | `src/OpenGridiron.Client/` | `GPL-3.0-only` (provisional) | **Pending founder decision**: `GPL-3.0-only` vs `GPL-3.0-or-later` |
| Original art and documentation | `docs/`, future `content/assets/` | `CC-BY-4.0` | Ratified in ADR-015; canonical text pending founder approval |

## Dependency Boundary Rule

- `OpenGridiron.Contracts`, `OpenGridiron.Simulation`, `OpenGridiron.Cli`, and `OpenGridiron.Tests` **must never** reference `OpenGridiron.Client` or any `GodotSharp` / `Godot` assembly.
- `OpenGridiron.Client` may reference Apache-2.0 core projects (`OpenGridiron.Contracts`, `OpenGridiron.Simulation`).
- This boundary is enforced by automated tests in `tests/OpenGridiron.Tests/ArchitectureBoundaryTests.cs`.

## Open Founder Decisions Before External Release

1. Confirm `GPL-3.0-only` vs `GPL-3.0-or-later` for `src/OpenGridiron.Client/`.
2. Add canonical full license text files (`Apache-2.0.txt`, `GPL-3.0.txt`, `CC-BY-4.0.txt`) and root `LICENSE` summary.
3. Confirm per-tool and content/data licensing policies before creating `OpenGridiron.Tools` or distributing datasets.
4. Complete trademark clearance for the project name and future fictional team branding.
