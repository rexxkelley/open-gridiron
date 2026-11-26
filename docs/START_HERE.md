# OpenGridiron — Start here (v0.2)

## 1. Prepare Windows development environment

Install Godot 4 .NET (C#), a supported .NET SDK, Blender, Git and your chosen coding-agent host (e.g. T3 Code). Connect your existing Blender MCP integration to the session that will do asset work. The bootstrap agent verifies compatible installed versions; do not force .NET 10 if the pinned Godot toolchain fails compatibility tests. Do not manually create a Godot project; bootstrap owns this.

PowerShell checks (use the actual executable path for Godot/Blender if not on PATH):

```powershell
git --version
dotnet --info
dotnet --list-sdks
```

## 2. Extract and commit the kit

Create an empty `OpenGridiron` folder. Extract the ZIP contents directly into it (the archive contains AGENTS.md and docs/ at its root). Open that folder in T3 Code. If this is a new repository:

```powershell
git init -b main
git add AGENTS.md docs
git commit -m "docs: establish OpenGridiron development plan"
```

If Git asks for user name/email, configure your own Git identity. If a repository already exists, do not reinitialize it; add the docs to an appropriate branch and reconcile any prior edits. Publishing to GitHub is optional at this stage.

Expected layout before any coding:

```
OpenGridiron/
  AGENTS.md
  docs/
    MASTER_PLAN.md
    START_HERE.md
    ASSET_PIPELINE.md
    INITIAL_AGENT_PROMPTS.md
```

## 3. Run exactly one bootstrap agent

Use your strongest available reasoning/coding model, not several competing agents. Paste Prompt 1 from `docs/INITIAL_AGENT_PROMPTS.md` (M0-01). It establishes pinned tools, minimal solution, Godot smoke scene, CLI and tests. Do not ask it to implement the entire roadmap. Approve build results and launch the scene yourself. Ask for missing test evidence rather than advancing if the baseline does not run.

## 4. Approve contracts, then parallelize

Review [architecture](architecture.md), [shared contracts](shared-contracts.md) and the [M0 implementation handoff](milestones/M0-handoff.md) for the contract version, prerequisites, owned paths and acceptance criteria.

- First M0-02/03 (Prompt 2): single architect owns shared contracts; M0-07 CI can overlap after bootstrap, but keep file ownership separate.
- After M0-02 coordinate ADR: M0-A (Prompt 6A) technical artist can test Blender MCP and export/import conventions in a separate worktree. Use one Blender operator per scene/session. This is only a calibration mesh, not a production player.
- After M0-03 contracts: M0-04 kernel (Prompt 3), M0-05 CLI (Prompt 4), M0-06 Godot (Prompt 5), M0-08 content (Prompt 6) can use shared fixtures and isolated paths. Integrate real kernel before accepting client/CLI. M0-07 uses Prompt 6 infrastructure portion. Separate the two owners for Prompt 6.
- M0-09 independent reviewer (Prompt 7) checks all actual evidence. Founder approves integration and next milestone. Never let two agents edit shared Contracts concurrently.

## 5. First playable movement milestone

Once M0 is accepted, use the next-milestone planning prompt to split M1. In parallel, run Prompt 8 for the technical artist to create the single rigged proxy and basic locomotion clips, while the simulation agent handles movement and the presentation agent handles input/camera/animation integration. The rig is a visual experiment, not a dependency of authoritative locomotion. Review the live Godot build and replay parity before M2 passing.

The existing kit is a design specification, not a generated game. Exact tool versions, MCP features, export behavior, animation quality, performance and licensing boundaries still require actual verification. Do not advance solely because an agent reports that code compiles.
