# Orbitum — implementation and simulation architecture

> Reviewed 2026-12-03. Written by ChatGPT (OpenAI) from the owner's design decisions, source on main and owner-reported runtime output. The first movement and Godot output milestone is reached; gravity, orbital propagation, automatic scheduling and gameplay remain planned. The owner subsequently reported 20/20 passing tests and the first 100,000-object benchmark; no independent reproduction was performed.

## Purpose and boundaries

Orbitum is intended as a reusable C# large-world simulation engine. Its current source is located in `src/Orbitum` within the Godot C# project, without direct Godot API dependencies. A separate library/project is a future packaging option. Godot's SpaceEngine starts Core.CoreSimulationLoop on a dedicated Thread in _Ready. A non-repeated Space key event requests a tick via SemaphoreSlim; Core waits with cancellation and calls Simulation.DoTick at a fixed 60 TPS configuration. Core drains pending commands before DoTick under simulationLock. DoTick integrates motion and publishes page-local output buckets. Godot requests a tick and tries to consume the latest available output on Space; there is no automatic physics clock or rendered movement yet.

Orbitum owns physical state and object IDs, not the gameplay meaning of an object. Godot can associate ID 112 with a station module, inventory, health, oxygen, player interactions and rendering. These semantics do not belong in the simulation core.

## Implemented source layout

| File | Responsibility |
| --- | --- |
| [Core.cs](../../src/Orbitum/Core/Core.cs) | External tick signaling and simulation loop |
| [CommandManager.cs](../../src/Orbitum/Core/CommandManager.cs) | Tagged command dispatch and reusable pending/processing lists |
| [SpaceObjectOutput.cs](../../src/Orbitum/Simulation/SpaceObjectOutput.cs) | Value-copy presentation record |
| [ILogger.cs](../../src/Orbitum/ILogger.cs) | Host-independent logging interface |
| [Simulation.cs](../../src/Orbitum/Simulation/Simulation.cs) | Object lifecycle, lookup and page directory |
| [ArrayPage.cs](../../src/Orbitum/Simulation/ArrayPage.cs) | Generic unmanaged array and occupancy counter |
| [IndexQueue.cs](../../src/Orbitum/Simulation/IndexQueue.cs) | Global slot allocator and minimum-priority recycling |
| [SpaceObject.cs](../../src/Orbitum/Simulation/SpaceObject.cs) | Physical state struct |
| [Vector3d.cs](../../src/Orbitum/Vector3d.cs), [Vector3df.cs](../../src/Orbitum/Vector3df.cs) | Double- and single-precision vector containers |

## Implemented: test infrastructure

[TestRunner.cs](../../src/Orbitum/Test/TestRunner.cs) discovers static parameterless methods marked with OrbitumTestAttribute via reflection and invokes an Action delegate inside a Task. The attribute configures a display name, additional repetitions and a timeout. The runner reports elapsed and average durations in adaptive units and logs exceptions through ILogger. AsyncLocal exposes the current test logger to benchmark methods. [Assert.cs](../../src/Orbitum/Test/Assert.cs) supplies boolean, generic equality and approximate scalar/vector comparisons. WaitAsync limits waiting but does not terminate a timed-out test; hard cancellation and safe timing on timeout remain open.

The 2026-12-03 owner-reported run passed all 20 tests: nine SpaceObject tests and eleven Simulation tests (including the performance measurement). Tests live in the relevant classes and can exercise private storage/cleanup implementation details. Simulation coverage includes lifecycle, index reuse, sparse and released pages, empty ticks, tick counts, snapshot lifetime and growth, removal/recycling, deterministic analytic motion and unique outputs for 1,000 and 100,000 objects. The snapshot tests use sequential tick/request calls, not simultaneous producer and consumer threads. See [performance history](performance.md) for the 1.241 ms/tick baseline and measurement scope.

## Implemented: physical data

`SpaceObject` is an unmanaged value type. Current fields:

| Field | Type | Meaning |
| --- | --- | --- |
| Id | readonly ulong | Monotonic object identity (counter starts at 1) |
| isValid | bool | Actual slot validity; false by default |
| Position, Velocity | Vector3d | Three doubles each |
| Rotation | System.Numerics.Quaternion | Four floats |
| Mass | double | Physical mass |
| RelativePosition | Vector3df | Three floats; computed from double position minus origin |
| Acceleration | Vector3d | Tick-local external acceleration; reset after calculation |
| NextPosition, NextVelocity | Vector3d | Private staging fields for two-phase integration |

The current constructor does not set validity; the allocator sets it explicitly. A new array contains default structs, with validity false. Invalidated slots can retain old IDs and physical data until reused: validity is **not** inferred from ID. Rotation integration is not implemented. Relative-position conversion is implemented; the current origin is Vector3d.Zero. The exact struct size should be measured using Unsafe.SizeOf rather than assumed.

## Implemented: paged object pool

```text
Simulation
  idCounter: ulong (starts at 1)
  objectIdToIndex: Dictionary<ulong, int>
  indexQueue: IndexQueue
      nextIndex: int (starts at 0)
      recycledIndices: PriorityQueue<int, int>
  spaceObjects: List<ArrayPage<SpaceObject>?>
      page 0 -> SpaceObject[128] + slotsTaken
      page 1 -> null (released)
      page 2 -> SpaceObject[128] + slotsTaken
```

Each `ArrayPage<T>` is a class constrained to unmanaged T. Its array stores values inline, while the page owns a mutable occupancy counter. PAGE_SIZE is currently 128, not 1024. The list starts empty with capacity one. Pages are allocated on demand and are never shifted; the directory may retain null holes after releases.

A global slot index maps to its page by integer division by 128 and its local slot by remainder. Direct index lookup requires no hashing. No active-slot list or per-page free stack is used. The ID dictionary contains indices, not copies of SpaceObjects.


### Page layout at a glance

```mermaid
flowchart TB
    ID["Object ID 42"] --> D["ID dictionary: 42 → 258"]
    D --> I["Global slot 258"]
    I -->|"258 / 128 = 2; remainder 2"| L2

    subgraph Directory["Page directory — List of nullable page references"]
        direction LR
        L0["0"] ~~~ L1["1: null"] ~~~ L2["2"]
    end

    L0 --> P0
    L2 --> P2
    subgraph P0["Page 0 — slots 0–127"]
        direction LR
        A0["0"] ~~~ A1["1"] ~~~ A2["2"] ~~~ AX["…"] ~~~ A127["127"]
    end
    subgraph P2["Page 2 — slots 256–383"]
        direction LR
        B0["0"] ~~~ B1["1"] ~~~ B2["2: ID 42"] ~~~ BX["…"] ~~~ B127["127"]
    end

    classDef valid fill:#237a57,stroke:#52b788,color:#fff
    classDef invalid fill:#4b5563,stroke:#9ca3af,color:#fff,stroke-dasharray: 4 3
    classDef lookup fill:#234b78,stroke:#76a9df,color:#fff
    class A0,A2,B0,B2 valid
    class A1,A127,B1,B127,L1 invalid
    class ID,D,I lookup
    class B2 lookup
```

Example: ID 42 resolves to global slot 258, which is local slot 2 in page 2 (integer division and remainder by 128). Green cells are valid objects, grey dashed cells are invalid slots or a released page, and blue highlights the lookup path and its valid destination. The ellipses omit intermediate slots. Page 1 has no allocated array; its directory entry remains null so page 2 retains its index. Each allocated page holds a contiguous array of 128 structs and an occupancy counter (not drawn); different pages need not be contiguous in memory.

### Allocation and deletion

1. IndexQueue returns the smallest recycled index if available, otherwise returns and increments nextIndex. Recycled entries use the index itself as priority. New slots are never pre-enqueued.
2. AddSpaceObjet (current spelling in code) allocates an ID, gets a slot, appends or recreates the corresponding page if necessary, initializes the struct with isValid true, increments slotsTaken, and adds ID -> index.
3. GetSpaceObjectById resolves an ID via the dictionary, then returns a mutable ref into the page. The internal index lookup can intentionally return invalid slots. Missing IDs or absent pages return a shared invalidObject dummy.
4. RemoveSpaceObjectById finds the index, sets isValid false, enqueues the freed index, removes the ID mapping, decrements slotsTaken; empty pages remain until cleanup.

Lower global indices are preferentially reused, encouraging occupancy of earlier pages without moving live objects. Released-page indices remain in the global recycling heap and recreate their page on demand. The old proposed priority queue of pages and local stacks is superseded by this simpler implemented design. No live compaction is planned. One remaining live object can keep an otherwise empty page allocated.

### Complexity

Let r be the number of recycled indices, p the directory length, B the page capacity (128), and a the number of nonempty pages for a future tick.

| Operation | Cost |
| --- | --- |
| Direct slot access | O(1), excluding logging |
| ID lookup | Average O(1) |
| Allocate unused index | O(1) |
| Allocate recycled index | O(log r) |
| Recycle index | O(log r) amortized |
| Add/remove ID mapping | Average O(1), insertion amortized |
| Allocate page | O(B) initialization |
| Release page reference | O(1), excluding GC |
| Page scan | O(p + a * B), plus physical computation |

Occasional heap, dictionary or list resizing copies internal storage. The global recycling heap and directory can retain memory from historical peak usage even after pages are released. The GC may reclaim released arrays only after all references are gone and does not necessarily return memory immediately to the OS.

## Implemented cleanup method; planned scheduling

Cleanup releases pages with zero occupancy and removes trailing null directory entries without shifting live pages. Smallest-free-index allocation preserves the append invariant after trimming. CLEANUP_INTERVALL_SECONDS is 32, but Cleanup is not called by DoTick yet. No continuous-empty grace timer is implemented. Schedule cleanup between worker phases; a periodic scan can release a page that only just became empty. Consider hysteresis only if allocation churn warrants it.

## Planned: tagged simulation commands and command buffer

The basic tagged command manager is now implemented in [CommandManager.cs](../../src/Orbitum/Core/CommandManager.cs). The heading is retained for existing documentation links; the bounded per-tick handoff described below remains planned.

### Implemented command manager

The private readonly SimulationCommand struct contains Type, ObjectId, Vector and PayloadIndex. Pending and processing command lists and their typed spawn payload lists are reused (initial capacity 64). Producers append under commandLock. ProcessCommands serializes dispatch with processLock, swaps both pending/processing pairs under commandLock, clears the new pending lists and then dispatches the captured batch in insertion order. Producers can enqueue new commands during dispatch for a later batch.

| Command | Current implementation |
| --- | --- |
| AccelerateGlobal | Adds a world-space acceleration vector to the target's tick-local accumulator |
| AccelerateRelative | Warning-only stub; no public helper yet |
| Teleport | Replaces position, preserves velocity |
| SetVelocity | Replaces velocity |
| SpawnObject | Uses typed payload index; allocates a stable ID; job-ID-to-object-ID result is still TODO |
| RemoveObject | Removes by stable ID |
| SetOrbit | Warning-only stub |

Existing-target movement commands validate ID lookup and slot validity. Payload indices are logical indices into the matching typed list, not addresses; the tag identifies which list to use. Spawn payloads contain job ID, position, velocity, quaternion and mass. General nonfinite-input validation, explicit payload bounds checks and structured command results remain open.

### Public API and tick semantics

Core currently drains pending commands under simulationLock immediately before each DoTick. ProcessCommandsOnly also permits synchronous command dispatch under the same lock without integrating a tick. The semaphore counts tick requests independently of the pending command list: commands are not bound to particular queued requests yet. Accelerations are additive, remain constant for both endpoint evaluations in the current integrator, and reset after calculation. No new acceleration command means no external acceleration for the next step.

Future AccelerateRelative transforms local acceleration by a normalized orientation into world coordinates at the command boundary. For ordinary objects, disturbances activate Dynamic Mode when hybrid transitions are implemented. Celestial bodies remain permanently Keplerian; reject incompatible motion commands rather than activate Dynamic. Explicit validated trajectory edits are separate. These celestial restrictions are design rules, not yet implemented.

### Remaining work

Bind commands to accepted fixed-step requests using bounded ownership transfer and backpressure; validate numeric inputs and return spawn job results. Add relative acceleration, orbital payloads and tests for invalid/removed targets, ordering, slot reuse, acceleration reset and concurrent submission. Keep commands and payloads paired through swaps. Never retain a payload index beyond its batch or write to the invalidObject dummy.

Commands are a future foundation for replay and network inputs. Serialize explicit fields rather than raw memory or pointers; tick IDs, stable ordering, initial state and authoritative validation remain necessary. Command order alone does not guarantee bitwise cross-platform determinism.

## Planned: externally clocked simulation thread

The owner has selected a dedicated Orbitum simulation thread from the initial movement implementation, externally triggered by the host rather than by an internal wall-clock loop. Godot initially requests fixed steps from its physics callback; a headless host, test harness or independent scheduler can later supply requests through the same boundary. Orbitum has no dependency on Godot or its render loop. The dedicated thread is the sole owner of mutable simulation state while running; page workers are delegated independent calculation work and joined before publication.

~~~mermaid
sequenceDiagram
    participant H as Host / Godot
    participant Q as Bounded request queue
    participant S as Orbitum owner thread
    H->>Q: TryRequestTick(command buffer)
    Q-->>H: Accepted (or full)
    Q->>S: Wake and consume request
    Note over H: Gameplay and rendering continue
    S->>S: Ordered commands, fixed step, join workers
    S-->>H: Publish completed snapshot and events
    Note over S: Block until another request or shutdown
~~~

### Time and scheduling

- Configure a positive fixed rate for a run, with dt = 1 / TPS. Twenty TPS (50 ms) and sixty TPS (approximately 16.67 ms) are initial benchmark candidates, not measured targets or a fixed product requirement. Also compare 30 and 120 TPS if useful. The simulation tick counter advances only when a complete step succeeds; derive simulation time from the initial epoch and completed step count. Never advance the authoritative time merely because a request arrived.
- Godot initially acts as the external clock in _PhysicsProcess, not _Process. If host and Orbitum rates match, submit one request per physics callback; otherwise maintain a fixed-step accumulator on the host. For example, 60 host physics callbacks per second can drive a 20 TPS Orbitum by requesting one step per three callbacks. Godot's local physics rate and Orbitum's rate need not match.
- The host requests work without waiting for its completion on the render/main thread. A dedicated worker waits on a blocking synchronization primitive (e.g. SemaphoreSlim with cancellation) or a bounded blocking queue, never busy-polls. Every accepted request represents exactly one fixed step, even if its command batch is empty. Do not require a gameplay command to advance time.
- Fixed simulation time is distinct from monotonic wall-clock scheduling and render time. A host callback or rendering stall can delay request production; an external clock cannot guarantee real-time progression if its producer stalls. Godot may issue catch-up requests within its own physics-step limits. A future independent monotonic scheduler can drive the same worker when tighter wall-clock independence is needed.
- Do not automatically increase dt, reduce the integration rate based on load, or stretch a step to match frame duration. Variable dt can undermine Verlet accuracy and long-term stability. Reduce nonessential queries/publication/render work, use lazy Kepler propagation, and profile before increasing load. A deliberate change of fixed rate at a controlled session boundary is a separate configuration decision.

The current prototype already uses SemaphoreSlim(0), CancellationTokenSource and a dedicated Thread with manual Space-key requests. Its semaphore is unbounded; the implemented pending command lists are drained independently of individual tick requests. The host does not yet retain/join the thread or call Stop on exit. The following describes the target extension.

### Request handoff and backpressure

Illustrative API (not implemented): TryRequestTick accepts a sealed CommandBuffer and returns acceptance or a status such as QueueFull/Stopped; the worker privately runs PhysicsTick(fixedDt, commands). Associate each accepted request with an ordered tick number and the exact batch for that step. Queue insertion and notification must be atomic with respect to ownership: a signal alone must not race ahead of the batch, and the worker must not execute unaccepted requests. Do not use a single coalescing boolean event as a queue for multiple ticks.

Use a bounded FIFO queue of pending requests (in addition to the single in-flight step). Start with a small configurable backlog; a candidate is two pending steps, to be tuned from measured latency and throughput. The host must not create an unbounded backlog. With an occasional overrun, accepted steps may be processed back-to-back to catch up. If the queue is full, return backpressure immediately: no command batch is silently accepted, overwritten or lost. Keep rejected one-shot commands pending for a later accepted step in order; continuous inputs need an explicit per-step sampling policy. Cap host catch-up debt as well, so overload cannot simply move from the worker queue to an unbounded producer queue.

Initial proposed overload policy: prefer bounded catch-up and then explicit slow simulation relative to wall time over unstable dt or blocking rendering. When debt is capped/discarded, discard only unscheduled wall-time demand, not already accepted ticks or one-shot commands. Do not fabricate skipped authoritative tick numbers. Expose lag/overload metrics and let the host decide whether to pause or surface a warning. Sustained overload cannot be solved by buffering. Exact queue/debt capacities and overload thresholds remain configurable and unmeasured.

Use reusable buffers with exclusive ownership transfer. With at most one in-flight batch and no queued batch, producer and consumer can use two buffers; additional pending requests require additional owned buffers or copies. A successful submission transfers ownership until the consumer returns/releases it; a rejected submission leaves ownership with the caller. Do not clear, modify or recycle submitted commands or payload arrays while queued or executing. Publish buffer-return/completion independently of render snapshots. Commands submitted during a running step belong to a future step. A one-shot action is executed once; held thrust is sampled and supplied per accepted step (including catch-up steps), not accidentally duplicated or stopped due to render rate.

### Snapshot publication and smooth rendering

The current triple-buffer publication exposes IDs, relative positions and rotations after all page workers join; timestamp and velocity metadata are not included. The target is to publish completed, timestamped snapshots (tick number, simulation time, stable IDs, positions, velocities and orientations as required). The host reads immutable snapshots or leased read-only buffers, never live mutable SpaceObject refs. An atomic reference swap with immutable data is a simple starting point; pooled/double/triple buffers require reader lifetime management so a writer never overwrites a buffer still being read. Do not assume a two-buffer swap alone makes concurrent reading safe. Keep reliable lifecycle/command-result events separately from latest-state publication so dropping an intermediate render snapshot cannot lose events. Snapshot creation and copying costs must be measured; publish only the required data, not necessarily a second entire universe.

Godot renders from the latest two suitable snapshots at a presentation time normally delayed by about one simulation step (50 ms at 20 TPS; about 16.67 ms at 60 TPS), potentially more if delivery jitter requires it. Match objects by stable ID and use the actual snapshot timestamps, not the number of rendered frames:

~~~text
alpha = clamp((renderSimulationTime - tPrevious) / (tCurrent - tPrevious), 0, 1)
position = previousPosition + (currentPosition - previousPosition) * alpha
rotation = Slerp(previousRotation, currentRotation, alpha)
~~~

Use a monotonic presentation clock mapped onto simulation time with an interpolation delay. If no newer snapshot is available, initially clamp/hold the latest state; bounded extrapolation or local-player prediction can be added later. Handle equal timestamps and missing history explicitly. A stalled simulation may visibly freeze or slow down, rather than rendering an invented authoritative trajectory. Interpolate only continuous trajectories; reset history for teleportation, explicit discontinuous orbit changes, spawn/despawn or incompatible reference changes. Subtract a common observer origin in double precision before converting to Godot floats; never interpolate coordinates expressed in mismatched origins. Keplerian trajectories may later be evaluated directly at the presentation time from immutable orbital data. Render interpolation is visual only and must not feed back into physical state.

Godot scene-tree/node updates stay on the appropriate Godot thread. The Orbitum owner and page workers must not call arbitrary Godot APIs; bridge logging/events safely if necessary. At 20 TPS and 120 render FPS there are on average six rendered frames per simulation interval; interpolation is cheap vector arithmetic, but node updates, snapshot copying and synchronization may dominate. Profile rather than assume cost. Godot local collisions and the authoritative simulation remain separate concerns; define their timing/impulse handoff before integrating collision gameplay.

### Lifecycle and verification

Start the worker explicitly after initialization; reject requests before startup and after shutdown begins. Stop accepting requests, wake a blocked worker via cancellation, finish or explicitly cancel queued work according to a documented shutdown policy, join the worker, then dispose synchronization primitives and buffers. No orphaned threads, busy waits or silent exceptions; report worker failures to the host and stop further mutation rather than publish a partial tick. Avoid joining the worker from itself. Synchronous stepping may remain a test/internal helper when the worker is not running; it must not compete with the owner thread.

Test empty batches, ordered bursts, rejected submissions, buffer lifetime, same-object commands, one-shot versus held input, fixed dt despite variable render rate, catch-up/overload, shutdown while idle and while busy, worker failure, snapshot consistency and interpolation discontinuities. Measure request-to-start latency, tick execution time (including workers/publication), backlog depth, wall/simulation lag, CPU/GC and missed deadlines. For real-time operation at a configured rate, average work must fit within the step budget with enough headroom for jitter. A dedicated thread does not create extra CPU capacity.

## Implemented: fixed-step parallel simulation

At the configured 60 TPS, DoTick derives t = PassedTicks * dt and runs two synchronous page-parallel passes. Both skip null/empty pages and invalid slots. The first uses Parallel.ForEach to call DynamicPhysicsStep_CalcNext(dt, t), storing NextPosition and NextVelocity and clearing external acceleration. The second uses indexed Parallel.For to apply both staged values, calculate relative float coordinates (currently zero origin), and write SpaceObjectOutput values into the corresponding page bucket. The return from each parallel loop is a synchronization barrier. The owner publishes outputs and increments PassedTicks.

~~~mermaid
flowchart TD
    A["Drain commands under simulationLock"] --> B["Parallel.ForEach: calculate next position and velocity"]
    B --> C["All calculation workers complete"]
    C --> D["Grow exclusive Next output buffer if needed"]
    D --> E["Parallel.For: apply state, calculate relative position, fill page buckets"]
    E --> F["All output workers complete"]
    F --> G["Publish completed buffer; clear new write buffer"]
    G --> H["Increment tick counter"]
~~~

The full Velocity Verlet formula is implemented with two acceleration evaluations at t and t + dt; gravity currently returns zero, so motion is constant-acceleration within a tick. All valid objects currently use the dynamic integrator; hybrid mode dispatch is not implemented.

Parallel.For uses worker scheduling, not one dedicated thread per page. Benchmark sequential versus parallel paths, especially for small populations; 128 is a design choice, not a measured optimum. Do not mutate the page directory, ID map, slot allocator or object lifetimes while workers run. Public mutable ref APIs remain unsafe for unrestricted concurrent use.

### Planned gravity extension

Evaluate permanently Keplerian celestial sources in parent-before-child order at both endpoints before workers start; publish immutable source data and, if needed, a time-consistent spatial index. Ordinary objects have no gravitational feedback on sources. Therefore each worker can complete a full Verlet calculation independently without a global barrier between the two acceleration evaluations. The implemented CalcNext/Apply separation remains useful for consistent staged state and output. Cleanup scheduling, spatial queries and mode transitions are future work.

## Planned: page-local rendering snapshot buckets

The page-local snapshot buckets and triple-buffer handoff are now implemented in Simulation.cs. The heading is retained to preserve existing links. Each buffer is a List<List<SpaceObjectOutput>>; each inner list corresponds to a page index and starts with capacity PAGE_SIZE (128). A value output contains Id, RelativePosition and Rotation, not live SpaceObject references.

### Implemented triple buffering

| Role | Ownership |
| --- | --- |
| Next | Simulation owner and workers; exclusively writable |
| Current | Completed output awaiting retrieval |
| Requested | Godot reader; must be treated as read-only |

Only Next is grown before the parallel output pass; each worker writes its own bucket. Buffers retain their high-water capacity and empty buckets. After workers join, the owner swaps Next and Current under spaceObjectOutputsLock and sets newOutputAvailable. It clears the new Next outside the lock. RequestSpaceObjectOutput returns null if no new publication exists; otherwise it swaps Current and Requested under the same lock, clears the old Requested (now Current), resets the flag and returns the new Requested. The current clearing inside the reader lock is redundant but intentional in the reviewed implementation.

~~~mermaid
flowchart LR
    W["Next: exclusive writing"] -->|"publish / locked swap"| P["Current: latest complete output"]
    P -->|"request / locked swap"| R["Requested: reader owns"]
    R -->|"old reader buffer returned"| P
    P -->|"old published buffer returned"| W
~~~

There is no flattening, per-object lock, ConcurrentBag or output-array copy at handoff. Capacity growth happens only when an exclusively writable buffer needs more page buckets. At stable capacity the bucket lists are reused; this does not prove that the entire tick is allocation-free. Publication swap is constant work; clearing lists costs at least a pass over retained buckets, and the current request also clears buckets inside its lock.

### Reader contract and limitations

Exactly one reader may retain one requested buffer until its next successful request. A null result does not revoke the previous buffer. The reader must finish using its earlier lists before a successful request and must never mutate them. The API returns mutable lists and relies on this contract; independent concurrent readers or retaining two snapshots for interpolation are not supported. Intermediate unrequested publications can be overwritten. The buffers contain no tick/time metadata yet; add it before timestamp-based interpolation. Do not use the snapshot channel for reliable lifecycle events.

Godot currently requests and prints outputs on Space rather than updating scene nodes. It may read an earlier completed tick because requests are asynchronous. Relative positions are calculated with a zero origin, not a moving observer. Actual rendering, interpolation, read-only API/leases if required, buffer trimming and stress tests remain open.

### First movement milestone — 2026-12-03

Owner-reported runtime log shows two spawned objects advancing through 36 observed completed states (tick counter reached 37). At tick 36, with dt = 1/60 s and zero acceleration, object 1 moves from (0,0,0) at velocity (1,1,0) to (0.6,0.6,0); object 2 moves from (10,9,8) at velocity (0,0,1) to approximately (10,9,8.6). These match the reported float outputs. The initial null output is consistent with the asynchronous handoff; interleaved logs are expected. The submitted log contains zero quaternions, while the currently pushed SpaceEngine.cs initializes both test objects with Quaternion.Identity; the updated rotation was not independently run.

This is the first end-to-end command-to-motion-to-Godot-output milestone, not proof of gravity, acceleration tests, rendering, multi-page scalability, thread-safety under stress or benchmark performance.

Sequential tests now cover sparse pages, page growth/reuse, snapshot lifetime and skipped publications. Concurrent slow-reader stress and sequential/parallel equivalence remain open. With p retained bucket slots and k valid objects, consumer traversal is O(p + k). Benchmark tick latency, GC and lock hold time.

## Planned: gravity, coordinates and integration

Start with a dominant gravitational source per object, with stable append-only celestial sources where practical; avoid naive all-pairs gravity. **Design decision (2026-12-03): every celestial body (star, planet, moon and other designated gravitational source) is permanently Keplerian and can never enter Dynamic Mode.** A parentless root uses a prescribed reference state rather than a fictitious Kepler orbit. Ordinary SpaceObjects do not contribute gravity to celestial bodies. Stable parent IDs can represent relationships, with explicit detach/reparent behavior on deletion. This is a target design, not a claim that the celestial hierarchy or gravity implementation exists.

The chosen planned physics architecture is hybrid: Dynamic Mode uses fixed-step Velocity Verlet for active motion; Keplerian Mode evaluates unperturbed orbital trajectories from a reference epoch without per-tick integration. Only ordinary SpaceObjects transition on external disturbances or local interactions, with a configurable quiet interval (initial proposal: ten simulation seconds). Celestial bodies are excluded from these transitions; reject dynamic activation and incompatible motion commands targeting them. Invalid celestial orbits must be rejected or reported, never integrated dynamically. Mode-specific state must remain compatible with the unmanaged object pool. See [physics and orbital simulation](physics.md) for the mathematical specification, state invariants, activation policy and tests.

Keep absolute position/velocity in double precision and use SI units. A stable per-observer origin may produce relative float coordinates after subtraction in double precision. The current relative-position field can represent one view; multiple observers need separate outputs or on-demand queries rather than overwriting one shared value. Fuse coordinate calculation into the object update when the reference origin matches the intended tick time. Otherwise compute after the reference state is finalized. Godot should rebase its local physics origin only when necessary, preserving velocities and resetting interpolation as appropriate. Use quaternion rotation and add angular velocity as needed.

Orbitum should provide physical snapshots and IDs; Godot owns local gameplay, collisions and semantic data. Choose one authority for each physical state. Start multiplayer with a single authoritative host and separate physical/gameplay replication; see [networking](../networking.md).

## Source-review notes and validation

- Current invalidObject is one mutable dummy per Simulation instance. It can be overwritten or written by competing callers. Treat missing results as read-only/invalid; consider safe lookup APIs or a thread-local dummy if necessary.
- A returned ref can refer to a recycled slot or keep a released page alive. Persist IDs instead, and validate identity when re-resolving. A generational handle system is not implemented.
- Negative indices are explicitly outside the current internal contract; guarding them is an optional hardening step.
- The public validity flag and page counters rely on caller discipline. Protect lifecycle invariants and avoid duplicate recycling. The private explicit-ID overload would need validation and counter reconciliation if exposed for loading/replication.
- Verify vector arithmetic, quaternion initialization and numerical input validation. These observations are not code changes.
- Test empty and missing lookups, allocation across 128/129 boundaries, recycling the smallest free index, page release/recreation, unchanged surviving indices, duplicate removal, and stale-reference behavior.
- Test delayed release and rapid occupancy oscillation; then compare sequential/parallel results and verify consistent gravity and external snapshots.
- First dense Dynamic-only tick benchmark recorded: 100,000 objects, 1.241 ms/tick. See [performance history](performance.md). Sparse scans, allocator churn, GC, latency distributions and scaling remain to be measured.
