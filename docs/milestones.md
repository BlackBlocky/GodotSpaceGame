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
