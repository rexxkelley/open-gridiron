# Base gameplay content (M0-08)

Original fictional content for the M0 gameplay fixture. The two club names, player names and measurements
are invented for testing; they do not represent real teams or athletes. Content is licensed CC BY 4.0 as
part of the project documentation and content set.

- `manifest.json` - schema version 1 gameplay manifest; pins the rules revision, SI units, teams and resource digests.
- `field-v1.json` - symmetric field geometry in meters.
- `players-v1.json` - 22 fictional players with SI measurements and authored alignment spots.

Resource digests are part of the manifest. Recompute them after editing a resource and keep
`docs/content-spec.md` in sync. See the loader in `src/OpenGridiron.Simulation/Content/`.
