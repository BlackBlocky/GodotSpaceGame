# Orbitum — implementation and simulation architecture

> Reviewed 2026-11-25 (partial review). Written by ChatGPT (OpenAI) from the owner's design decisions and the source on main. The storage foundation, cleanup method and externally triggered tick skeleton are implemented; physics, scheduled cleanup, snapshots and multiplayer remain planned. No build, tests or benchmarks were run for this documentation.

## Purpose and boundaries

Orbitum is intended as a reusable C# large-world simulation engine. Its current source is located in `src/Orbitum` within the Godot C# project, without direct Godot API dependencies. A separate library/project is a future packaging option. Godot's SpaceEngine starts Core.CoreSimulationLoop on a dedicated Thread in _Ready. A non-repeated Space key event requests a tick via SemaphoreSlim; Core waits with cancellation and calls Simulation.DoTick at a fixed 60 TPS configuration. DoTick currently only increments passedTicks and logs; there is no automatic physics clock, integration or snapshot output yet.

Orbitum owns physical state and object IDs, not the gameplay meaning of an object. Godot can associate ID 112 with a station module, inventory, health, oxygen, player interactions and rendering. These semantics do not belong in the simulation core.

## Implemented source layout

| File | Responsibility |
| --- | --- |
| [Core.cs](../../src/Orbitum/Core/Core.cs) | External tick signaling and simulation loop |
| [ILogger.cs](../../src/Orbitum/ILogger.cs) | Host-independent logging interface |
| [Simulation.cs](../../src/Orbitum/Simulation/Simulation.cs) | Object lifecycle, lookup and page directory |
| [ArrayPage.cs](../../src/Orbitum/Simulation/ArrayPage.cs) | Generic unmanaged array and occupancy counter |
| [IndexQueue.cs](../../src/Orbitum/Simulation/IndexQueue.cs) | Global slot allocator and minimum-priority recycling |
| [SpaceObject.cs](../../src/Orbitum/Simulation/SpaceObject.cs) | Physical state struct |
| [Vector3d.cs](../../src/Orbitum/Vector3d.cs), [Vector3df.cs](../../src/Orbitum/Vector3df.cs) | Double- and single-precision vector containers |

## Implemented: physical data

`SpaceObject` is an unmanaged value type. Current fields:

| Field | Type | Meaning |
| --- | --- | --- |
| Id | readonly ulong | Monotonic object identity (counter starts at 1) |
| isValid | bool | Actual slot validity; false by default |
| Position, Velocity | Vector3d | Three doubles each |
| Rotation | System.Numerics.Quaternion | Four floats |
| Mass | double | Physical mass |
| RelativePosition | Vector3df | Three floats; reserved for Godot-relative output |

The current constructor does not set validity; the allocator sets it explicitly. A new array contains default structs, with validity false. Invalidated slots can retain old IDs and physical data until reused: validity is **not** inferred from ID. Rotation integration and relative-position calculations do not exist yet. The exact struct size should be measured using Unsafe.SizeOf rather than assumed.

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
| Planned page scan | O(p + a * B), plus physical computation |

Occasional heap, dictionary or list resizing copies internal storage. The global recycling heap and directory can retain memory from historical peak usage even after pages are released. The GC may reclaim released arrays only after all references are gone and does not necessarily return memory immediately to the OS.

## Implemented cleanup method; planned scheduling

Cleanup releases pages with zero occupancy and removes trailing null directory entries without shifting live pages. Smallest-free-index allocation preserves the append invariant after trimming. CLEANUP_INTERVALL_SECONDS is 32, but Cleanup is not called by DoTick yet. No continuous-empty grace timer is implemented. Schedule cleanup between worker phases; a periodic scan can release a page that only just became empty. Consider hysteresis only if allocation churn warrants it.

## Planned: tagged simulation commands and command buffer

The public simulation boundary should accept an ordered batch of commands with each external tick request; the owner consumes it at the start of that physics tick. Godot, tests and eventually the authoritative multiplayer host supply inputs; Orbitum owns state mutation and returns published results. Keep the existing lifecycle and mutable-ref APIs as internal/bootstrap mechanisms until a safe public command/query boundary is implemented. Do not expose recyclable slot indices as object identities.

### Representation and extensibility

Use a tagged value type rather than a heterogeneous list of interface implementations. This avoids boxing individual struct commands and permits contiguous storage. The command type selects the operation and, if necessary, the type of additional payload. Example API and layout (illustrative, not implemented):

~~~csharp
public enum CommandType : byte
{
    Invalid = 0,
    Accelerate,
    Teleport,
    SetVelocity,
    RemoveObject,
    // Future:
    SpawnObject,
    SetOrbit
}

internal struct SimulationCommand
{
    public CommandType Type;
    public ulong ObjectId;
    public Vector3d Vector;
    public int PayloadIndex;
}
~~~

| Command | Inline Vector | PayloadIndex |
| --- | --- | --- |
| Accelerate | Object-local acceleration in m/s² | -1 |
| Teleport | World position in metres | -1 |
| SetVelocity | World velocity in m/s | -1 |
| RemoveObject | Unused | -1 |
| SpawnObject (future) | Unused | Index in spawn payloads |
| SetOrbit (future) | Unused | Index in orbit payloads |

The first implementation needs only the tag, object ID and inline vector; add PayloadIndex and typed payload storage when a complex command is actually introduced. The eventual layout above is a candidate, not a fixed binary ABI. Use an invalid zero tag and initialize unused payload indices to -1 through controlled construction; default structs otherwise contain zero. Measure actual size/padding rather than assuming packed layout.

The reusable CommandBuffer owns a List<SimulationCommand> and, as needed, separate typed List<OrbitPayload>, List<SpawnPayload>, etc. Payloads should be value types without managed references where practical. A payload index is a logical reference to a zero-based element within the buffer, not an address. The CommandType already identifies the correct typed array: only **one** PayloadIndex is needed. For example, SetOrbit(index=0) refers to orbitPayloads[0], whereas SpawnObject(index=0) refers to spawnPayloads[0]. No second array-selector index, raw pointer, unsafe dereferencing, generic byte arena or custom allocator is required.

~~~csharp
// Conceptual CommandBuffer method, once orbit payloads exist.
public void SetOrbit(ulong id, OrbitPayload orbit)
{
    int index = orbitPayloads.Count;
    orbitPayloads.Add(orbit);
    commands.Add(new SimulationCommand
    {
        Type = CommandType.SetOrbit,
        ObjectId = id,
        PayloadIndex = index
    });
}
~~~

Dispatch with a switch on Type; validate the payload index against the matching list before accessing it. Typed public helper methods construct valid entries and hide internal storage and payload indices. Store commands in insertion order. The lists can grow without invalidating logical indices, provided entries are not reordered or removed independently. Clear all lists together only after ownership has been returned by the simulation worker (or after a synchronous test step has returned) and readers have finished; retain capacity for reuse. No allocation-free guarantee is made until measured (growth, logging and other work can allocate). Do not retain a payload index outside its buffer/batch or store it as persistent object state. No concurrent edits to a submitted buffer; a producer must wait or use a separately owned buffer.

### Public API and tick semantics

~~~csharp
// Illustrative caller code; method names/signatures may evolve.
commands.Accelerate(50, localAcceleration);
commands.Teleport(72, worldPosition);
commands.SetVelocity(72, worldVelocity);
// On success ownership transfers; on failure the caller retains the batch.
if (simulation.TryRequestTick(commands))
    commands = AcquireWritableBuffer();
// Otherwise retain pending commands and handle backpressure.
~~~

- Commands are consumed in insertion order by the single simulation owner before any physics workers start. Do not parallelize command processing initially: commands may target the same object, and spawn/remove operations change the dictionary, pages and recycling queue.
- Resolve targets by stable ulong ID through objectIdToIndex, then validate existence and slot identity. Never write to the shared invalidObject dummy. Invalid IDs, unknown tags, malformed payloads and nonfinite vectors must be rejected/reported rather than corrupting state. Proposed policy: reject an invalid command individually and continue the batch; results/events report failures. Exact result API remains open.
- Acceleration commands apply only to the current fixed step, not indefinitely. Multiple acceleration commands for an object add together. No command in a subsequent step means zero **external** acceleration, not zero velocity or zero gravitational acceleration. Use a separate tick-local external accumulator (or a timestamped/sparse equivalent), not the cached total acceleration from the integrator. Reset it between steps and on slot reuse.
- Accelerate initially uses object-local axes. Transform the vector by the object's normalized orientation at command execution into the simulation's inertial frame; keep that world acceleration constant over the step in the first implementation. Document the forward-axis convention and test rotation; a future ReferenceFrame.Local/World option can support explicitly inertial inputs. An acceleration is not a force or an instantaneous velocity impulse.
- Teleport changes position at the tick boundary; preserve velocity by default unless a separate SetVelocity command changes it. SetVelocity replaces the velocity. Both invalidate any old orbit and acceleration cache; if an ordinary object is previously Keplerian, sample the outgoing state at the current time and enter Dynamic before applying the edit. Reject Accelerate, Teleport and SetVelocity for celestial bodies; explicit validated orbital configuration edits are separate and must preserve their Keplerian-only policy. Future SetOrbit explicitly replaces the trajectory at the boundary and may intentionally change position/velocity; validate its parent/epoch and clear superseded pending motion inputs as appropriate.
- RemoveObject removes the ID and discards pending acceleration for that object. Later commands for that removed ID are invalid, even if its slot has been reused. Future SpawnObject uses a typed payload and reports the allocated stable ID; do not require a caller to guess the allocator's next ID. Define same-batch spawn referencing and conflicting SetOrbit/acceleration semantics before adding those features.
- After processing, freeze tick inputs and snapshots, then integrate each Dynamic object once using the combined external and internal accelerations. Publish consistent results after workers join. For ordinary objects, a nonzero external acceleration activates Dynamic Mode before application; Keplerian objects without disturbances need no per-tick integration. The batch is not a transaction with automatic rollback. Do not replay one-shot commands implicitly across substeps or catch-up ticks; continuous acceleration must be supplied for each intended step.

For C commands, routing costs average O(C) for existing-object lookups plus the actual command operations (including lifecycle costs). No object should scan the whole command list. Use the existing page storage and choose the accumulator layout by measurement; no parallel command execution or per-object heap allocation is necessary for this design.

### Incremental implementation and verification

1. Add basic tagged commands, reusable buffers and an externally triggered owner thread, with single-threaded dispatch and object-local acceleration. Implement the sequential fixed-step movement test without gravity: position += velocity * dt + acceleration * (0.5 * dt²); velocity += acceleration * dt. This is the constant-acceleration specialization of Velocity Verlet.
2. Render moving objects in Godot (e.g. a test population of 1,000 objects), using Orbitum as the authority. Verify known trajectories, constant velocity after commands stop, multiple acceleration commands, rotated local axes, invalid/removed IDs, ordering and slot reuse. Use the fixed simulation clock from the beginning; add page-parallel execution once sequential correctness is established.
3. Add internal gravity and full Velocity Verlet with endpoint acceleration evaluation and cache invalidation. Later add Keplerian transitions and typed payload lists for commands such as SetOrbit and SpawnObject. See [physics](physics.md).
4. Test payload bounds and type routing, reused buffers and no stale payload references. Compare sequential/parallel physics outcomes; benchmark allocation and command dispatch under representative loads. No implementation or performance result is claimed.

Commands also provide a future foundation for recording/replaying tick inputs and authoritative network requests. Serialize explicit command fields and typed payload data, never raw memory, local payload indices alone or pointers. Host-side validation, permission checks, stable ordering, tick IDs and initial state are required; command ordering by itself does not guarantee bitwise determinism across platforms.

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

The current prototype already uses SemaphoreSlim(0), CancellationTokenSource and a dedicated Thread with manual Space-key requests. Its semaphore is unbounded, no command queue exists, and the host does not yet retain/join the thread or call Stop on exit. The following describes the target extension.

### Request handoff and backpressure

Illustrative API (not implemented): TryRequestTick accepts a sealed CommandBuffer and returns acceptance or a status such as QueueFull/Stopped; the worker privately runs PhysicsTick(fixedDt, commands). Associate each accepted request with an ordered tick number and the exact batch for that step. Queue insertion and notification must be atomic with respect to ownership: a signal alone must not race ahead of the batch, and the worker must not execute unaccepted requests. Do not use a single coalescing boolean event as a queue for multiple ticks.

Use a bounded FIFO queue of pending requests (in addition to the single in-flight step). Start with a small configurable backlog; a candidate is two pending steps, to be tuned from measured latency and throughput. The host must not create an unbounded backlog. With an occasional overrun, accepted steps may be processed back-to-back to catch up. If the queue is full, return backpressure immediately: no command batch is silently accepted, overwritten or lost. Keep rejected one-shot commands pending for a later accepted step in order; continuous inputs need an explicit per-step sampling policy. Cap host catch-up debt as well, so overload cannot simply move from the worker queue to an unbounded producer queue.

Initial proposed overload policy: prefer bounded catch-up and then explicit slow simulation relative to wall time over unstable dt or blocking rendering. When debt is capped/discarded, discard only unscheduled wall-time demand, not already accepted ticks or one-shot commands. Do not fabricate skipped authoritative tick numbers. Expose lag/overload metrics and let the host decide whether to pause or surface a warning. Sustained overload cannot be solved by buffering. Exact queue/debt capacities and overload thresholds remain configurable and unmeasured.

Use reusable buffers with exclusive ownership transfer. With at most one in-flight batch and no queued batch, producer and consumer can use two buffers; additional pending requests require additional owned buffers or copies. A successful submission transfers ownership until the consumer returns/releases it; a rejected submission leaves ownership with the caller. Do not clear, modify or recycle submitted commands or payload arrays while queued or executing. Publish buffer-return/completion independently of render snapshots. Commands submitted during a running step belong to a future step. A one-shot action is executed once; held thrust is sampled and supplied per accepted step (including catch-up steps), not accidentally duplicated or stopped due to render rate.

### Snapshot publication and smooth rendering

Publish completed, timestamped snapshots (tick number, simulation time, stable IDs, positions, velocities and orientations as required) after all page workers join. The host reads immutable snapshots or leased read-only buffers, never live mutable SpaceObject refs. An atomic reference swap with immutable data is a simple starting point; pooled/double/triple buffers require reader lifetime management so a writer never overwrites a buffer still being read. Do not assume a two-buffer swap alone makes concurrent reading safe. Keep reliable lifecycle/command-result events separately from latest-state publication so dropping an intermediate render snapshot cannot lose events. Snapshot creation and copying costs must be measured; publish only the required data, not necessarily a second entire universe.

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

## Planned: fixed-step parallel simulation

Use page-sized work items as the default scheduling unit. A page is both a storage container and a contiguous work package. No per-object lookup, sorting or temporary object list is needed for tick iteration.

```csharp
// Illustrative planned code; not yet part of Simulation.
Parallel.For(0, spaceObjects.Count, pageIndex =>
{
    var page = spaceObjects[pageIndex];
    if (page is null || page.slotsTaken == 0)
        return;

    for (int i = 0; i < page.PageSize; i++)
    {
        ref SpaceObject obj = ref page.Array[i];
        if (!obj.isValid)
            continue;

        UpdateObject(ref obj, deltaTime);
    }
});
```

Parallel.For uses worker scheduling rather than creating a thread per page. A worker may process several pages; the number of nonempty pages bounds useful page-level concurrency. Smaller pages improve scheduling granularity and release granularity but increase allocations and metadata. At low page counts or unequal work, sequential execution or subdivision may be preferable. Benchmark 64, 128, 256, 512 and 1024 slots; do not treat 128 as a measured optimum. Consider sequential, parallel and automatic execution modes.

### Tick phases and thread safety

1. **Preparation (single owner):** process the tagged command buffer sequentially in insertion order; allocate/remove/reparent objects, perform cleanup, freeze external acceleration inputs. Evaluate celestial bodies in parent-before-child order at both t and t + dt, then freeze a read-only gravity/reference snapshot containing both endpoint positions. Update any celestial spatial index before workers start; its queries must be consistent with the relevant endpoint or conservatively cover the entire step.
2. **Calculation (parallel workers):** update only assigned objects. Do not mutate the page directory, ID dictionary, IndexQueue, occupancy counts or object lifecycle. Shared physical inputs must be stable for the tick. Each Dynamic object evaluates gravity against the matching celestial endpoint and completes its entire Velocity Verlet step independently. No global barrier between the position and velocity calculations is necessary because gravitational sources are prescribed and receive no feedback from ordinary objects.
3. **Publication (single owner):** wait for all workers, update any ordinary-object spatial index from completed positions, and publish consistent results and events to Godot/network readers.

External commands and readers need synchronization or snapshots. The current public ref APIs are not safe for unrestricted external access or concurrent mutation. No full second world buffer is inherently required for independent updates; cross-object dependencies require snapshots or staged calculations. Do not retain mutable refs across lifecycle changes, even within a tick boundary.

## Planned: page-local rendering snapshot buckets

The selected output structure is a collection of reusable sublists, one per simulation page, rather than a flattened array or a list tied to worker-thread identities. Each sublist contains compact value copies of every valid SpaceObject in that page, containing only presentation-relevant fields (stable ID, position, orientation, and velocity when needed). The external snapshot does not expose live simulation pages, invalid slots or mutable refs.

Illustrative internal structure: List<List<SpaceObjectSnapshot>> (an array of lists is equally suitable). Each inner list can be preallocated to PAGE_SIZE (128); its Count is the actual number of valid entries. Prepare or resize the outer collection and its buckets on the owner thread before parallel work. Reuse capacity across ticks. Empty or missing pages contribute empty buckets; clear stale counts even when a page is skipped. Trim/reclaim unused buckets only when the buffer is exclusively owned.

During Parallel.For, each page iteration exclusively writes its corresponding bucket, irrespective of which ThreadPool worker executes it. Workers may process multiple pages, and the calling thread may participate. No per-object lock, shared append counter, dedicated thread per page or concatenation is needed. Copy after that object's final state for the tick is available; when physics uses multiple dependent phases, export only after the last relevant phase.


### Visual overview

```mermaid
flowchart TB
    subgraph Storage["Orbitum — internal page storage"]
        direction LR
        subgraph P0["Page 0"]
            direction LR
            A0["0"] ~~~ A1["1"] ~~~ A2["2"] ~~~ A3["3"] ~~~ A4["4"] ~~~ A5["5"]
        end
        subgraph P1["Page 1"]
            direction LR
            B0["6"] ~~~ B1["7"] ~~~ B2["8"] ~~~ B3["9"] ~~~ B4["10"] ~~~ B5["11"]
        end
        subgraph P2["Page 2"]
            direction LR
            C0["12"] ~~~ C1["13"] ~~~ C2["14"] ~~~ C3["15"] ~~~ C4["16"] ~~~ C5["17"]
        end
    end

    P0 --> W0["Update + copy valid objects"]
    P1 --> W1["Update + copy valid objects"]
    P2 --> W2["Update + copy valid objects"]

    subgraph Snapshot["SimulationSnapshot — collection of page-local lists"]
        direction LR
        subgraph S0["Bucket 0"]
            direction LR
            D0["0"] ~~~ D2["2"] ~~~ D3["3"] ~~~ D5["5"]
        end
        subgraph S1["Bucket 1"]
            direction LR
            E0["6"] ~~~ E3["9"] ~~~ E5["11"]
        end
        subgraph S2["Bucket 2"]
            direction LR
            F1["13"] ~~~ F3["15"]
        end
    end

    W0 --> S0
    W1 --> S1
    W2 --> S2
    S0 --> J["All Parallel.For iterations completed"]
    S1 --> J
    S2 --> J
    J --> G["Godot main thread — read-only snapshot + tick/time"]

    classDef valid fill:#237a57,stroke:#52b788,color:#fff
    classDef invalid fill:#4b5563,stroke:#9ca3af,color:#fff,stroke-dasharray: 4 3
    classDef work fill:#234b78,stroke:#76a9df,color:#fff
    class A0,A2,A3,A5,B0,B3,B5,C1,C3,D0,D2,D3,D5,E0,E3,E5,F1,F3 valid
    class A1,A4,B1,B2,B4,C0,C2,C4,C5 invalid
    class W0,W1,W2,J,G work
```

Green cells represent valid objects; dashed grey cells represent invalid slots. Slot numbers are illustrative labels, not stable object IDs; each example page shows six slots instead of the actual 128. The three page jobs are scheduled by Parallel.For, not bound to dedicated threads. Only nine valid objects are copied into the three compact buckets. The collection is published as a whole after all jobs complete, without concatenation. Godot reads a leased or immutable snapshot, never the live page storage.

~~~csharp
// Illustrative planned code; writeBuckets belongs exclusively to this tick.
Parallel.For(0, spaceObjects.Count, pageIndex =>
{
    var bucket = writeBuckets[pageIndex];
    bucket.Clear();
    var page = spaceObjects[pageIndex];
    if (page is null || page.slotsTaken == 0)
        return;

    for (int i = 0; i < PAGE_SIZE; i++)
    {
        ref SpaceObject obj = ref page.Array[i];
        if (!obj.isValid)
            continue;
        UpdateObject(ref obj, deltaTime);
        bucket.Add(CreateSnapshot(in obj));
    }
});
// All workers have joined; publish the entire bucket collection with its tick.
~~~

Godot traverses the read-only outer collection and each inner bucket, consuming only valid object snapshots. It matches objects by stable ID, never by bucket position. There is no flattening pass, index bucket, full page copy or validity check on the consumer side. Publish the entire completed collection with tick/time metadata using synchronized ownership transfer. Expose read-only views or leases rather than mutable List instances. The writer must not clear, resize or reuse a collection or any of its inner buckets while a reader holds it, including the previous snapshot retained for interpolation. Reuse complete buffer sets only after release; exact pool size and exhaustion policy remain open. Do not publish partially filled buckets on worker failure.

With p directory entries, a nonempty pages, B slots per page and k valid objects, fused construction adds O(k) value writes and O(p) bucket bookkeeping to the existing O(p + a * B) scan. Consumer traversal is O(p + k) if empty buckets are retained; a compact outer view could reduce empty-bucket overhead later. Publication can be O(1) by transferring a prepared collection reference, excluding synchronization. Reserved capacity can exceed k (up to B per retained bucket); no steady-state list growth is required once capacity is sufficient. Parallel.For reuses .NET ThreadPool scheduling, but scheduling overhead remains and parallel execution is not guaranteed to beat sequential work. Benchmark both paths and snapshot memory/latency before optimizing.

Tests: sparse and empty pages, cleanup and page recreation, exactly one snapshot entry per valid ID, no stale entries after deletion, sequential/parallel equivalence, publication after all workers finish, and slow-reader/interpolation buffer lifetime.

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
- Vector3df.Zero currently returns Vector3d, not Vector3df. These observations are not code changes.
- Test empty and missing lookups, allocation across 128/129 boundaries, recycling the smallest free index, page release/recreation, unchanged surviving indices, duplicate removal, and stale-reference behavior.
- Test delayed release and rapid occupancy oscillation; then compare sequential/parallel results and verify consistent gravity and external snapshots.
- Measure dense/sparse scans, allocator churn, GC, tick latency and scaling. No performance result is claimed yet.
