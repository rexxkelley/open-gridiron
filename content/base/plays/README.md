# M4/M5 playbook fixtures

Original fictional formations for the intelligence contract. The plays, names and alignments are invented
for testing and do not represent a real team or playbook. Content is CC BY 4.0 as part of the project content
set.

Defensive calls declare their `shell` so a calibration or practice driver can use the coverage family the
document was authored for. Undeclared documents keep the legacy id-based fallback.

- `cover1.defense.json` - Cover 1 Man Free: four-man rush, five man coverage defenders over the five eligible
  receivers, one deep free safety and one underneath robber.
- `cover2.defense.json` - Cover 2 Zone: four-man rush, two deep-half safeties, two flat corners, a nickel
  hook/curl defender and two underneath linebackers.
- `cover3.defense.json` - Cover 3 Sky/Buzz Zone: four-man rush, one deep-middle free safety, two outside
  deep-third corners, a rolled-down strong safety, a weak curl/flat nickel and two hook/curl linebackers.
- `cover1-blitz.defense.json` - Cover 1 five-man pressure: four linemen plus a Will linebacker rush, five man
  coverage defenders and one deep free safety.
- `cover3-blitz.defense.json` - Cover 3 sky fire zone: four linemen plus a Will linebacker rush, three deep
  defenders and three seam-curl-flat defenders.

Offensive concepts:

- `shotgun-slants.offense.json` - quick game (Slant 5 m, Curl 8 m, Dig 12 m, Streak 16 m) with a check-release
  back and five linemen in protection.
- `shotgun-levels.offense.json` - three-level in-cutting concept (Dig 10 m, Dig 16 m, Drag 5 m, Curl 7 m) with
  a check-release flat.
- `shotgun-verticals.offense.json` - four-vertical stretch (Streak 22 m, Post 20 m, Corner 16 m, Out 10 m) with
  a check-release flat.
- `shotgun-mesh.offense.json` - mesh concept with two shallow drags (5 m and 6 m), a Corner at 15 m, a Post at
  18 m and a check-release flat.
- `shotgun-qb-draw.offense.json` - designed quarterback draw to the `(1.0, 0.5)` lane; the running back and
  every other participant run block.
- `shotgun-qb-sweep.offense.json` - designed quarterback sweep from a normal shotgun alignment to the
  `(0.5, 7.5)` lane; the running back and every other participant run block, and the slot receiver aligns wide
  at 12 m to pull the force defender away from the sweep lane.
- `shotgun-inside-zone.offense.json` - inside zone run. The quarterback carries with `targetSlot: 1` and the
  running back also carries, which is the authored handoff convention; both aim at the `(1.0, 1.0)` lane.
- `shotgun-outside-zone.offense.json` - outside zone run with the same handoff convention, aiming at the
  `(0.5, 7.5)` lane.

`invalid/` holds two intentionally malformed documents used only by the negative loader tests; they are
marked by their `id` and `name` and must never be loaded by gameplay code.

Schema, validation rules and local slot numbering are documented in `docs/milestones/M4-playbook.md`. The current
canonical digests of every fixture are pinned by
`tests/OpenGridiron.Tests/IntelligencePlaybook/PlaybookDigestTests.cs`.
