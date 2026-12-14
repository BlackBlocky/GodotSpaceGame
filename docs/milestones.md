# Development milestones

A chronological record of significant development achievements. Runtime results are reported by the project owner unless stated otherwise.

## 2026-12-03 — First end-to-end simulation movement

Two simulated objects moved at their expected constant velocities, with completed Orbitum snapshots consumed by Godot and printed to the console. See the [original movement milestone](orbitum/architecture.md#first-movement-milestone--2026-12-03).

## 2026-12-03 — First visual Orbitum integration

![First three Orbitum-driven cubes rendered in Godot](images/2026-12-03-first-visual-integration.webp)

*Original screenshot supplied by the project owner: three test cubes in Godot. The owner confirmed that they move with different velocities and update on each manually requested simulation tick.*

This marks the first visible scene-node movement driven by Orbitum. The prototype connected GDScript OrbitumNode instances to a C# SpaceEngine autoload through asynchronous spawn jobs, stable simulation IDs and main-thread snapshot synchronization. The bridge subsequently landed on main.

At this stage, automatic ticking, interpolation, floating origin and gravity were still future work.

See [M2 in the roadmap](roadmap.md#m2--orbitum-simulation-and-large-world-foundation) for the remaining implementation goals.

## 2026-12-04 — First controllable spaceship

![First controllable Orbitum spaceship rendered in Godot](images/2026-12-04-first-controllable-spaceship.webp)

*Original screenshot supplied by the project owner: the first keyboard-controlled Orbitum spaceship.*

The owner reported smooth visual movement in a local test with Godot and Orbitum both configured for 2 TPS and Godot's built-in physics interpolation enabled. In the committed setup, the `SpaceEngine` autoload requests Orbitum steps of 1/60 s from a frame-time accumulator. Godot applies completed transforms in physics callbacks with built-in interpolation enabled. See the [Godot bridge](architecture.md#godot-bridge).

The first controllable spaceship extends the GDScript `OrbitumNode` base class and overrides its `_orbitum_update(delta)` callback. WASD and arrow-key input send world-space acceleration commands through the C# `SpaceEngine` bridge to Orbitum. The simulation integrates movement and publishes transform snapshots.

This is the first reported complete bidirectional gameplay loop: input → command → simulation → snapshot → rendered movement. Releasing thrust leaves inertial motion rather than directly setting the ship's position.

The prototype uses world-axis translation. Rotational controls, ship-relative thrust, gravity, docking and the full local vertical slice remain open. The December 4 review checked the integration in source. See the [review checkpoint](ai-documentation-workflow.md#review-checkpoint).

## 2026-12-14 — Parenting and same-tick hierarchy repair

Orbitum now supports parent-only ID chains, ordinary-parent motion inheritance with planet filtering, explicit reparenting to higher ancestors, and automatic repair of deleted links. Immutable pre-tick cache snapshots isolate each leading deletion gap, avoiding double-counted velocity in separated gaps. The owner reported all functional tests passed, including the three previously failing regressions, and supplied a successful 3/3 benchmark log. At 100,000 objects with chain length 10, average tick time was 3.647 ms; 15,000 separated deletions plus the repair tick averaged 4.299 ms. See [parenting architecture](orbitum/architecture.md#implemented-parenting-and-hierarchy-repair) and [benchmark results](orbitum/performance.md#parenting-and-deletion-benchmarks--2026-12-14).

This completes the current parenting feature scope, not the full physics milestone. Cycles and deletions in adjacent simulation ticks remain unsupported; an intervening deletion-free tick is mandatory. A future deferred-deletion guard is proposed but not implemented. Gravity, rotation and Keplerian propagation remain open. The branch now targets Godot SDK 4.8.0/.NET 10 and has a ship camera in source; startup is temporarily set to unit tests. No independent execution was performed for this documentation update.
