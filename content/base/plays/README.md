# M4 playbook fixtures

Original fictional formations for the M4 intelligence contract. The plays, names and alignments are invented
for testing and do not represent a real team or playbook. Content is CC BY 4.0 as part of the project content
set.

- `shotgun-slants.offense.json` - 11-person shotgun pass concept (Slant/Dig/Streak/Curl).
- `shotgun-verticals.offense.json` - 11-person shotgun vertical concept (Streak/Post/Corner/Out).
- `cover1.defense.json` - four-man rush, man coverage with two deep-half safeties.
- `cover2.defense.json` - four-man rush, Cover 2 flats and deep halves.
- `cover3.defense.json` - four-man rush, Cover 3 thirds and deep middle.

`invalid/` holds two intentionally malformed documents used only by the negative loader tests; they are
marked by their `id` and `name` and must never be loaded by gameplay code.

Schema, validation rules, local slot numbering and digests are documented in `docs/milestones/M4-playbook.md`.
