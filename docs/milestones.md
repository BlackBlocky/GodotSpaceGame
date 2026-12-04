# Development milestones

A chronological record of significant development achievements. Runtime results are reported by the project owner unless stated otherwise.

## 2026-12-03 — First end-to-end simulation movement

Two simulated objects moved at their expected constant velocities, with completed Orbitum snapshots consumed by Godot and printed to the console. See the [original movement milestone](orbitum/architecture.md#first-movement-milestone--2026-12-03).

## 2026-12-03 — First visual Orbitum integration

![First three Orbitum-driven cubes rendered in Godot](images/2026-12-03-first-visual-integration.webp)

*Original screenshot supplied by the project owner: three test cubes in Godot. The owner confirmed that they move with different velocities and update on each manually requested simulation tick.*

This marks the first visible scene-node movement driven by Orbitum. The prototype connected GDScript OrbitumNode instances to a C# SpaceEngine autoload through asynchronous spawn jobs, stable simulation IDs and main-thread snapshot synchronization. The bridge subsequently landed on main.

## 2026-12-04 — Automatic ticks and first ship controls

The `SpaceEngine` autoload now requests steps of 1/60 s from a frame-time accumulator. It delivers completed transforms in physics callbacks, with Godot physics interpolation enabled. The main scene adds `TinyShip`, which sends world-space acceleration from WASD or arrow-key input. Inertia preserves velocity after release. These changes are recorded in the [automatic scheduling commit](https://github.com/BlackBlocky/GodotSpaceGame/commit/6536ef3617694ffc54abace55260655aace9235e) and the [ship input commit](https://github.com/BlackBlocky/GodotSpaceGame/commit/9c32f32d25cd30b68299d1cd49553f7e6200f580).

The December 4 review verified the source path. Interactive play and visual behavior for the current main scene remain unverified. Timestamped Orbitum interpolation, a floating origin, gravity and a playable local scenario are still planned.

See [M2 in the roadmap](roadmap.md#m2--orbitum-simulation-and-large-world-foundation) for the remaining implementation goals.
