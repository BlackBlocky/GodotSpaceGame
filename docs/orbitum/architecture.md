# Orbitum — Object storage and simulation architecture

> Status: planned design, agreed direction on 2026-11-24. Not an implementation or measured performance claim. Documented by ChatGPT (OpenAI) from the project owner's design discussion.

## Scope

Orbitum is a reusable C# space simulation core, independent of Godot. It owns physical state and persistent object identity; Godot associates gameplay data (inventory, module types, health, rendering and local collisions) with object IDs. Use double-precision world position and velocity, mass, and rotation/angular velocity as required. Relative float coordinates are derived output, not authoritative state. Subtract a stable observer origin in double precision before conversion; each client may use its own floating origin.

## Paged object pool

Use fixed-size contiguous arrays of SpaceObject structs, initially 1024 slots per page. Allocate pages on demand instead of resizing a single large array. The page directory may contain vacant entries; do not shift existing pages or live objects.

```text
Page directory
  0 -> SpaceObject[1024]  + local free stack + live count
  1 -> SpaceObject[1024]  + local free stack + live count
  2 -> null              (released page)
  3 -> SpaceObject[1024]  + local free stack + live count

Available pages -> min-priority queue (page index is priority)
```

A global slot index maps directly to page = index / 1024 and local slot = index % 1024. Reserve object ID 0 for inactive slots; use nonzero persistent IDs for real objects. Storage indices are recyclable and are not persistent object identities.

## Allocation policy

Maintain a min-priority queue of allocated pages with free slots, prioritized by ascending page index. Each page has a local Stack<int> of free indices (or equivalent free-list representation) and an active count.

- Allocate from the lowest-index available page; pop a local free index. Remove the page from the queue when it becomes full.
- Allocate a new page only when no existing allocated page has space. Reuse vacant page-directory entries before extending the directory.
- On deletion, validate the object's identity, resolve parent/child relationships, clear its slot, return the index to its page's free stack and decrement its active count. Reject duplicate frees.
- When a full page gains its first free slot, add it to the priority queue exactly once. Never allow duplicate valid entries for the same page.
- Release completely empty pages by clearing their directory entries, without renumbering other pages. Remove or invalidate their queue entries. A small retention policy (e.g. retain page zero) may avoid allocation churn.
- Recreate the local free list when a released page is allocated again.

Preferentially filling early pages reduces fragmentation and helps trailing pages become empty naturally. It does not guarantee compaction: one long-lived object may keep a page allocated. No relocation of live objects or global compaction is planned.

## Identity and relationships

Use persistent IDs or generation-checked slot handles for parent/child links; do not retain managed refs into recyclable storage. An old handle must never resolve to a new object in the same slot. Generation metadata must survive page recreation, or a page epoch must provide equivalent invalidation. A separate optional ID-to-slot dictionary may support external ID queries without copying full structs.

Persistent celestial gravity sources may use a separate append-only store and stable indices. A dominant gravity source per object is the initial simulation model; full N-body gravity is not required. Parent deletion must explicitly detach or reparent children according to game policy.

## Tick execution

Use a fixed timestep and plan sequential, parallel and automatic execution modes. The baseline iteration scans allocated pages and skips invalid slots (ID 0); no separate active-index set is required. Parallel.For can distribute pages or ranges within pages; benchmark the granularity so one allocated page does not prevent parallel execution.

At each tick boundary, apply queued external commands (creation, deletion, reparenting and forces). Prepare a consistent read-only gravity/reference snapshot, then update independent objects in parallel, each worker writing only its assigned slots. Publish a consistent state after workers finish. Do not modify the page directory, free lists or relationships while workers are running. Cross-object dependencies require a read snapshot or staged updates; full double buffering is not automatically necessary. External readers must use synchronized access or published snapshots.

Relative coordinates may be produced in the update pass when the observer origin is fixed and corresponds to the intended tick time; otherwise derive them after the relevant state is finalized.

## Complexity and tradeoffs

| Operation | Expected cost |
| --- | --- |
| Direct validated slot access | O(1) |
| Local free-slot push/pop | O(1) amortized |
| Available-page heap insertion/removal | O(log P), excluding occasional resizing |
| New page initialization | O(page size) |
| Tick scan | O(directory size + allocated slots), plus physics work |
| Parent deletion | Depends on number of affected relationships |

P is the number of available pages. Page release makes storage eligible for garbage collection, not necessarily immediate OS memory reclamation. Sparse pages may waste memory and scan time. Measure before adding active-slot lists, compaction or more elaborate allocators.

## Validation and implementation milestones

- [ ] Implement page storage and free-index recycling.
- [ ] Implement prioritized page allocation and empty-page release.
- [ ] Test stable indices, duplicate-free rejection, full-page transitions, page recreation and stale handles.
- [ ] Test parent deletion and gravity-source consistency.
- [ ] Implement fixed-step sequential and parallel updates with safe command boundaries.
- [ ] Benchmark dense/sparse occupancy, allocation churn, memory usage and parallel scaling at several page sizes.
- [ ] Verify snapshot consistency and numerical behavior across execution modes.

Page size 1024 is a starting design choice, not a measured optimum. Exact handle encoding, retention policy, tick rate and parallel threshold remain open until implementation and benchmarks.
