# Architecture — current foundation and target design

> Documented by ChatGPT (OpenAI) from the owner's decisions and a partial review of the repository on 2026-11-25. Implemented means present in source, not independently built or tested.

## Current state

- **Orbitum (C#):** core initialization and custom logging interface; paged object storage, monotonic object IDs, indexed lookup, creation and removal. Manual externally requested tick skeleton and cleanup method exist; no physics integration or scheduled cleanup yet.
- **Godot:** `SpaceEngine` is a node that initializes `Orbitum.Core.Core` and adapts the logger to Godot. It starts the simulation thread in _Ready and requests ticks on non-repeated Space key presses.
- **Networking and persistence:** design only. No transport, state replication or save/load implementation is present in the reviewed source.

Orbitum is currently source-separated under `src/Orbitum`, not a separately built library. Its source uses no Godot APIs. The intended dependency direction is Godot -> Orbitum, never the reverse.

## Orbitum architecture

The implemented object pool uses 128-slot contiguous struct arrays, nullable page-directory entries, a global min-priority queue of recycled indices and an ID-to-index dictionary. It does not use the previously proposed page-level priority queue or per-page free stacks. See [Orbitum architecture](orbitum/architecture.md) for code-level details, lifetime rules, complexity and next steps.

## Target ownership and integration

Orbitum owns physical state, object identity, world time and orbital movement. Godot associates semantic gameplay data (ship/module type, inventory, players, health, oxygen, models) with object IDs and handles rendering, input, audio and local collision physics.

```text
Godot gameplay / local physics
    | object IDs, commands, local collision feedback
    v
Orbitum simulation -> paged world state
    | consistent physical state / relative output
    v
Godot presentation
```

Use a reusable tagged command buffer as the planned mutation boundary: Godot supplies ordered commands (including object-local acceleration), Orbitum validates and processes them sequentially before page-parallel physics, then publishes results. See [Orbitum command architecture](orbitum/architecture.md#planned-tagged-simulation-commands-and-command-buffer).

The chosen scheduling model is a dedicated Orbitum owner thread that waits for external fixed-step requests (initially Godot's physics callback). Requests carry owned command batches and enter a bounded queue; rendering does not block on routine completion. Godot consumes timestamped snapshots and interpolates presentation independently. A headless host or independent clock can replace Godot as the requester. See [thread scheduling and snapshots](orbitum/architecture.md#planned-externally-clocked-simulation-thread) for ownership, backpressure and overload policy.

Rendering snapshots will use [page-local reusable buckets](orbitum/architecture.md#planned-page-local-rendering-snapshot-buckets): compact value copies of valid objects only, published as a whole after all workers join, without flattening or exposing live pages.

Define one authority per physical state; avoid double integration when local physics feeds impulses back into the simulation. Multiplayer should eventually preserve this boundary: Orbitum replicates physical state, Godot replicates gameplay state, with shared object IDs. Start with a single authoritative host; see [networking](networking.md).

## Coordinates and time

The current SpaceObject stores double-precision position, velocity and mass, a single-precision System.Numerics.Quaternion and a single-precision Vector3df relative-position field. Relative positions are not yet calculated. Plan metre/second units, fixed simulation timesteps, interpolation, and a per-observer floating origin. Subtract the reference point in double precision before conversion to float. Rebase Godot's local physics world at a configurable distance rather than moving it every frame. Sector-relative or hierarchical coordinates may be necessary at galactic distances.

Expose nearby/far queries. The planned hybrid physics model uses Dynamic Mode (fixed-step Velocity Verlet) for active interactions and Keplerian Mode (epoch-based two-body propagation) for undisturbed trajectories, independent of rendering distance. Start with dominant-source gravity rather than full N-body gravity. All celestial bodies are permanently Keplerian and cannot enter Dynamic Mode; only ordinary objects may switch modes. Evaluate the celestial hierarchy at both tick endpoints and provide immutable gravity snapshots to parallel workers. A parentless root uses a prescribed reference state. See [Orbitum physics](orbitum/physics.md) for transition policy, equations and validation.

## Next work

1. Schedule the existing cleanup method, lifecycle tests and storage invariants.
2. Basic tagged command buffer, dedicated externally clocked simulation thread, bounded request handoff, sequential fixed-step movement and interpolated Godot visualization without gravity.
3. Page-parallel physics, gravity and full Velocity Verlet, Keplerian propagation, rotation/relative output and local physics bridge; build a playable local scenario incrementally.
4. Save/load and multiplayer prototype, followed by profiling-led improvements.

Tick rate, page-size optimum, detailed propagator representation, standalone packaging, export targets, collision handoff and persistence format remain open. See the [roadmap](roadmap.md).
