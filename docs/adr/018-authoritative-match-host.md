# ADR-018 · Authoritative match host

**Status:** Proposed for founder review under M0-02/03.

## Decision

Keep an in-process modular monolith with one serialized authoritative writer per match. The local client, CLI and later server compose the same .NET kernel. `IMatchHost` exposes committed state and admission. `IMatchRunner` grants the composition root the ability to advance one fixed tick. The pacing loop belongs to the driver. Physics and rules resolve gameplay inside authority. AI supplies intent under the same binding as human and future network controllers.

## Alternatives and consequences

Making Godot/Jolt authoritative would get its physics and scene tooling into the gameplay loop early, but would bind headless testing and replay to the presentation engine. A separate local authority process would test transport early and impose a protocol and operational overhead on every offline session. The in-process boundary gives the CLI and Godot the same behavior at lower setup cost. M0 drivers must explicitly serialize ingress and ticks. Concurrency, authenticated transport and prediction need their own acceptance tests when introduced.

Prefer internal namespaces and direct calls for current subsystems. A generic ECS or dependency injection container would add composition rules before a football mechanic needs them. The [module graph](../architecture.md#modules-and-allowed-dependencies) is enforced by tests. [Tick order](../simulation-spec.md#authoritative-tick-order) constrains extensions.
