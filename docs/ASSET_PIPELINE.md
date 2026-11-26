# OpenGridiron — Blender and asset pipeline (v0.2)

## Purpose and scope

Blender MCP accelerates authoring, not gameplay. The reference simulator remains independent of Blender, Godot and AI services. M0-A proves scale and import conventions; M1-04 proves locomotion on one rig. Do not turn either spike into a full asset library. Capsules remain a functional fallback.

## Ownership and directory conventions

- Technical artist: `content/assets/source/`, `content/assets/export/`, assigned asset provenance entries. Keep `.blend` sources, any source-generation scripts, and the small exported GLB artifacts. Use relative resource paths. Do not commit Blender caches, backups, temporary images or downloaded packs without approval.
- Presentation engineer: `src/OpenGridiron.Client/`, runtime import adapter, animation state machine, IK and debug toggles. Because the Godot project lives beneath `src/`, agree on a reproducible staging/copy step into its `res://` tree; do not assume Godot can import from outside the project. Do not commit duplicate generated imports or `.godot/` caches. Use stable resource IDs.
- Contract owner: coordinate axes, units, stable player/asset identifiers; no parallel edits to shared contracts.
- Founder: approves visual style, provenance, external assets and any repository storage policy (e.g. Git LFS only if justified by file size). Reviewer checks import evidence and gameplay authority.

## Conventions to verify in M0-A

Follow [ADR-019](adr/019-field-coordinates-and-time.md). Use Blender metric scale 1.0. The authored field uses the simulation world axes. An oriented character faces local Blender −Y with +Z up and +X to its left. GLB and Godot target local +Z forward, +Y up and +X left under the mapping `(x, y, z) → (x, z, −y)`. Validate a one-meter cube, forward and left markers, and a ground-origin marker in Blender, exported GLB and Godot. Record the actual exporter and importer settings and measure the result.

Place the player origin at ground under the pelvis. Gameplay colliders are independent of mesh bounds. Apply transforms appropriately before rigging and export and keep object/armature scale positive and uniform. Use stable names, asset IDs, one humanoid skeleton convention and explicit equipment sockets for helmet, hands and shoulders. Use a single simple rig initially and choose the exact bone list after import validation.

## M0-A: small pipeline proof

1. Record Blender, exporter and Godot versions; identify actual Blender MCP server/tools and verify local connection with a harmless scene operation. Do not assume every agent session has this connection. Use a separate Blender scene/session or one operator at a time to avoid concurrent edits.
2. Create original calibration geometry with recognizable forward/ground markers. Save editable `.blend`; export `.glb` with documented settings or a reproducible Blender Python script. Prefer repeatable, reviewed local scripts for batch authoring and export.
3. Have the Godot owner import the result via the agreed staging path. Check one-meter size, axis mapping, origin and materials, capture screenshots/measurements and record actual commands and results. Keep the fixture small.
4. Record asset ID, author/source, date, license, input rights, generation method and export path. No external model downloads or external generative services without approval.
5. If MCP unavailable, use manual/scripted Blender if available; report missing tools and unexecuted checks. Core M0 may continue with a placeholder and an explicitly deferred art gate. No fake validation.

## M1-04: first player and animation spike

The [M1 character handoff](milestones/M1-character.md) documents the implemented rig, authoring scripts, runtime export and the Blender and Godot probes. The client stages the canonical GLB at build time and the editor imports the staged copy.

Deliver one original or verified-license stylized football player proxy: readable athletic silhouette, simple helmet and pads, removable equipment, deform rig, idle/walk/jog/sprint in-place clips. Prioritize natural stride, joint deformation and contact over realism of textures. Add a turn/cut pose only if the basic clips pass review. Do not make 22 distinct players, a stadium or elaborate tackle animations yet.

Authoring checks: source opens; rest pose and bone names documented; consistent scale; skin weights sensible; no gross clipping or obvious loop seams; clip names and durations recorded; external textures embedded or documented and included with rights. Export and import test validates skeleton and clips, materials, bounds, origin and orientation.

Runtime checks: speed-driven blends, direction changes, foot planting/IK spike; compare animation at 30/60/120 FPS where feasible. Character position and heading follow authoritative simulation snapshots. Root motion may inform animation authoring but must not drive gameplay position. Ragdolls and cosmetics cannot change tackle/catch outcomes. Toggle the rig/capsule and replay the same accepted commands to verify identical simulation results. Capture a short clip or screenshots; founder evaluates foot sliding, readability and responsiveness. If the rig is poor, keep capsule gameplay and log iteration instead of blocking all development.

## Asset manifest and provenance

Minimal records (format approved in M0, no registry needed): stable asset ID; source and export paths; source author/creator; source URL if applicable; license/SPDX or explicit CC terms; attribution; tool and version; AI assistance and input provenance; expected scale/forward/origin; skeleton ID and clip metadata when relevant. Only label assets CC BY 4.0 when the project has rights to do so. Retain third-party terms and attribution; review compatibility prior to distribution. Review all generated scripts and assets; never assume an AI output is automatically clear of third-party rights.

## Later milestones

M2 throwing/catching poses; M3 blocking/tackle contact experiments and visual ragdoll; M5 shared modular player variants and basic practice field; M7 production equipment, stadium, lighting, crowd and broadcast polish. Target asset complexity and LOD budgets after profiling actual hardware. Do not build a universal procedural asset system or require MCP for CI/runtime.
