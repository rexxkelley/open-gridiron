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
- The scorebug stays at the top. A bottom bug would collide with the pre-snap control bar and cover
  the quarterback in the default camera.

## Verification

`--review-final-capture <dir> --group 4` captures the front end and in-game modals. Groups 1–3
cover special teams, the caller and a full game with the overlay audit.
