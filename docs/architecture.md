# Architecture — current foundation and target design

> Documented by ChatGPT (OpenAI) from the owner's decisions and a source review on 2026-12-03. Implemented means present in source, not independently built or tested.

## Current state

- **Orbitum (C#):** core initialization and custom logging interface; paged object storage, monotonic object IDs, indexed lookup, creation and removal. Tagged command dispatch, manually requested fixed-step movement, two-phase page-parallel integration, relative-coordinate conversion and triple-buffered output are implemented. Gravity and scheduled cleanup remain open.
- **Godot:** `SpaceEngine` is a node that initializes `Orbitum.Core.Core` and adapts the logger to Godot. It starts the simulation thread in _Ready and requests ticks on non-repeated Space key presses and prints the latest available output. The owner-reported two-object movement test reached the first end-to-end milestone on 2026-12-03; rendering moving scene nodes is still open.
- **Networking and persistence:** design only. No transport, state replication or save/load implementation is present in the reviewed source.

Orbitum is currently source-separated under `src/Orbitum`, not a separately built library. Its source uses no Godot APIs. The intended dependency direction is Godot -> Orbitum, never the reverse.

## Orbitum architecture

The implemented object pool uses 128-slot contiguous struct arrays, nullable page-directory entries, a global min-priority queue of recycled indices and an ID-to-index dictionary. It does not use the previously proposed page-level priority queue or per-page free stacks. See [Orbitum architecture](orbitum/architecture.md) for code-level details, lifetime rules, complexity and next steps.

## Testing and measured baseline

Orbitum includes a reflection-based test runner under `src/Orbitum/Test`, with delegate invocation, assertions, repetition, timeout reporting and timing. The owner reported 20/20 passing tests on 2026-12-03, covering object storage, snapshot ownership and gravitation-free movement. The initial benchmark measures 100,000 Dynamic objects at 1.241 ms per tick, including output construction and publication, but excluding command dispatch and rendering. See [performance history](orbitum/performance.md) for the protocol and future comparisons.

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

The implemented CommandManager uses reusable pending/processing lists, with ordered world-space acceleration, teleport, velocity, spawn and removal commands. Relative acceleration and SetOrbit remain stubs. Orbitum processes commands before page-parallel physics and publishes outputs. See [Orbitum command architecture](orbitum/architecture.md#planned-tagged-simulation-commands-and-command-buffer).

The chosen scheduling model is a dedicated Orbitum owner thread that waits for external fixed-step requests (initially Godot's physics callback). The current prototype uses manual Space-key requests and an unbounded semaphore with separately queued commands. A bounded request/batch handoff, automatic clock and timestamped interpolation remain target features. A headless host or independent clock can replace Godot as the requester. See [thread scheduling and snapshots](orbitum/architecture.md#planned-externally-clocked-simulation-thread) for ownership, backpressure and overload policy.

Rendering outputs now use [page-local reusable buckets](orbitum/architecture.md#planned-page-local-rendering-snapshot-buckets): compact value copies of valid objects only, published as a whole after all workers join, without flattening or exposing live pages.

Define one authority per physical state; avoid double integration when local physics feeds impulses back into the simulation. Multiplayer should eventually preserve this boundary: Orbitum replicates physical state, Godot replicates gameplay state, with shared object IDs. Start with a single authoritative host; see [networking](networking.md).

## Coordinates and time

The current SpaceObject stores double-precision position, velocity and mass, a single-precision System.Numerics.Quaternion and a single-precision Vector3df relative-position field. Relative positions are calculated by subtracting a double-precision origin and converting to float; the prototype currently passes a zero origin. Plan metre/second units, fixed simulation timesteps, interpolation, and a per-observer floating origin. Subtract the reference point in double precision before conversion to float. Rebase Godot's local physics world at a configurable distance rather than moving it every frame. Sector-relative or hierarchical coordinates may be necessary at galactic distances.

Expose nearby/far queries. The planned hybrid physics model uses Dynamic Mode (fixed-step Velocity Verlet) for active interactions and Keplerian Mode (epoch-based two-body propagation) for undisturbed trajectories, independent of rendering distance. Start with dominant-source gravity rather than full N-body gravity. All celestial bodies are permanently Keplerian and cannot enter Dynamic Mode; only ordinary objects may switch modes. Evaluate the celestial hierarchy at both tick endpoints and provide immutable gravity snapshots to parallel workers. A parentless root uses a prescribed reference state. See [Orbitum physics](orbitum/physics.md) for transition policy, equations and validation.

## Next work

1. Schedule the existing cleanup method and extend the passing lifecycle/storage tests with concurrent reader and allocation stress tests.
2. Extend the implemented command and thread prototypes with bounded request handoff, automatic scheduling, clean shutdown and interpolated Godot visualization.
3. Extend the implemented page-parallel Velocity Verlet and relative output with gravity, Keplerian propagation, rotation, moving origin and local physics bridge; build a playable local scenario incrementally.
4. Save/load and multiplayer prototype, followed by profiling-led improvements.

Tick rate, page-size optimum, detailed propagator representation, standalone packaging, export targets, collision handoff and persistence format remain open. See the [roadmap](roadmap.md).
