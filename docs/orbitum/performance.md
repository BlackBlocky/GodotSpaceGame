# Orbitum — performance history

> Maintained benchmark log. Initial entry documented by ChatGPT (OpenAI) from the owner's reported runs on 2026-12-03 and the reviewed benchmark source. The December 4 review ran the current suite in a standalone .NET 8 harness. The historical benchmark environments and results remain owner-reported.

## Baseline and comparison

The canonical baseline workload is **100,000 Dynamic SpaceObjects**, with deterministic initial values, no gravitational sources, and complete `Simulation.DoTick()` output generation. Keep this workload available after adding new features so regressions can be compared separately from changes in workload.

| Run | Date | Feature state | Objects | Warmup / measured ticks | Mean tick | Theoretical TPS | Change vs B01 |
| --- | --- | --- | ---: | --- | ---: | ---: | ---: |
| B01 | 2026-12-03 | Dynamic Verlet, paged parallel update, triple-buffer output, zero gravity | 100,000 | 50 / 100 | 1.241 ms | 805.9 | Baseline |
| B02 | 2026-12-14 | Parenting-capable simulation, unparented objects, zero gravity | 100,000 | 50 / 100 per run (6 runs) | 2.181 ms | 458.5 | +75.7% |

### Mean tick duration — lower is better

```mermaid
xychart-beta
    title "100,000 Dynamic objects — mean tick duration"
    x-axis ["B01", "B02"]
    y-axis "Milliseconds per tick" 0 --> 3
    bar [1.241, 2.181]
```

B01 remains the initial 100,000-object baseline. B02 is the mean of six runs of the same unparented Dynamic workload after the parenting implementation; see [individual B02 results](#b02--unparented-simulation-baseline-with-parenting-capable-objects). The observed change is +75.7% in mean tick duration, not an isolated measurement of parenting overhead: matching hardware, runtime and build conditions were not confirmed. Separate scaling, page-size and parenting experiments are recorded below. Append measured points as development progresses; do not invent future results. Use the same workload and hardware/build configuration when comparing runs.

### B01 derived metrics

| Metric | Value |
| --- | ---: |
| Object updates per second (theoretical) | 80.6 million |
| Tick interval at 60 TPS | 16.667 ms |
| Mean tick time as fraction of 60 TPS interval | 7.45% |
| Remaining interval at 60 TPS | 15.43 ms |
| Test suite | 20/20 passed (owner-reported) |
| Full 100,000-object correctness test | 375.04 ms |
| Full performance-test method | 391.08 ms |

The last two durations include test setup and validation and are not tick durations. The time-budget fraction is elapsed wall-clock time, not aggregate CPU utilization. The theoretical TPS is a reciprocal of mean measured latency, not a sustained real-time guarantee.

## Benchmark protocol

Source: [Simulation.cs — TestLargePopulationPerformance](../../src/Orbitum/Simulation/Simulation.cs). Reviewed source blob: `0816b9434f2a9a6c1463b176d10ed00c56b12648`.

The 2026-12-04 main snapshot still uses 100,000 objects, 50 warmup ticks, 100 measured ticks and 128-slot pages in this test. The million-object and alternate page-size runs below record historical experiments. Automatic Godot scheduling and ship controls do not enter this benchmark because it invokes `Simulation.DoTick()` directly.

- 100,000 valid objects, 128 slots per page (782 pages), deterministic positions, velocities, accelerations, masses and rotations.
- Fixed simulated step: 0.1 s. This differs from the current Core configuration of 60 TPS; the benchmark directly invokes DoTick.
- No-op simulation logger; 50 warmup ticks with a snapshot request after each tick, allowing all three buffers to grow.
- 100 measured ticks: assign external acceleration before timing; accumulate Stopwatch time only around DoTick; request and count snapshot objects after timing.
- Includes both parallel passes, Velocity Verlet with zero gravity, relative-coordinate conversion at zero origin, filling and publishing buckets, clearing the next buffer and tick bookkeeping.
- Excludes population creation, external acceleration assignment, command dispatch, snapshot retrieval/validation, rendering, networking, gravity and Kepler propagation.
- Correctness is tested separately for all 100,000 objects, including IDs, state and unique output records. The benchmark checks output count after each tick.
- B01 environment: owner-reported run; exact CPU, RAM, OS version, build configuration, power profile and tested commit were not recorded. Do not assume hardware from unrelated project context.

### December 4 review run

The standalone .NET 8 harness built the Orbitum sources at `9c32f32d25cd30b68299d1cd49553f7e6200f580` and passed all 20 tests. Its single 100,000-object measurement was 2.426 ms/tick. This value records the verification run. Comparing it with B01 would require matching the build and runtime environment, and neither run measures Godot integration costs. See the [review checkpoint](../ai-documentation-workflow.md#review-checkpoint).

## Scaling and page-size experiments — 2026-12-03

Owner-reported measurements on an Intel Core i7-13700K (24 logical processors, confirmed by Task Manager screenshot), Windows. Exact RAM, build configuration, power profile, tested commit and later-run warmup count are not recorded. All runs below report 1,000,000 Dynamic objects and 100 measured ticks per run, without gravity. The 100,000-object baseline B01 is preserved separately; its hardware has not been independently confirmed. The screenshot shows activity across all 24 logical processors during the benchmark, but does not isolate Orbitum's CPU use or establish parallel speedup.

### Initial scaling baseline S01 (page size 128)

| Objects | Mean ms/tick | Reported theoretical TPS |
| ---: | ---: | ---: |
| 100,000 (B01) | 1.241 | 805.9 |
| 1,000,000 (S01) | 14.431 | 69.3 |

The tenfold increase in population took approximately 11.63 times as long (86.0% of ideal linear throughput scaling, conditional on comparable environments). S01 is also the 128-slot observation in the following exploratory sweep; it is not an additional independent run.

### Exploratory page-size sweep P01

| Slots/page | Allocated pages (dense population) | Mean ms/tick | Reported theoretical TPS |
| ---: | ---: | ---: | ---: |
| 1 | 1000000 | 26.152 | 38.2 |
| 16 | 62500 | 15.337 | 65.2 |
| 32 | 31250 | 14.517 | 68.9 |
| 64 | 15625 | 14.098 | 70.9 |
| 128 | 7813 | 14.431 | 69.3 |
| 256 | 3907 | 14.136 | 70.7 |
| 512 | 1954 | 14.582 | 68.6 |
| 1024 | 977 | 15.184 | 65.9 |
| 2048 | 489 | 16.264 | 61.5 |
| 16384 | 62 | 16.955 | 59.0 |

```mermaid
xychart-beta
    title "P01: page size sweep (1 million objects)"
    x-axis ["1", "16", "32", "64", "128", "256", "512", "1024", "2048", "16384"]
    y-axis "Milliseconds per tick" 0 --> 30
    line [26.152, 15.337, 14.517, 14.098, 14.431, 14.136, 14.582, 15.184, 16.264, 16.955]
```

The x-axis is categorical (not linear page-size spacing). Small pages increase array/list and scheduling overhead; large pages may reduce scheduling granularity or alter cache behavior. These are hypotheses, not profiled causes. Page size 1 produced 17/20 passing tests; the 100,000-object correctness test and the million-object performance test passed, but three storage tests failed. Previously reviewed test code assumes distinct page-relative indices and a retained invalid slot, so these failures plausibly reflect test assumptions at size 1 rather than an established engine defect. Investigate before claiming support for that size. The performance-test display name still says 100,000 although its internal log reports 1,000,000.

### Repeated comparison P02 (64 / 128 / 256)

Eleven runs per size (repeat: 10 means eleven executions), 100 measured ticks each; 3,300 measured ticks and 3.3 billion measured object updates total. The earlier exploratory values are excluded from these statistics.

| Run | 64 (ms/tick) | 128 (ms/tick) | 256 (ms/tick) |
| ---: | ---: | ---: | ---: |
| 1 | 14.299 | 13.910 | 14.402 |
| 2 | 14.199 | 14.105 | 14.384 |
| 3 | 14.067 | 13.850 | 14.658 |
| 4 | 14.471 | 13.985 | 14.180 |
| 5 | 14.461 | 14.084 | 14.262 |
| 6 | 14.303 | 13.966 | 14.574 |
| 7 | 14.077 | 14.317 | 14.100 |
| 8 | 14.290 | 14.103 | 14.336 |
| 9 | 14.150 | 14.299 | 14.069 |
| 10 | 14.310 | 14.082 | 14.244 |
| 11 | 14.472 | 14.113 | 13.985 |

| Page size | Mean (ms) | Median (ms) | Min (ms) | Max (ms) | Sample SD (ms) | Theoretical TPS | Cost vs 128 |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 64 | 14.282 | 14.299 | 14.067 | 14.472 | 0.148 | 70.02 | 1.48% |
| 128 | 14.074 | 14.084 | 13.850 | 14.317 | 0.145 | 71.05 | 0.00% |
| 256 | 14.290 | 14.262 | 13.985 | 14.658 | 0.208 | 69.98 | 1.54% |

```mermaid
xychart-beta
    title "P02: mean of 11 runs per page size"
    x-axis ["64", "128", "256"]
    y-axis "Milliseconds per tick" 0 --> 16
    bar [14.282, 14.074, 14.290]
```

```mermaid
%%{init: {"themeVariables": {"xyChart": {"plotColorPalette": "#2563eb, #16a34a, #dc2626"}}}}%%
xychart-beta
    title "P02: run means by page size"
    x-axis ["1", "2", "3", "4", "5", "6", "7", "8", "9", "10", "11"]
    y-axis "Milliseconds per tick" 13.5 --> 15
    line [14.299, 14.199, 14.067, 14.471, 14.461, 14.303, 14.077, 14.290, 14.150, 14.310, 14.472]
    line [13.910, 14.105, 13.850, 13.985, 14.084, 13.966, 14.317, 14.103, 14.299, 14.082, 14.113]
    line [14.402, 14.384, 14.658, 14.180, 14.262, 14.574, 14.100, 14.336, 14.069, 14.244, 13.985]
```

**Legend:** 🔵 Blue — 64 slots/page · 🟢 Green — 128 slots/page · 🔴 Red — 256 slots/page.

Each observation is itself a mean of 100 ticks. Min/max and sample standard deviation describe variation between run means, not individual-tick latency or p95. The theoretical TPS is calculated from the overall mean duration. Run order was grouped by size, so thermal, clock and background-load effects are possible.

**Provisional decision:** retain 128 slots/page. It has the lowest mean and median in P02, with a small advantage over 64 and 256. At 14.074 ms/tick it yields approximately 71.05 million updates/s and consumes 84.44% of the 60 TPS wall-clock interval, excluding commands, rendering and future gravity. This is not a universal optimum. Revisit after gravity/Kepler implementation using interleaved runs, fixed build and power settings, per-tick percentiles and single-thread versus parallel comparison.

## Parenting and deletion benchmarks — 2026-12-14

Owner-provided final benchmark log after the separated-gap fix; associated reviewed source: `2fad1683a60145baa24f259c31ff72b1849da29e`. Exact benchmark hardware, OS/runtime version, build configuration and process load for this run were not supplied; project targets .NET 10. These are measured results reported by the owner, not independently reproduced here. All three benchmark tests passed. The owner separately reported the functional suite passed. Historical results above remain unchanged.

### B02 — unparented simulation baseline with parenting-capable objects

Six runs of the existing 100,000-object benchmark (50 warmup ticks, 100 measured ticks per run, 0.1 s simulated dt). Direct DoTick timing includes snapshot creation/publication; acceleration setup and output reads are outside the timed interval.

| Run | Mean ms/tick | Theoretical TPS |
| ---: | ---: | ---: |
| 1 | 2.185 | 457.6 |
| 2 | 2.294 | 435.9 |
| 3 | 2.187 | 457.3 |
| 4 | 2.140 | 467.3 |
| 5 | 2.189 | 456.9 |
| 6 | 2.091 | 478.2 |

Mean of run means: 2.181 ms/tick (~458.5 theoretical TPS; ~13.1% of a 60 TPS budget). Different environments and workloads prevent attribution of changes from B01 to a single implementation change.

### H01 — regular parenting by chain length

[ParentingBenchmarks.cs](../../src/Orbitum/Test/ParentingBenchmarks.cs): 50 warmup ticks, 100 measured ticks, dt=1/60 s. Direct DoTick timed; snapshot request/count validation outside timer. Allocation is process-wide (includes page workers); GC columns are collection-count deltas across samples. All timings in ms.

| Objects | Chains | Length | Mean depth | Mean | Min | Max | Median | p95 | TPS | 60 TPS budget | KiB/tick | GC 0/1/2 |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| 50 | 10 | 5 | 2.00 | 0.022 | 0.019 | 0.148 | 0.020 | 0.021 | 45827.4 | 0.1% | 4.01 | 0/0/0 |
| 1,000 | 100 | 10 | 4.50 | 0.291 | 0.256 | 0.361 | 0.290 | 0.336 | 3442.2 | 1.7% | 7.85 | 0/0/0 |
| 10,000 | 1,000 | 10 | 4.50 | 0.726 | 0.464 | 2.921 | 0.558 | 1.113 | 1376.9 | 4.4% | 13.88 | 0/0/0 |
| 100,000 | 100,000 | 1 | 0.00 | 1.738 | 1.474 | 3.042 | 1.711 | 1.997 | 575.4 | 10.4% | 15.85 | 0/0/0 |
| 100,000 | 50,000 | 2 | 0.50 | 2.054 | 1.747 | 2.788 | 2.021 | 2.364 | 487.0 | 12.3% | 15.78 | 0/0/0 |
| 100,000 | 20,000 | 5 | 2.00 | 2.582 | 2.270 | 3.472 | 2.558 | 2.910 | 387.3 | 15.5% | 16.53 | 2/2/1 |
| 100,000 | 10,000 | 10 | 4.50 | 3.647 | 3.317 | 5.089 | 3.617 | 3.979 | 274.2 | 21.9% | 15.95 | 0/0/0 |
| 100,000 | 2,000 | 50 | 24.50 | 11.034 | 10.016 | 12.316 | 11.054 | 11.556 | 90.6 | 66.2% | 16.44 | 0/0/0 |
| 100,000 | 1,000 | 100 | 49.50 | 20.294 | 18.698 | 22.026 | 20.246 | 21.526 | 49.3 | 121.8% | 16.66 | 0/0/0 |

~~~mermaid
xychart-beta
    title "100,000 objects — mean tick time by chain length"
    x-axis "Chain length (categorical)" [1, 2, 5, 10, 50, 100]
    y-axis "ms / tick" 0 --> 24
    line [1.738, 2.054, 2.582, 3.647, 11.034, 20.294]
    line [16.667, 16.667, 16.667, 16.667, 16.667, 16.667]
~~~

The second line is the 60 TPS time budget (16.667 ms). Chain length 100 exceeds it; length 50 remains below it in this run. At fixed object count the theoretical total ancestor visits grow linearly with chain length, not quadratically (a single growing chain is quadratic). The prototype's moderate-depth workloads do not justify redesigning the parallel traversal yet. The owner's expected game population is much smaller than the 100,000-object stress workload; do not extrapolate exact gameplay timings.

### H02 — deletion and hierarchy repair

Each scenario: 20 independent simulations, 100,000 initial objects in 10,000 chains of length 10, 5 warmup ticks. Timing separately covers the before tick, direct removal batch (no tick), repair tick, and after-repair tick (after an additional untimed settling tick). The benchmark validates output counts outside the timed ticks.

| Scenario | Removed | Remaining | Before mean / p95 | Removal mean / p95 | Repair mean / p95 | After mean / p95 | Mean removal + repair |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Single | 1 | 99,999 | 3.470 / 3.697 | 0.049 / 0.005 | 3.608 / 3.896 | 3.576 / 3.857 | 3.657 |
| Separated gaps | 15,000 | 85,000 | 3.456 / 3.645 | 1.144 / 1.971 | 3.155 / 3.379 | 3.043 / 3.326 | 4.299 |
| Contiguous gaps | 15,000 | 85,000 | 3.487 / 3.798 | 0.900 / 1.354 | 3.070 / 3.252 | 3.019 / 3.312 | 3.970 |

| Scenario / phase | Min | Max | Median | KiB/sample |
| --- | ---: | ---: | ---: | ---: |
| Single / before | 3.160 | 3.757 | 3.474 | 16.14 |
| Single / removal | 0.003 | 0.909 | 0.004 | 0.00 |
| Single / repair | 3.317 | 3.977 | 3.616 | 16.06 |
| Single / after | 3.271 | 3.883 | 3.624 | 16.07 |
| Separated / before | 3.208 | 3.998 | 3.430 | 16.19 |
| Separated / removal | 0.621 | 2.943 | 0.920 | 1159.05 |
| Separated / repair | 2.892 | 3.419 | 3.149 | 16.21 |
| Separated / after | 2.753 | 3.377 | 3.031 | 16.01 |
| Contiguous / before | 3.179 | 3.823 | 3.447 | 16.25 |
| Contiguous / removal | 0.648 | 1.570 | 0.851 | 1159.05 |
| Contiguous / repair | 2.801 | 3.284 | 3.075 | 16.18 |
| Contiguous / after | 2.699 | 3.494 | 3.016 | 16.09 |

No GC collections were reported in these deletion measurements. Mass removal allocates ~1.13 MiB process-wide per batch; steady ticks allocate ~16 KiB. The single removal's average is skewed by the 0.909 ms maximum; its median is 0.004 ms. Combined times are sums of means, not measured percentiles. The mass-removal repair ticks operate on fewer objects and shorter chains (mean depth 3.88 versus 4.50), so they do not isolate repair overhead from the reduced workload.

**Contiguous (logged as Consecutive) means adjacent deleted ancestors within the same batch, not deletion in consecutive simulation ticks.** The latter remains unsupported; see [parenting limitations](architecture.md#known-limitations-and-caller-contract).

All H01/H02 results exclude real gravity, Kepler propagation, rotational physics, rendering, command dispatch, network and game logic. The nominal TPS values are reciprocals of measured means, not delivered runtime rates. Repeat under a controlled build/environment before attributing regressions or claiming production performance.

## Recording future runs

Append a new row and chart category for each comparable measured run. Record:

| Field | What to capture |
| --- | --- |
| Run ID / date / commit | Unique ID, date, exact tested Git commit |
| Hardware and runtime | CPU, RAM, OS, .NET/Godot versions, Debug/Release, power profile |
| Workload | Object count, mode mix, source count, page occupancy, dt, origin and output policy |
| Protocol | Warmup count, measured count, timing boundaries, repetitions |
| Result | Mean ms/tick, theoretical TPS; median, p95 and max when available |
| Change | Feature or optimization since previous comparable run |
| Correctness | Test pass count, errors and tolerances |

Relative tick-cost change (%) = (new mean / baseline mean - 1) × 100. Positive means slower. Speedup = baseline mean / new mean. Only compare like-for-like workloads; changes in hardware, build or timing scope require a new comparison group.

## Future benchmark scenarios (not measured)

| Scenario | Purpose |
| --- | --- |
| Dynamic-only baseline, zero gravity | Regression comparison against B01 |
| Dynamic + one gravitational source | Cost of endpoint gravity evaluation |
| Dynamic + multiple celestial sources | Source lookup and hierarchy cost |
| Kepler-only and mixed populations | Analytical propagation and mode transition cost |
| Sparse pages and lifecycle churn | Allocator, cleanup and buffer memory |
| Sequential vs parallel; repeat page-size experiments with gravity | Scheduling crossover and granularity |
| Concurrent snapshot consumer | Publication latency, contention and correctness |
| Full host integration | Commands, rendering and actual real-time headroom |

Keep separate history tables/charts for materially different workloads once measurements exist. A feature that adds necessary work can legitimately increase tick time; performance is not a substitute for correctness or physical accuracy.
