# Pull request

<!-- Keep the change inside one ticket. Read AGENTS.md, docs/MASTER_PLAN.md and
docs/milestones/M0-handoff.md before opening the PR. -->

## Ticket and scope

- Ticket ID:
- Scope (what this PR does):
- Explicitly out of scope:
- Owned paths touched:

## Contract and boundary impact

- [ ] No shared contract or public API change
- [ ] Contract/API change approved by the contract owner (link the ADR or issue)
- [ ] No gameplay, rules or simulation behavior change outside the ticket
- [ ] No client/renderer authority over simulation state
- [ ] No new package, or the package is justified and reviewed for license in `LICENSES/PROVENANCE.md`

## Verification

Paste the exact commands you ran and their result. State anything you could not
run (for example Godot on Linux or hosted CI) rather than leaving it implied.

```text
dotnet build OpenGridiron.sln -c Release
dotnet test tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj -c Release
dotnet run --project src/OpenGridiron.Cli -c Release -- --smoke
```

- [ ] Build and tests pass locally on the platform I used (state the OS)
- [ ] CLI smoke marker `OPENGRIDIRON_CLI_SMOKE_OK:` printed
- [ ] `scripts/verify-architecture.ps1` passes
- [ ] `scripts/check-licenses.ps1` passes
- [ ] `dotnet format OpenGridiron.sln --verify-no-changes` passes
- [ ] Godot headless smoke run, or why it was unavailable
- [ ] Benchmarks run if a hot path changed, or why no measurement is available

## Licensing and provenance

- [ ] Original or verified-license assets only; provenance updated
- [ ] SPDX headers added to new source files
- [ ] No copied game code, official branding or unlicensed data
- [ ] Canonical license texts and pending founder decisions untouched

## Commits

- [ ] Every commit is signed off (`git commit -s`, DCO)
- [ ] No merge commits from `main` in this branch
- [ ] No generated build outputs, `.godot/` caches or local artifacts committed

## Reviewer checklist

- [ ] Meets the ticket rather than expanding scope
- [ ] State ownership, ordering and determinism are correct
- [ ] External input is validated; snapshots stay immutable
- [ ] Tests were actually executed and are not weakened
- [ ] Documentation, fixtures and provenance updated where relevant
