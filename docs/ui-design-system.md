# UI design system (broadcast pass)

The official client's 2D UI shares one design system in
`src/OpenGridiron.Client/scripts/UiTheme.cs`. It is presentation only: no type here reads or
writes simulation state, and every screen still renders from committed snapshots.

## Goals

- Read like a modern sports broadcast: dark glass surfaces, sharp corners, thin colored rules,
  heavy slanted numerals, tracked caps metadata, white selection.
- One vocabulary across front end, caller, pre-snap, kick meter, HUD and modals.
- Original look. It follows broadcast conventions (team-color blocks, slanted situation tag,
  previous-play card) without copying any shipped game's layout, art, marks or fonts.

## Tokens

| Token | Use |
| --- | --- |
| `Ink` | Full-screen backdrops and modal dimming |
| `Surface`, `SurfaceSolid`, `SurfaceRaised` | HUD glass, modal sheets, tiles |
| `Hairline`, `HairlineStrong` | 1 px separators and idle frames |
| `TextPrimary`, `TextSecondary`, `TextMuted`, `TextOnLight` | Text hierarchy; `TextOnLight` on white or accent fills |
| `Accent` | Signal color: primary action, selection underline, live state |
| `Gold`, `Danger`, `Warning`, `Positive`, `Info` | Semantic states (timeouts and play clock, urgency, stamina, hints) |
| `Offense`, `Defense` | Side identity on player cards |

Team primary colors are used only as identity: scorebug blocks, caller and pre-snap top rules,
and team-card rules on the setup screen.

## Type

The bundled engine font (`ThemeDB.FallbackFont`) is the only typeface, so the pass adds no font
asset or license. Roles are `FontVariation`s of it:

- `Display`: heavy and slanted. Scores, clocks, titles, banners.
- `Heading`: bold. Buttons, card names, headers.
- `Label`: semi-bold with +1 tracking. Chips, tabs, metadata. Usually uppercase.
- `Body`: regular running text.

Use `Label.Uppercase` for caps so the label's `Text` stays unchanged for checks and logs.

## Components

- **Panels.** `UiTheme.Panel` gives glass with a colored top rule. `SidePanel` puts the rule on
  the left edge (player card, ticker, pressure cue). `ExhibitionMenuUi.CreateModalStyle` adds a
  wide soft shadow that dims the screen behind a modal.
- **Buttons.** Flat glass. The focus ring is a white frame. Primary buttons are an `Accent` fill
  with ink text. Selected tabs and choices are a white fill with ink text.
- **Chips.** Solid type chips: run is orange, pass is blue, special teams is green, clock is grey,
  and each coverage family has its own hue.
- **Key glyphs.** `ExhibitionPlayCallerUi.CreateKeyGlyph` draws an outlined key chip for legends
  and tab rows.

## Layout

- **Top band.** Drive ticker on the left, previous-play card below it while the caller is up,
  compact two-row scorebug in the center, result banner under the scorebug, return strip and
  pressure cue on the right.
- **Bottom band.** Caller sheet, centered at 1200 base px. It is tall for play books and compact
  for two-card special-teams and try choices, and grows upward if its content needs more room.
  The pre-snap bar sits bottom-right, the player card bottom-left and the kick meter bottom-right.
  The kick meter shows power, accuracy and the current control prompt. Aim is shown on the field.
  Kickoff and place-kick defense choices show the play diagrams and omit the playbook inspector.
- **Field art.** Continuing receiver routes reach the first sideline or end line. Curls retain their
  stop landmarks. Defensive pressure uses short amber arrows on the turf, with dashed blitz
  strokes on the play cards.
- The scorebug stays at the top. A bottom bug would collide with the pre-snap control bar and cover
  the quarterback in the default camera.

## Verification

`--review-final-capture <dir> --group 4` captures the front end and in-game modals. Groups 1–3
cover special teams, the caller and a full game with the overlay audit.

## 3D presentation (stadium pass)

The broadcast look is built procedurally in `StadiumPresentation.cs`, `StadiumShaders.cs`, `StadiumBowl.cs`,
`SidelineTeams.cs`, `TeamArt.cs`, `VideoBoards.cs` and `PracticeField.cs`. It uses no imported textures,
fonts beyond the engine fallback, or downloads. It reuses only the project's own athlete
(`m1.practice-player`) and fictional team emblems (`m6.team-logos`), so it adds no asset provenance entries. See [M7 broadcast graphics](milestones/M7-broadcast-graphics.md) for the
measurements and the review capture.

- **Environment.**
  - A night sky lit from below by the stadium glow, used for reflections only. Ambient light is a fixed
    bowl-bounce color, so the bright floodlight band does not flatten the scene.
  - AgX tonemap, SSAO and half-resolution SSIL (green bounce from the turf onto players), restrained
    bloom, light haze and a mild grade.
  - A far depth of field (from 85 m) softens the distant stands the way a broadcast lens does, and a gentle
    vignette (`BroadcastVignette`, a canvas layer under all interface layers that ignores input) darkens
    the corners.
- **Floodlights.** A high key light with a wide angular size (soft penumbra) and 4-split shadows, plus
  three unshadowed fills from the other light banks. Each lamp under the canopy has a camera-facing
  additive halo with a faint streak (fog disabled on the halo, so it never shows as a square).
- **Turf.** Blades of one mowing pass lean one way, so each 5-yard band brightens or darkens with the view
  direction, as real mowing does, with a faint fixed tone difference so bands still read from the
  sideline. Grain octaves fade by pixel footprint (no moire), with rubber infill
  flecks, traffic wear between the hashes and blade relief from pixel derivatives. Field paint is lit
  latex that lets the grain show through, not an unshaded plane.
- **Markings.** Painted yard numerals with goal-direction arrows, the team names in the end zones, and the
  home team's emblem painted at midfield (grain and wear show through; the abbreviation disc is the
  fallback), all from the team catalog (no third-party marks). A six-foot white border, a yellow
  coaching-box line and orange pylons finish the boundary. Node names, sizes and counts used by the field
  checks are unchanged; the branding is new, separately named nodes.
- **Team art.** Players wear their team's emblem on both sides of the helmet: two decals under a bone
  attachment on the head, placed and sized from the model's own Helmet surface. The exhibition registers
  each team's emblem against its uniform color.
- **Video boards.** Two boards hang under the canopy over the end zones. A small 2D scene shows both
  teams' emblems, scores, timeouts and possession, the period, game clock and down and distance. It is
  rendered only when what it shows changes. The screen shader averages four taps across the pixel
  footprint and shows the diode grid up close. On a touchdown, field goal or safety the board plays a
  team-color celebration. That team's fans cheer: arms up, jumping and waving, keyed by each fan's
  allegiance, which is stored in the instance color's alpha. Extra points, turnovers and first downs get
  smaller cheers. The boards read committed snapshots and events only.
- **Bowl.**
  - Seating, walls, suite level and roof are continuous sweeps of a cross-section around the
    rounded-rectangle footprint, so corners have no gaps. Aisles run radially every 15.5 m.
  - About 40,000 fans are instanced quads drawn by a shader: head with hair or a team cap, skin tone,
    shirt, arms down or raised, idle bounce. Dark neutral clothing dominates; team color leans home,
    with the away section behind the east end zone.
  - Animated team-color LED boards on the field wall and the suite fascia (patterns only, no text),
    lit suite glass with mullions, and floodlight banks under the canopy.
  - Layout uses fixed local seeds and is independent of simulation random streams.
- **Sidelines.** Thirty reserves per team in their team area, with benches. The athlete is posed from its
  Idle clip and baked once per team, then instanced, with soft contact shadows instead of shadow casting.
  Skipped in headless runs.
- **Players.** `PolishPlayer` runs after uniform tinting and adds:
  - clearcoat helmets and metallic facemasks;
  - rim-sheened jersey mesh and satin pants;
  - subsurface skin.
  Capsule fallbacks are untouched.

All of this is presentation only. Nothing here writes simulation state; the video boards only read
committed snapshots and events.
