# Orbitum — implementation and simulation architecture

> Reviewed 2026-12-04. Written by ChatGPT (OpenAI) from the owner's design decisions, source on main and owner-reported runtime output. Source includes automatic tick requests, Godot transform sync and ship input. Gravity, orbital propagation and the local vertical slice remain planned. See the [review checkpoint](../ai-documentation-workflow.md#review-checkpoint).

## Purpose and boundaries

Orbitum is intended as a reusable C# large-world simulation engine. Its current source is located in `src/Orbitum` within the Godot C# project, without direct Godot API dependencies. A separate library/project is a future packaging option. Core waits for host requests and steps the simulation at a fixed dt of 1/60 s. The [Godot bridge](../architecture.md#godot-bridge) supplies those requests from a frame-time accumulator and consumes the latest completed output through a physics callback.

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

Both the 2026-12-03 owner-reported run and the 2026-12-04 standalone .NET 8 run passed all 20 tests (nine SpaceObject tests and eleven Simulation tests, including the performance measurement). Tests live in the relevant classes and can exercise private storage/cleanup implementation details. Simulation coverage includes lifecycle, index reuse, sparse and released pages, empty ticks, tick counts, snapshot lifetime and growth, removal/recycling, deterministic analytic motion and unique outputs for 1,000 and 100,000 objects. The snapshot tests use sequential tick/request calls. Concurrent snapshot consumers, the command manager and the Godot bridge still lack dedicated tests. See [performance history](performance.md) for measurement scope.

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
| NextPosition, NextVelocity | Vector3d | Public staging fields for two-phase integration |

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

Let r be the number of recycled indices, p the directory length, B the page capacity (128), and a the number of nonempty pages scanned per tick.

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

<a name="planned-tagged-simulation-commands-and-command-buffer"></a>

## Tagged simulation commands and command buffer

The basic tagged command manager is implemented in [CommandManager.cs](../../src/Orbitum/Core/CommandManager.cs). Bounded per-tick handoff remains planned.

### Implemented command manager

The private readonly SimulationCommand struct contains Type, ObjectId, Vector and PayloadIndex. Pending and processing command lists and their typed spawn payload lists are reused (initial capacity 64). Producers append under commandLock. ProcessCommands serializes dispatch with processLock, swaps both pending/processing pairs under commandLock, clears the new pending lists and then dispatches the captured batch in insertion order. Producers can enqueue new commands during dispatch for a later batch.

| Command | Current implementation |
| --- | --- |
| AccelerateGlobal | Adds a world-space acceleration vector to the target's tick-local accumulator |
| AccelerateRelative | Warning-only stub; no public helper yet |
| Teleport | Replaces position, preserves velocity |
| SetVelocity | Replaces velocity |
| SpawnObject | Uses a typed payload index, allocates a stable ID and adds a job ID/object ID pair to the concurrent completion bag |
| RemoveObject | Removes by stable ID |
| SetOrbit | Warning-only stub |

Existing-target movement commands validate ID lookup and slot validity. Payload indices are logical indices into the matching typed list, not addresses; the tag identifies which list to use. Spawn payloads contain job ID, position, velocity, quaternion and mass. General nonfinite-input validation, explicit payload bounds checks and structured command results remain open.

The success path uses a `ConcurrentBag<(ulong, ulong)>` for completion. Godot matches results by job ID, since the bag offers no FIFO guarantee. Failure results and orphan cleanup remain open.

### Public API and tick semantics

Core drains pending commands under `simulationLock` immediately before each `DoTick`. `ProcessCommandsOnly` also permits synchronous command dispatch from the caller thread under the same lock without integrating a tick. The semaphore counts tick requests independently of the pending command list. If the producer outruns command processing, one step can receive multiple input samples and a later step can receive none. Processed accelerations add together, stay constant for both endpoint evaluations and reset during calculation.

Future AccelerateRelative transforms local acceleration by a normalized orientation into world coordinates at the command boundary. For ordinary objects, disturbances activate Dynamic Mode when hybrid transitions are implemented. Celestial bodies remain permanently Keplerian; reject incompatible motion commands rather than activate Dynamic. Explicit validated trajectory edits are separate. These celestial restrictions are design rules, not yet implemented.

### Remaining work

Bind commands to accepted fixed-step requests using bounded ownership transfer and backpressure. Validate numeric inputs and add structured failure results. Add relative acceleration, orbital payloads and tests for invalid/removed targets, ordering, slot reuse and concurrent submission. Keep commands and payloads paired through swaps. Never retain a payload index beyond its batch or write to the invalidObject dummy.

Commands are a future foundation for replay and network inputs. Serialize explicit fields rather than raw memory or pointers; tick IDs, stable ordering, initial state and authoritative validation remain necessary. Command order alone does not guarantee bitwise cross-platform determinism.

<a name="planned-externally-clocked-simulation-thread"></a>

## Externally clocked simulation thread

In simulation mode the host drives a dedicated Orbitum thread. The current branch has a hardcoded unit-test startup toggle instead. When simulation mode is selected, `SpaceEngine._EnterTree()` starts the worker, which blocks on `SemaphoreSlim(0)` with cancellation. The scheduler uses a `_Process` accumulator and can issue multiple fixed 1/60 s requests in one Godot frame. It invokes registered nodes' `_orbitum_update(dt)` callbacks before each request. `_PhysicsProcess` reads completed output independently.

Core serializes command processing and ticks with `simulationLock`. Page workers join before publication. Godot cancels and joins the worker on tree exit. The semaphore has no practical backlog bound, the accumulator has no catch-up cap, and cancellation offers no explicit policy for already queued requests. The following diagram shows the proposed bounded handoff. A headless host, test harness or independent scheduler could use the same host boundary.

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
- If a future host clock uses physics callbacks, matching rates permit one request per callback. Different rates can use an accumulator. For example, 60 host physics callbacks per second can drive 20 TPS by requesting one step per three callbacks.
- The host requests work without waiting for its completion on the render/main thread. A dedicated worker waits on a blocking synchronization primitive (e.g. SemaphoreSlim with cancellation) or a bounded blocking queue, never busy-polls. Every accepted request represents exactly one fixed step, even if its command batch is empty. Do not require a gameplay command to advance time.
- Fixed simulation time is distinct from monotonic wall-clock scheduling and render time. A host callback or rendering stall can delay request production; an external clock cannot guarantee real-time progression if its producer stalls. Godot may issue catch-up requests within its own physics-step limits. A future independent monotonic scheduler can drive the same worker when tighter wall-clock independence is needed.
- Do not automatically increase dt, reduce the integration rate based on load, or stretch a step to match frame duration. Variable dt can undermine Verlet accuracy and long-term stability. Reduce nonessential queries/publication/render work, use lazy Kepler propagation, and profile before increasing load. A deliberate change of fixed rate at a controlled session boundary is a separate configuration decision.

### Request handoff and backpressure

Illustrative API (not implemented): TryRequestTick accepts a sealed CommandBuffer and returns acceptance or a status such as QueueFull/Stopped; the worker privately runs PhysicsTick(fixedDt, commands). Associate each accepted request with an ordered tick number and the exact batch for that step. Queue insertion and notification must be atomic with respect to ownership: a signal alone must not race ahead of the batch, and the worker must not execute unaccepted requests. Do not use a single coalescing boolean event as a queue for multiple ticks.

Use a bounded FIFO queue of pending requests (in addition to the single in-flight step). Start with a small configurable backlog; a candidate is two pending steps, to be tuned from measured latency and throughput. The host must not create an unbounded backlog. With an occasional overrun, accepted steps may be processed back-to-back to catch up. If the queue is full, return backpressure immediately: no command batch is silently accepted, overwritten or lost. Keep rejected one-shot commands pending for a later accepted step in order; continuous inputs need an explicit per-step sampling policy. Cap host catch-up debt as well, so overload cannot simply move from the worker queue to an unbounded producer queue.

Initial proposed overload policy: prefer bounded catch-up and then explicit slow simulation relative to wall time over unstable dt or blocking rendering. When debt is capped/discarded, discard only unscheduled wall-time demand, not already accepted ticks or one-shot commands. Do not fabricate skipped authoritative tick numbers. Expose lag/overload metrics and let the host decide whether to pause or surface a warning. Sustained overload cannot be solved by buffering. Exact queue/debt capacities and overload thresholds remain configurable and unmeasured.

Use reusable buffers with exclusive ownership transfer. With at most one in-flight batch and no queued batch, producer and consumer can use two buffers; additional pending requests require additional owned buffers or copies. A successful submission transfers ownership until the consumer returns/releases it; a rejected submission leaves ownership with the caller. Do not clear, modify or recycle submitted commands or payload arrays while queued or executing. Publish buffer-return/completion independently of render snapshots. Commands submitted during a running step belong to a future step. A one-shot action is executed once; held thrust is sampled and supplied per accepted step (including catch-up steps), not accidentally duplicated or stopped due to render rate.

### Snapshot publication and smooth rendering

The current triple-buffer publication exposes IDs, relative positions and rotations after all page workers join; timestamp and velocity metadata are not included. The target is to publish completed, timestamped snapshots (tick number, simulation time, stable IDs, positions, velocities and orientations as required). The host reads immutable snapshots or leased read-only buffers, never live mutable SpaceObject refs. An atomic reference swap with immutable data is a simple starting point; pooled/double/triple buffers require reader lifetime management so a writer never overwrites a buffer still being read. Do not assume a two-buffer swap alone makes concurrent reading safe. Keep reliable lifecycle/command-result events separately from latest-state publication so dropping an intermediate render snapshot cannot lose events. Snapshot creation and copying costs must be measured; publish only the required data, not necessarily a second entire universe.

The bridge currently applies the latest available transform through physics callbacks, with Godot's built-in physics interpolation enabled. For the planned Orbitum interpolation, render from the latest two suitable snapshots at a presentation time normally delayed by about one simulation step (50 ms at 20 TPS or about 16.67 ms at 60 TPS). Increase the delay if delivery jitter requires it. Match objects by stable ID and use the actual snapshot timestamps:

~~~text
alpha = clamp((renderSimulationTime - tPrevious) / (tCurrent - tPrevious), 0, 1)
position = previousPosition + (currentPosition - previousPosition) * alpha
rotation = Slerp(previousRotation, currentRotation, alpha)
~~~

Use a monotonic presentation clock mapped onto simulation time with an interpolation delay. If no newer snapshot is available, initially clamp/hold the latest state; bounded extrapolation or local-player prediction can be added later. Handle equal timestamps and missing history explicitly. A stalled simulation may visibly freeze or slow down, rather than rendering an invented authoritative trajectory. Interpolate only continuous trajectories; reset history for teleportation, explicit discontinuous orbit changes, spawn/despawn or incompatible reference changes. Subtract a common observer origin in double precision before converting to Godot floats; never interpolate coordinates expressed in mismatched origins. Keplerian trajectories may later be evaluated directly at the presentation time from immutable orbital data. Render interpolation is visual only and must not feed back into physical state.

Godot scene-tree/node updates stay on the appropriate Godot thread. The Orbitum owner and page workers must not call arbitrary Godot APIs; bridge logging/events safely if necessary. At 20 TPS and 120 render FPS there are on average six rendered frames per simulation interval; interpolation is cheap vector arithmetic, but node updates, snapshot copying and synchronization may dominate. Profile rather than assume cost. Godot local collisions and the authoritative simulation remain separate concerns; define their timing/impulse handoff before integrating collision gameplay.

### Lifecycle and verification

Startup, cancellation and joining are implemented in the Godot host. Attaching a worker lifecycle to request acceptance, defining what happens to queued work, reporting worker failures and disposing synchronization primitives and buffers remain planned. Synchronous stepping may remain a test/internal helper when the worker is idle.

Test empty batches, ordered bursts, rejected submissions, buffer lifetime, same-object commands, one-shot versus held input, fixed dt despite variable render rate, catch-up/overload, shutdown while idle and while busy, worker failure, snapshot consistency and interpolation discontinuities. Measure request-to-start latency, tick execution time (including workers/publication), backlog depth, wall/simulation lag, CPU/GC and missed deadlines. For real-time operation at a configured rate, average work must fit within the step budget with enough headroom for jitter. A dedicated thread does not create extra CPU capacity.

## Implemented: fixed-step parallel simulation

At the configured 60 TPS, DoTick derives t = PassedTicks * dt and runs two synchronous page-parallel passes. Both skip null/empty pages and invalid slots. The first uses Parallel.ForEach to detach previously invalid links, snapshot parent-velocity caches, repair direct links and call DynamicPhysicsStep_CalcNext(dt, t), storing immutable phase-two inputs and clearing external acceleration. The second uses indexed Parallel.For to traverse repaired parent chains, compute local velocity corrections and apply staged values, calculate relative float coordinates (currently zero origin), and write SpaceObjectOutput values into the corresponding page bucket. The return from each parallel loop is a synchronization barrier. The owner publishes outputs and increments PassedTicks.

~~~mermaid
flowchart TD
    A["Drain commands under simulationLock"] --> B["Parallel.ForEach: repair direct links, snapshot caches, calculate next state"]
    B --> C["All calculation workers complete"]
    C --> D["Grow exclusive Next output buffer if needed"]
    D --> E["Parallel.For: collect parent deltas, correct velocity, apply state and fill buckets"]
    E --> F["All output workers complete"]
    F --> G["Publish completed buffer; clear new write buffer"]
    G --> H["Increment tick counter"]
~~~

The full Velocity Verlet formula is implemented with two acceleration evaluations at t and t + dt; gravity currently returns zero, so motion is constant-acceleration within a tick. All valid objects currently use the dynamic integrator; hybrid mode dispatch is not implemented.

Parallel.For schedules work on shared workers. The [reported page-size comparison](performance.md#repeated-comparison-p02-64--128--256) supports retaining 128 slots for the tested dense workload. The sequential/parallel crossover and optimal size for sparse or gravitational workloads remain open. Keep the page directory, ID map, slot allocator and object lifetimes stable while workers run. Public mutable ref APIs remain unsafe for unrestricted concurrent use.

### Planned gravity extension

Evaluate permanently Keplerian celestial sources in parent-before-child order at both endpoints before workers start; publish immutable source data and, if needed, a time-consistent spatial index. Ordinary objects have no gravitational feedback on sources. Therefore each worker can complete a full Verlet calculation independently without a global barrier between the two acceleration evaluations. The implemented CalcNext/Apply separation remains useful for consistent staged state and output. Cleanup scheduling, spatial queries and mode transitions are future work.

<a name="planned-page-local-rendering-snapshot-buckets"></a>

## Page-local rendering snapshot buckets

The page-local snapshot buckets and triple-buffer handoff are implemented in Simulation.cs. Each buffer is a List<List<SpaceObjectOutput>>. Each inner list corresponds to a page index and starts with capacity PAGE_SIZE (128). Each record copies Id, RelativePosition and Rotation from the live object.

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

Godot consumes output in `SpaceEngine._PhysicsProcess`. It may see an earlier completed tick because the producer runs asynchronously. It copies transforms before applying them in each node's physics callback. Relative positions are calculated with a zero origin. Timestamped Orbitum interpolation, read-only API/leases if required, buffer trimming and concurrent stress tests remain open.

### First movement milestone — 2026-12-03

The owner's console log showed two spawned objects advancing through 36 observed completed states (tick counter reached 37). At tick 36, with dt = 1/60 s and zero acceleration, object 1 moves from (0,0,0) at velocity (1,1,0) to (0.6,0.6,0), and object 2 moves from (10,9,8) at velocity (0,0,1) to approximately (10,9,8.6). These match the reported float outputs. The initial null output and interleaved logs are consistent with asynchronous handoff. The log contains zero quaternions. The console milestone's committed setup used Quaternion.Identity for both objects, and that setup was subsequently replaced by the scene-node bridge.

This is the first end-to-end command-to-motion-to-Godot-output milestone, not proof of gravity, acceleration tests, rendering, multi-page scalability, thread-safety under stress or benchmark performance.

Sequential tests now cover sparse pages, page growth/reuse, snapshot lifetime and skipped publications. Concurrent slow-reader stress and sequential/parallel equivalence remain open. With p retained bucket slots and k valid objects, consumer traversal is O(p + k). Benchmark tick latency, GC and lock hold time.

## Implemented: parenting and hierarchy repair

Source: [SpaceObject.cs](../../src/Orbitum/Simulation/SpaceObject.cs), [Simulation.cs](../../src/Orbitum/Simulation/Simulation.cs), [ArrayPage.cs](../../src/Orbitum/Simulation/ArrayPage.cs).

### Data and motion semantics

- A SpaceObject stores a single stable `parentId` (0 means none), `isPlanet`, `isParentPlanet`, `parentIsInvalid` and `parentTreeWasChanged`. No child lists or managed references are stored in the struct. Ancestors are resolved by ID, not recycled slot index.
- Positions remain absolute double-precision coordinates. Each object integrates its own stored Velocity; phase two adds the position deltas of all ordinary ancestors. Planet ancestors contribute no motion delta or velocity to descendants, but traversal continues through them to ordinary ancestors above. `isPlanet` is currently a motion-filter flag, not an implemented Keplerian mode or gravity source.
- `SetParent` currently resets Velocity to zero when attaching to an ordinary parent and leaves it unchanged for a planet parent. The parentVelocity argument is currently unused. Keep-global-velocity and match-parent-velocity modes are a future API idea, not implemented.
- Explicit `RemoveParent` reconnects to a valid removed parent's higher parent when one exists, preserving the child's own velocity and adding only the skipped ordinary parent's velocity. Skipped planets contribute zero. When there is no valid higher parent, it detaches and adds the cached inherited velocity. Cache/flag settlement occurs through the tick pipeline; do not assume immediate cache consistency for chains of direct mutations. A mismatched valid parent ID is logged and rejected.
- `SafedParentVelocity` holds the inherited ordinary-ancestor velocity (subject to the repair-tick limitation below). `PreTickSafedParentVelocity` is its phase-one snapshot. `PreTickVelocity`, `NextVelocity`, `PositionDelta` and `RotationDelta` are staged inputs; `NextVelcoityParentFix` is a local correction consumed and cleared by Apply. Rotation deltas are placeholders; rotational inheritance and rotational physics are not implemented.

### Two-phase deletion repair

Deletion removes the ID from the live lookup, recycles the slot and records its former parent ID in `deletedObjectIdToParentId` until the end of the next tick. The dictionary records links, not deleted velocities. The owner must finish storage/hierarchy mutations outside the parallel passes.

1. Phase one handles previously invalid parents, resets repair flags, snapshots inherited velocity caches, follows deleted-ID links recursively to the first surviving ancestor (if any), and updates the direct parent/planet flag. If no ancestor survives, it marks the link invalid; the next tick detaches it. It then calculates local Verlet staging and deltas.
2. After the barrier, phase two traverses the repaired live chain, skipping planet motion, accumulating pre-tick and next velocities and filling a reusable delta list owned by the current page worker. It never needs a child list or a parent-before-child worker order.
3. For a successfully repaired direct link, isolate only its leading gap: restored velocity = target.PreTickSafedParentVelocity - newParent.PreTickSafedParentVelocity - newParent.PreTickVelocity (omit the last term for a planet). This uses immutable snapshots rather than another worker's updated cache. Apply adds this local correction to NextVelocity once and resets it.
4. The inherited cache uses the sum of remaining next velocities on ordinary ticks. For a directly repaired or invalid link, it temporarily preserves the extracted loss (old cached inherited velocity minus the remaining pre-tick ancestor velocities). The repair tick's position uses surviving deltas, not the removed ancestors' deltas. The next settled tick uses the corrected local velocities. After the workers finish, the deleted-ID map is cleared and output is published.

Example: A -> B -> C -> D -> E -> F, local velocities 1 through 6. Delete B and D in one batch. A -> C -> E -> F remains; A absorbs 2, C absorbs 4. A's corrected effective velocity is 3 + 7 + 5 + 6 = 21, not 25. The regression test expects A at x=36 on the repair tick and x=57, 78, 99 on subsequent ticks (dt=1 s).

### Complexity and ownership

With N valid objects and maximum ancestor depth H, ordinary traversal costs O(N + sum of depths) = O(N(H+1)) worst case, in addition to retained page scanning/output work. For N objects in equal chains of length L, ancestor visits total N(L-1)/2; at fixed N this grows linearly with L, while a single growing chain has quadratic traversal cost. ID lookups are expected O(1); repair walks the deleted links for each affected direct child. The local gap correction itself uses one surviving-parent lookup and constant arithmetic. Page-local lists reuse capacity (initial capacity 4), and the deleted-ID map scales with the batch. No global topological sort or child adjacency structure is required.

### Known limitations and caller contract

- **Parent deletions in consecutive simulation ticks are unsupported.** Stale inherited-velocity caches can yield incorrect motion if another parent is deleted before a settling tick. Multiple deletions within one tick (including separate or contiguous gaps) are supported. Require at least one complete deletion-free simulation tick between ticks containing parent deletions. Example: delete at tick 10, settle at tick 11, delete again at tick 12. This is a caller contract, not enforced in source.
- **Proposed workaround (not implemented):** at the authoritative command/lifecycle boundary, track whether the preceding tick processed parent deletions. If so, queue new deletion requests instead of removing the objects; process the pending batch after one complete deletion-free tick. A conservative first implementation may gate all object removals rather than determine which have descendants. Preserve command ordering/lifetime semantics, define what happens to later commands targeting pending objects, and test continuous requests and batch repair. At 60 TPS the minimum deferral is one tick (~16.7 ms); this mitigates the cache issue, not its root cause.
- **Cycles are unsupported.** Callers must ensure acyclic links; traversal may fail to terminate and grow delta lists, and recursive deleted-link repair is not cycle-safe. Cycle prevention at assignment and defensive traversal limits remain open.
- Parent APIs are not thread-safe or safe during tick traversal. Keep IDs, pages and links stable while workers run. Parent mutation commands, stronger immediate cache invariants, arbitrary mutation sequencing, concurrency stress tests, rotation, gravity and Keplerian motion remain open.

### Validation

[ParentingTests.cs](../../src/Orbitum/Test/ParentingTests.cs) contains 19 functional tests for unparented/shared/branched motion, switching parents, acceleration, deleted roots, direct and indirect repairs, pre-tick vs next velocity, contiguous/separated gaps, orphan cleanup, shared parents, recycled slots, settled repeated deletions, explicit reparenting and planet links. The owner reports all functional tests passed on December 14, including the three previous regressions (nested reparenting, planet removal preserving the higher parent, and separated gaps). The planet test now explicitly expects the surviving grandparent, not full detachment. All three benchmark tests also passed in the supplied run. See [performance history](performance.md#parenting-and-deletion-benchmarks--2026-12-14). No independent build or test run was performed for this update.

## Planned: gravity, coordinates and integration

Start with a dominant gravitational source per object, with stable append-only celestial sources where practical; avoid naive all-pairs gravity. **Design decision (2026-12-03): every celestial body (star, planet, moon and other designated gravitational source) is permanently Keplerian and can never enter Dynamic Mode.** A parentless root uses a prescribed reference state rather than a fictitious Kepler orbit. Ordinary SpaceObjects do not contribute gravity to celestial bodies. Stable parent IDs and explicit detach/reparent behavior are now implemented for the current Dynamic prototype. The celestial hierarchy's actual orbital propagation and gravity remain target design.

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
- The [performance history](performance.md) records dense Dynamic-only measurements for 100,000 and 1,000,000 objects and a page-size comparison. Sparse scans, allocator churn, GC, per-tick latency distributions and end-to-end host load remain to be measured.
