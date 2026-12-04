# Development milestones

A chronological record of significant development achievements. Runtime results are reported by the project owner unless stated otherwise.

## 2026-12-03 — First end-to-end simulation movement

Two simulated objects moved at their expected constant velocities, with completed Orbitum snapshots consumed by Godot and printed to the console. See the [original movement milestone](orbitum/architecture.md#first-movement-milestone--2026-12-03).

## 2026-12-03 — First visual Orbitum integration

![First three Orbitum-driven cubes rendered in Godot](images/2026-12-03-first-visual-integration.webp)

*Original screenshot supplied by the project owner: three test cubes in Godot. The owner confirmed that they move with different velocities and update on each manually requested simulation tick.*

This marks the first visible scene-node movement driven by Orbitum, rather than console-only output. The local prototype connects GDScript OrbitumNode instances to a C# SpaceEngine autoload through asynchronous spawn jobs, stable simulation IDs and main-thread snapshot synchronization.

At this stage, automatic ticking, interpolation, floating origin and gravity were still future work. The screenshot documents the visual result; the motion and integration behavior are owner-reported and were not independently reproduced.

See [M2 in the roadmap](roadmap.md#m2--orbitum-simulation-and-large-world-foundation) for the remaining implementation goals.

## 2026-12-04 — First controllable spaceship

![First controllable Orbitum spaceship rendered in Godot](images/2026-12-04-first-controllable-spaceship.webp)

*Original screenshot supplied by the project owner: the first keyboard-controlled Orbitum spaceship.*

The simulation now runs automatically, with synchronized Godot and Orbitum physics rates and Godot's built-in physics interpolation. The owner successfully tested smooth visual movement at 2 TPS.

The first controllable spaceship extends the GDScript OrbitumNode base class and overrides its `_orbitum_update(delta)` callback. Directional input sends world-space acceleration commands through the C# SpaceEngine bridge to Orbitum. The simulation integrates acceleration and velocity, publishes snapshots, and Godot applies the resulting transforms during its physics callbacks.

This is the first reported complete bidirectional gameplay loop: input → command → simulation → snapshot → rendered movement. Releasing thrust leaves inertial motion rather than directly setting the ship's position.

The prototype currently uses world-axis translation; rotational controls, ship-relative thrust, gravity, docking and the full local vertical slice remain open. The successful interactive run is owner-reported, not independently reproduced.
