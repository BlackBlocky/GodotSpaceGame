# Orbitum — implementation and simulation architecture

> Reviewed 2026-11-24. Written by ChatGPT (OpenAI) from the owner's design decisions and the source on main. The storage foundation is implemented; the simulation, delayed cleanup and multiplayer described as planned are not. No build, tests or benchmarks were run for this documentation.

## Purpose and boundaries

Orbitum is intended as a reusable C# large-world simulation engine. Its current source is located in `src/Orbitum` within the Godot C# project, without direct Godot API dependencies. A separate library/project is a future packaging option. `Core.Init()` sets a status and logs through `ILogger`; Godot's `SpaceEngine` bridges the logger but does not yet run `Simulation`.

Orbitum owns physical state and object IDs, not the gameplay meaning of an object. Godot can associate ID 112 with a station module, inventory, health, oxygen, player interactions and rendering. These semantics do not belong in the simulation core.

## Implemented source layout

| File | Responsibility |
| --- | --- |
| [Core.cs](../../src/Orbitum/Core/Core.cs) | Initialization and status |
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

### Allocation and deletion

1. IndexQueue returns the smallest recycled index if available, otherwise returns and increments nextIndex. Recycled entries use the index itself as priority. New slots are never pre-enqueued.
2. AddSpaceObjet (current spelling in code) allocates an ID, gets a slot, appends or recreates the corresponding page if necessary, initializes the struct with isValid true, increments slotsTaken, and adds ID -> index.
3. GetSpaceObjectById resolves an ID via the dictionary, then returns a mutable ref into the page. The internal index lookup can intentionally return invalid slots. Missing IDs or absent pages return a shared invalidObject dummy.
4. RemoveSpaceObjectById finds the index, sets isValid false, enqueues the freed index, removes the ID mapping, decrements slotsTaken and currently sets the directory entry to null when the page becomes empty.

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

## Next implementation: delayed page cleanup

The current immediate release can thrash when object counts alternate around a page boundary (e.g. 128 and 129 objects). Keep empty pages for a configurable grace interval rather than immediately releasing them.

- Record the tick/time when occupancy first reaches zero; clear/reset that state when the page is occupied again.
- Cleanup only between parallel update phases, at a configurable cadence. Release pages that have stayed empty continuously for the grace period.
- Skip all empty retained pages during simulation. Optionally retain a small warm reserve.
- Suggested starting parameters: ten seconds empty, cleanup once per second, subject to measurement. Tick-based timing requires a defined tick rate; no fixed rate has been selected.

A TODO is placed at the current release site. This change is not implemented by this documentation update.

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

1. **Preparation (single owner):** drain queued external commands, allocate/remove/reparent objects, perform cleanup, prepare a consistent read-only gravity/reference snapshot.
2. **Calculation (parallel workers):** update only assigned objects. Do not mutate the page directory, ID dictionary, IndexQueue, occupancy counts or object lifecycle. Shared physical inputs must be stable for the tick.
3. **Publication (single owner):** wait for all workers, publish consistent results and events to Godot/network readers.

External commands and readers need synchronization or snapshots. The current public ref APIs are not safe for unrestricted external access or concurrent mutation. No full second world buffer is inherently required for independent updates; cross-object dependencies require snapshots or staged calculations. Do not retain mutable refs across lifecycle changes, even within a tick boundary.

## Planned: gravity, coordinates and integration

Start with a dominant gravitational source per object, with stable append-only celestial sources where practical; avoid naive all-pairs gravity. Stable parent IDs can represent relationships, with explicit detach/reparent behavior on deletion. No gravity, parent/child storage or integration exists yet.

The chosen planned physics architecture is hybrid: Dynamic Mode uses fixed-step Velocity Verlet for active motion; Keplerian Mode evaluates unperturbed orbital trajectories from a reference epoch without per-tick integration. Transition on external disturbances or local interactions, with a configurable quiet interval (initial proposal: ten simulation seconds). Mode-specific state must remain compatible with the unmanaged object pool. See [physics and orbital simulation](physics.md) for the mathematical specification, state invariants, activation policy and tests.

Keep absolute position/velocity in double precision and use SI units. A stable per-observer origin may produce relative float coordinates after subtraction in double precision. The current relative-position field can represent one view; multiple observers need separate outputs or on-demand queries rather than overwriting one shared value. Fuse coordinate calculation into the object update when the reference origin matches the intended tick time. Otherwise compute after the reference state is finalized. Godot should rebase its local physics origin only when necessary, preserving velocities and resetting interpolation as appropriate. Use quaternion rotation and add angular velocity as needed.

Orbitum should provide physical snapshots and IDs; Godot owns local gameplay, collisions and semantic data. Choose one authority for each physical state. Start multiplayer with a single authoritative host and separate physical/gameplay replication; see [networking](../networking.md).

## Source-review notes and validation

- Current invalidObject is one mutable dummy per Simulation instance. It can be overwritten or written by competing callers. Treat missing results as read-only/invalid; consider safe lookup APIs or a thread-local dummy if necessary.
- A returned ref can refer to a recycled slot or keep a released page alive. Persist IDs instead, and validate identity when re-resolving. A generational handle system is not implemented.
- Negative indices are explicitly outside the current internal contract; guarding them is an optional hardening step.
- The public validity flag and page counters rely on caller discipline. Protect lifecycle invariants and avoid duplicate recycling. The private explicit-ID overload would need validation and counter reconciliation if exposed for loading/replication.
- Vector3df.Zero currently returns Vector3d, not Vector3df. Core.GlobalStatus is non-nullable but not initialized until Init(); review nullable warnings. These observations are not code changes.
- Test empty and missing lookups, allocation across 128/129 boundaries, recycling the smallest free index, page release/recreation, unchanged surviving indices, duplicate removal, and stale-reference behavior.
- Test delayed release and rapid occupancy oscillation; then compare sequential/parallel results and verify consistent gravity and external snapshots.
- Measure dense/sparse scans, allocator churn, GC, tick latency and scaling. No performance result is claimed yet.
