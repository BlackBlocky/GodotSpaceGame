# Orbitum — performance history

> Maintained benchmark log. Initial entry documented by ChatGPT (OpenAI) from the owner's reported run on 2026-12-03 and the reviewed benchmark source. Results are not independently reproduced.

## Baseline and comparison

The canonical baseline workload is **100,000 Dynamic SpaceObjects**, with deterministic initial values, no gravitational sources, and complete `Simulation.DoTick()` output generation. Keep this workload available after adding new features so regressions can be compared separately from changes in workload.

| Run | Date | Feature state | Objects | Warmup / measured ticks | Mean tick | Theoretical TPS | Change vs B01 |
| --- | --- | --- | ---: | --- | ---: | ---: | ---: |
| B01 | 2026-12-03 | Dynamic Verlet, paged parallel update, triple-buffer output, zero gravity | 100,000 | 50 / 100 | 1.241 ms | 805.9 | Baseline |

### Mean tick duration — lower is better

```mermaid
xychart-beta
    title "100,000 Dynamic objects — mean tick duration"
    x-axis ["B01"]
    y-axis "Milliseconds per tick" 0 --> 2
    bar [1.241]
```

Only one actual benchmark run exists so far. Append measured points as development progresses; do not invent future results. Use the same workload and hardware/build configuration when comparing runs.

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

- 100,000 valid objects, 128 slots per page (782 pages), deterministic positions, velocities, accelerations, masses and rotations.
- Fixed simulated step: 0.1 s. This differs from the current Core configuration of 60 TPS; the benchmark directly invokes DoTick.
- No-op simulation logger; 50 warmup ticks with a snapshot request after each tick, allowing all three buffers to grow.
- 100 measured ticks: assign external acceleration before timing; accumulate Stopwatch time only around DoTick; request and count snapshot objects after timing.
- Includes both parallel passes, Velocity Verlet with zero gravity, relative-coordinate conversion at zero origin, filling and publishing buckets, clearing the next buffer and tick bookkeeping.
- Excludes population creation, external acceleration assignment, command dispatch, snapshot retrieval/validation, rendering, networking, gravity and Kepler propagation.
- Correctness is tested separately for all 100,000 objects, including IDs, state and unique output records. The benchmark checks output count after each tick.
- B01 environment: owner-reported run; exact CPU, RAM, OS version, build configuration, power profile and tested commit were not recorded. Do not assume hardware from unrelated project context.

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
| Sequential vs parallel; alternate page sizes | Scheduling crossover and granularity |
| Concurrent snapshot consumer | Publication latency, contention and correctness |
| Full host integration | Commands, rendering and actual real-time headroom |

Keep separate history tables/charts for materially different workloads once measurements exist. A feature that adds necessary work can legitimately increase tick time; performance is not a substitute for correctness or physical accuracy.
