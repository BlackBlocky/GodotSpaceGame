# Architecture — current foundation and target design

> Documented by ChatGPT (OpenAI) from the owner's decisions and a source review on 2026-12-04. See the [review checkpoint](ai-documentation-workflow.md#review-checkpoint) for verification scope.

## Current state

- **Orbitum (C#):** paged object storage with monotonic IDs, tagged commands, fixed-step Velocity Verlet with zero gravity, and page-parallel integration with triple-buffered transform output. Scheduled cleanup, gravity and orbital propagation remain open.
- **Godot:** the project registers the `SpaceEngine` C# autoload and launches `game_main.tscn`, which instantiates three drifting test cubes and `TinyShip`. The bridge schedules ticks automatically and feeds completed transforms to GDScript nodes. The ship polls the WASD and arrow-key actions and queues world-space acceleration in the XZ plane. The scene contains a directional light and a `Camera3D` child of `TinyShip`. The current startup toggle runs unit tests on a separate thread rather than starting the simulation worker. See [project configuration](../project.godot), [main scene](../scenes/game_main.tscn) and [ship input](../src/tiny_ship.gd).
- **Networking and persistence:** design only. No transport, state replication or save/load implementation is present in the reviewed source.

Orbitum is currently source-separated under `src/Orbitum`, not a separately built library. Its source uses no Godot APIs. The intended dependency direction is Godot -> Orbitum, never the reverse.

## Godot bridge

The following describes simulation mode, which requires changing the current hardcoded test toggle in `SpaceEngine._EnterTree()`.

1. `SpaceEngine._EnterTree()` starts the dedicated Orbitum thread in simulation mode. `OrbitumNode._ready()` initializes its transform from exported fields and registers a spawn job. Orbitum creates the object during command processing and returns its stable ID through a concurrent completion bag.
2. The bridge accumulates frame delta in `_Process`. For each elapsed 1/60 s it calls `_orbitum_update(dt)` on registered nodes, then requests one simulation step. `TinyShip` waits for registration before issuing acceleration. Releasing input leaves the current velocity intact because acceleration resets each step.
3. In `_PhysicsProcess`, at priority −100, the bridge drains completed spawn jobs, assigns `orbitum_id` and copies the latest available snapshot into each node's `next_position` and `next_rotation`. Each node applies those values in its own physics callback. Godot physics interpolation is enabled in the project and on these nodes. Orbitum snapshots still lack timestamps and interpolation history.
4. On tree exit the bridge calls `Core.Stop()` and joins the simulation thread. Cancellation wakes an idle worker. An in-flight step can finish before the join returns, and queued requests have no explicit drain policy.

See the [C# bridge](../src/SpaceEngine.cs), [GDScript node](../src/OrbitumNode.gd) and [Orbitum scheduling](orbitum/architecture.md#externally-clocked-simulation-thread).

## Open integration findings

- **Input during catch-up.** The semaphore counts tick requests independently of the pending command lists. When requests back up, one step can receive several input samples and a later step can receive none. [C# bridge](../src/SpaceEngine.cs) · [Core loop](../src/Orbitum/Core/Core.cs)
- **Ship starting position.** The main scene now explicitly sets `TinyShip.initial_position` to (-3, 0, -3). `OrbitumNode._ready()` still uses the exported value rather than the scene transform, so the two positions are not interchangeable. [Main scene](../scenes/game_main.tscn) · [GDScript node](../src/OrbitumNode.gd)
- **Node lifetime.** The bridge validates nodes when resolving spawn jobs. A node freed before its spawn completes can leave an orphaned simulation object. Registered nodes also need deregistration and validity checks on later callbacks. [C# bridge](../src/SpaceEngine.cs)

## Orbitum architecture

Parenting is implemented at the Orbitum simulation layer, including inherited ordinary-parent motion, planet flags, and automatic repair across same-tick deletion gaps. It is not yet exposed as a gameplay command or Godot parenting API. See [parenting semantics and limitations](orbitum/architecture.md#implemented-parenting-and-hierarchy-repair).

The implemented object pool uses 128-slot contiguous struct arrays, nullable page-directory entries, a global min-priority queue of recycled indices and an ID-to-index dictionary. It does not use the previously proposed page-level priority queue or per-page free stacks. See [Orbitum architecture](orbitum/architecture.md) for code-level details, lifetime rules, complexity and next steps.

## Testing and measured baseline

Orbitum includes a reflection-based test runner under `src/Orbitum/Test`, with delegate invocation, assertions, repetition, timeout reporting and timing. All 20 tests passed in both the owner's December 3 run and the December 4 standalone .NET 8 run. Coverage includes object storage, snapshot ownership and gravitation-free movement. The historical 100,000-object baseline of 1.241 ms/tick includes output construction and publication and excludes command dispatch and rendering. See [performance history](orbitum/performance.md). The December 14 owner-reported run passed the functional suite and all three benchmark tests; 100,000 objects in chains of length 10 averaged 3.647 ms per tick. The new tests cover branching, planet links, reparenting, deletion repair and recycled slots. The new benchmark results were not independently reproduced.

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

The implemented CommandManager uses reusable pending/processing lists, with ordered world-space acceleration, teleport, velocity, spawn and removal commands. The Godot bridge exposes spawn registration and world-space acceleration. Relative acceleration and SetOrbit remain stubs. Orbitum processes commands before page-parallel physics and publishes outputs. See [Orbitum command architecture](orbitum/architecture.md#tagged-simulation-commands-and-command-buffer).

The scheduling model uses a dedicated Orbitum thread that waits for external fixed-step requests. A bounded request/batch handoff, overload policy and timestamped interpolation remain target features. A headless host or independent clock could supply requests through the same interface. See [thread scheduling and snapshots](orbitum/architecture.md#externally-clocked-simulation-thread).

Rendering outputs use [page-local reusable buckets](orbitum/architecture.md#page-local-rendering-snapshot-buckets). Each bucket holds compact value copies of valid objects. The owner publishes all buckets together after the workers join.

Define one authority per physical state; avoid double integration when local physics feeds impulses back into the simulation. Multiplayer should eventually preserve this boundary: Orbitum replicates physical state, Godot replicates gameplay state, with shared object IDs. Start with a single authoritative host; see [networking](networking.md).

## Coordinates and time

The current SpaceObject stores double-precision position, velocity and mass, a single-precision System.Numerics.Quaternion and a single-precision Vector3df relative-position field. Relative positions are calculated by subtracting a double-precision origin and converting to float; the prototype currently passes a zero origin. Plan metre/second units, fixed simulation timesteps, interpolation, and a per-observer floating origin. Subtract the reference point in double precision before conversion to float. Rebase Godot's local physics world at a configurable distance rather than moving it every frame. Sector-relative or hierarchical coordinates may be necessary at galactic distances.

Expose nearby/far queries. The planned hybrid physics model uses Dynamic Mode (fixed-step Velocity Verlet) for active interactions and Keplerian Mode (epoch-based two-body propagation) for undisturbed trajectories, independent of rendering distance. Start with dominant-source gravity rather than full N-body gravity. All celestial bodies are permanently Keplerian and cannot enter Dynamic Mode; only ordinary objects may switch modes. Evaluate the celestial hierarchy at both tick endpoints and provide immutable gravity snapshots to parallel workers. A parentless root uses a prescribed reference state. See [Orbitum physics](orbitum/physics.md) for transition policy, equations and validation.

## Next work

1. Schedule the existing cleanup method and extend the passing lifecycle/storage tests with concurrent reader and allocation stress tests.
2. Add bounded tick/command handoff, node lifecycle handling, shutdown policy and timestamped Orbitum interpolation to the working bridge.
3. Extend the implemented page-parallel Velocity Verlet and relative output with gravity, Keplerian propagation, rotation, moving origin and local physics bridge; build a playable local scenario incrementally.
4. Save/load and multiplayer prototype, followed by profiling-led improvements.

Tick rate, page-size optimum, detailed propagator representation, standalone packaging, export targets, collision handoff and persistence format remain open. See the [roadmap](roadmap.md).
