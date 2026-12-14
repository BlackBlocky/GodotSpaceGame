# Orbitum — physics and orbital simulation

> Design specification, reconciled with source on 2026-12-04. Written by ChatGPT (OpenAI) from the owner's design discussion and reviewed source. Orbitum implements two-phase Velocity Verlet with zero gravity. Godot submits automatic tick requests and world-space ship acceleration. Gravity, orbital propagation and hybrid transitions remain planned. See the [review checkpoint](../ai-documentation-workflow.md#review-checkpoint).

## 1. Goals and physical model

Orbitum should support stable, predictable orbits over arbitrarily many revolutions within the numerical limits of its representation, Newtonian ship manoeuvres, local physics interactions, time warp and large populations of inactive objects. An undisturbed station must not gain altitude, change orbital plane or spiral away merely because time passes or a player observes it.

Use a hybrid simulation: **Dynamic Mode** for active physical interactions and **Keplerian Mode** for unperturbed trajectories. For ordinary SpaceObjects both modes represent the same physical object and expose the same position/velocity query contract. **Design decision (2026-12-03): celestial bodies (stars, planets, moons and other designated gravity sources) are permanently Keplerian; they never enter Dynamic Mode.** A parentless root has a prescribed reference state, not a fictitious orbit. Celestial trajectories are prescribed and receive no gravitational feedback from ordinary SpaceObjects. Keplerian is not static: the object continues to move even when no update is executed.

Start with a prescribed dominant central body, point-mass Newtonian gravity and negligible spacecraft mass relative to that body. Real orbits can precess or change through third-body gravity, oblateness, atmospheric drag, radiation pressure or thrust. Such effects are intentionally absent from the initial idealized model. Do not introduce numerical drift as a substitute for real perturbations. Full N-body dynamics are not an initial requirement.

Use SI units: metres, seconds, kilograms, radians, m/s, m/s². G ≈ 6.67430 × 10⁻¹¹ m³/(kg·s²); store the gravitational parameter μ = GM directly if known. Use doubles for positions, velocities, gravity, orbital math and time; subtract a local origin in double precision before producing Godot float coordinates. At extreme distances use hierarchical/sector coordinates if required. Keep an authoritative simulation clock and fixed physics step independent of rendering.

## 2. Modes and transitions

| Mode | Authoritative state | Evolution |
| --- | --- | --- |
| Dynamic | Position, velocity, acceleration cache, parent ID, state time | Fixed-step Velocity Verlet, external forces and accepted impulses |
| Keplerian | Parent ID, gravitational parameter or immutable parent revision, reference epoch and orbital state | Evaluate the two-body solution at requested time; no accumulated per-tick integration |

Position/velocity caches in Keplerian Mode are derived, timestamped, and never a second source of truth. Rotation, mass, identity and gameplay relationships survive either mode. A free-flying object without a valid central body may require a separate ballistic trajectory representation (r = r₀ + v₀ Δt) or remain Dynamic; do not fabricate an orbit.

### State machine (ordinary SpaceObjects only)

Celestial bodies are excluded from this state machine. Their Keplerian-only policy is invariant under proximity, collisions, thrust, impulses and failed propagation. Reject incompatible motion commands and invalid orbital configurations; report propagation failures without switching to Dynamic. Explicit validated orbital configuration changes may replace their prescribed trajectory.

~~~mermaid
stateDiagram-v2
    [*] --> Dynamic
    Dynamic --> Keplerian: Outside all zones, quiet for grace interval, valid orbit, no interaction
    Keplerian --> Dynamic: Activation zone, thrust, impulse, collision risk or active interaction
~~~

- Enter Dynamic immediately before applying thrust, an external impulse, a collision or a docking constraint requiring integration. A pending local physical interaction may activate in advance. A parent change is a timed physical event, not a teleport.
- Stay Dynamic while thrust or other non-Keplerian effects are active, while constraints require it, or while the quiet timer has not expired. Refresh the timer on external disturbances, not on central gravity (which acts continuously).
- The owner's starting policy is approximately 10 simulation seconds after the last disturbance before returning to Keplerian Mode. Make the grace interval configurable. Use the simulation clock, not rendering or wall-clock time. If a collision/constraint remains active, do not sleep merely because ten seconds elapsed.
- Design decision (2026-12-14): player-driven activation zones force ordinary objects into Dynamic Mode. Every ordinary object within any activation zone stays Dynamic; outside all zones, return to Keplerian only after the configurable ten-second simulation-time grace period, no active interaction or disturbance, and a valid analytical trajectory. Celestial bodies remain permanently Keplerian. Activation and rendering distances are configurable; activation should cover the output region, with a predictive safety margin where required. No autonomous distant activity is required by the initial player-driven gameplay policy.
- If no valid analytical trajectory can be constructed, remain Dynamic and report the reason. The initial implementation may accept bound ellipses only; escape trajectories and radial motion must not silently be treated as circles.

### Transition invariants

At the same authoritative time t, sample the outgoing state, then construct the incoming state. Preserve position and velocity within explicit tolerances, orientation, mass and object ID. Recompute/invalidate cached acceleration on entry to Dynamic. Do not double-step or apply a queued impulse twice.

Dynamic → Keplerian: compute the osculating two-body orbit from the current position and velocity relative to its selected parent. This preserves the instantaneous state, including any errors accumulated while Dynamic. Do not snap a nearly circular trajectory to a perfect circle unless explicitly requested as a gameplay feature.

Keplerian → Dynamic: evaluate position AND velocity at the transition time, initialize the Dynamic state, then apply the external command/impulse exactly once. For a direct velocity impulse without sustained forces, an optional shortcut is to evaluate the orbit, add Δv, and construct the replacement orbit at the same epoch. Continuous thrust is handled by Dynamic Mode; many small orbital impulses are an alternative approximation, not required initially.

## 3. Newtonian mechanics

Let bold r and v denote the spacecraft state relative to the primary in an inertial, right-handed frame; r = |r|, v = |v|. For a primary at world position R and velocity V, relative state is r = x − R and v = u − V. Add R and V back to the propagated state to obtain world coordinates at the same time.

$$
\ddot{\mathbf r}=-\frac{\mu}{r^3}\mathbf r,\qquad
\mu=G M
$$

The exact isolated relative two-body problem uses μ = G(M + m); for test particles Orbitum approximates μ = GM. The parent-relative Kepler solution assumes a consistent isolated relative problem; a prescribed accelerating parent plus ignored third-body differential gravity is a modelling approximation. In Dynamic Mode, if integrating relative state, account for the chosen reference-frame acceleration consistently; alternatively integrate in a world inertial frame with gravity evaluated at the parent's position at each endpoint. Do not mix the two approaches or subtract parent acceleration twice.

For thrust F in newtons and spacecraft mass m, a_thrust = F/m. Convert ship-local thrust direction to the inertial frame. Total acceleration is central gravity plus explicitly modelled external accelerations. An impulse J changes velocity by Δv = J/m. Reject nonfinite states and nonpositive mass where a force-to-acceleration conversion is needed. Handle physical surface impacts before r approaches zero; do not divide by zero.

For a circular orbit at radius r (distance from centre, not altitude):

$$
v_c=\sqrt{\frac{\mu}{r}},\qquad
v_{esc}=\sqrt{\frac{2\mu}{r}},\qquad
T=2\pi\sqrt{\frac{r^3}{\mu}}
$$

The circular velocity is tangent to the sphere and perpendicular to r. A planet of radius R has orbital altitude r − R. A tangential prograde impulse from a circular orbit raises the opposite apsis if still bound; retrograde lowers it. A radial or out-of-plane impulse changes other elements as well. Beyond escape speed the trajectory is unbound.

## 4. Dynamic Mode — Velocity Verlet

Naive explicit Euler advances position using old velocity and then updates velocity. Semi-implicit Euler instead updates velocity first, then position; it is already symplectic for conservative separable systems but only first-order accurate. Both introduce discretization errors, including incorrect phase and orbital shape. Float64 helps roundoff but cannot remove integration error.

Use **Velocity Verlet** as the baseline fixed-step integrator:

$$
\mathbf{r}_{n+1}=\mathbf{r}_n+\mathbf{v}_n\Delta t+\frac{1}{2}\mathbf{a}_n\Delta t^2
$$

$$
\mathbf{a}_{n+1}=\mathrm{Acceleration}(\mathbf{r}_{n+1},t_{n+1})
$$

$$
\mathbf{v}_{n+1}=\mathbf{v}_n+\frac{1}{2}(\mathbf{a}_n+\mathbf{a}_{n+1})\Delta t
$$

For smooth position-dependent conservative forces, fixed-step Verlet is second-order accurate, symplectic and time-reversible in exact arithmetic. Energy error is generally bounded/oscillatory in suitable stable regimes, not identically zero. Orbital phase and apsidal orientation can still drift; this is why undisturbed trajectories use the Kepler solver. Strong thrust, discontinuous forces, velocity-dependent drag and constraints require appropriate force handling; do not assume the symplectic properties extend to them.

Current implementation pattern (abridged from SpaceObject.cs):

~~~csharp
void DynamicPhysicsStep_CalcNext(double dt, double t)
{
    Vector3d a0 = CalculateTotalAcceleration(Position, t);
    NextPosition = Position + Velocity * dt + a0 * (0.5 * dt * dt);
    Vector3d a1 = CalculateTotalAcceleration(NextPosition, t + dt);
    NextVelocity = Velocity + (a0 + a1) * (0.5 * dt);
    Acceleration = Vector3d.Zero;
}

void DynamicPhysicsStep_Apply()
{
    Position = NextPosition;
    Velocity = NextVelocity;
}
~~~

The current implementation computes both endpoint accelerations every step. `CalculateTotalAcceleration` returns the external accumulator plus a zero gravity placeholder. Each integration step holds the accumulated acceleration constant and then resets it. Commands add to that accumulator when processed. During catch-up, different input samples can land in the same step because the current queue does not bind commands to individual tick requests.

With future gravity, an optional cache could reuse the previous a1 while endpoint inputs stay unchanged. Invalidate it when a command, thrust, orientation, parent or mass changes the current acceleration. Precompute the prescribed celestial states at t and t + dt in parent-before-child order. The second evaluation can use both the object's new position and the source's new position without a global intermediate integration barrier. Apply instantaneous impulses at defined tick boundaries. Known force discontinuities may need split steps, and velocity-dependent forces such as drag may need an extended or alternative integrator.

The prototype uses a fixed dt of 1/60 s. Godot rendering cadence can affect when requests arrive. The integration step size remains fixed under overload. The production rate remains open. See [thread scheduling and snapshots](architecture.md#externally-clocked-simulation-thread). Choose dt from convergence tests, shortest expected orbital timescales and close-approach requirements. Smaller steps improve accuracy and increase cost. Limit warp or substep active motion.

### Implemented parenting versus future orbital physics

The Dynamic prototype now supports parent-only motion inheritance and hierarchy repair. Absolute positions receive the sum of ordinary ancestors' staged position deltas; the stored velocity is a local contribution, not necessarily the effective world velocity. Planet flags exclude those ancestors' motion from this inheritance but do not stop traversal. Planet flags do not yet imply gravitational attraction or analytic orbit propagation. The current attachment operation resets ordinary-parent local velocity; preserving world velocity on attachment remains an API design option. See [parenting semantics and limits](architecture.md#implemented-parenting-and-hierarchy-repair). The documented deletion-free settling tick and acyclic hierarchy requirements also apply here. Rotation propagation, orbital reference-frame transforms and gravitational endpoint evaluation remain planned.

## 5. Keplerian Mode — orbital elements

A conic with known μ, reference frame and epoch is described by six independent quantities:

| Symbol | Meaning |
| --- | --- |
| a | Semi-major axis, metres; positive for an ellipse |
| e | Eccentricity; 0 circle, 0 < e < 1 ellipse, 1 parabola, > 1 hyperbola |
| i | Inclination to reference plane, radians |
| Ω | Longitude/right ascension of ascending node, radians |
| ω | Argument of periapsis, radians |
| M₀ | Mean anomaly at epoch t₀, radians (alternatively true anomaly ν₀) |

The first five remain constant under ideal two-body motion. Phase evolves nonuniformly in true anomaly; mean anomaly advances uniformly for an ellipse. The primary is at a focus, not generally the ellipse centre. Periapsis is the closest point, apoapsis the farthest point.

For bound orbits:

$$
p=a(1-e^2),\quad r_p=a(1-e),\quad r_a=a(1+e),\quad
r(\nu)=\frac{p}{1+e\cos\nu}
$$

Specific orbital energy ε, angular momentum h and eccentricity vector are invariants:

$$
\varepsilon=\frac{v^2}{2}-\frac{\mu}{r},\qquad
\mathbf h=\mathbf r\times\mathbf v,\qquad
\mathbf e=\frac{\mathbf v\times\mathbf h}{\mu}-\frac{\mathbf r}{r}
$$

$$
a=-\frac{\mu}{2\varepsilon},\quad e=|\mathbf e|,\quad
p=\frac{|\mathbf h|^2}{\mu},\quad
v^2=\mu\left(\frac2r-\frac1a\right)
$$

The final relation is the vis-viva equation. Negative ε indicates a bound orbit, positive ε an unbound hyperbola; near-zero ε requires special handling.

### State → elements (nondegenerate elliptical case)

1. Convert world state to relative inertial r and v at epoch t₀. Compute ε, h, eccentricity vector and a, e, p as above.
2. Define k = (0,0,1) as the reference-plane normal and node vector N = k × h. Define ĥ = h/|h|. Inclination i = atan2(sqrt(h_x² + h_y²), h_z).
3. Ω = atan2(N_y, N_x). Define signedAngle(A,B,ĥ) = atan2(ĥ · (A × B), A · B). Then ω = signedAngle(N, e_vector, ĥ) and ν₀ = signedAngle(e_vector, r, ĥ).
4. Convert ν₀ to eccentric anomaly: E₀ = atan2(sqrt(1−e²) sin ν₀, e + cos ν₀). Store M₀ = E₀ − e sin E₀ and epoch t₀. Normalize angular conventions consistently.

Circular or equatorial orbits make one or more classical angles undefined. Never divide by a near-zero node or eccentricity vector. Use a nonsingular internal representation, e.g. epoch state vectors with a universal-variable propagator, or a direct orbital-plane orthonormal basis and phase for ellipses. Classical elements can remain derived display/debug information. Nearly radial motion (|h| near zero), invalid μ and near-parabolic energy need explicit classification and failure handling. The exact canonical representation is an implementation decision, not a requirement to store six singular angles.

### Elliptic propagation — elements → state at arbitrary time

Compute mean motion n and mean anomaly:

$$
n=\sqrt{\frac{\mu}{a^3}},\quad T=\frac{2\pi}{n},\quad
M(t)=M_0+n(t-t_0)
$$

Reduce the phase modulo 2π before solving; for very large elapsed times, carefully reduce elapsed time modulo T and use a bounded/split clock if necessary to retain phase precision. Do not accumulate M each tick. Solve Kepler's equation E − e sin E = M with a numerical root solver (not a time integrator). Newton iteration:

$$
E_{j+1}=E_j-\frac{E_j-e\sin E_j-M}{1-e\cos E_j}
$$

For modest e, E=M is a reasonable starting guess. Use a bounded iteration count, residual tolerance and bracketed fallback on high-eccentricity cases (for M normalized to [−π,π], the root is bracketed by [−π,π]). A failed solve must be reported, not published as NaN. In the orbital plane (perifocal basis P,Q, P towards periapsis):

$$
r=a(1-e\cos E)
$$

$$
\mathbf r=a(\cos E-e)\mathbf P+a\sqrt{1-e^2}\sin E\mathbf Q
$$

$$
\mathbf v=\frac{an}{1-e\cos E}
[-\sin E\mathbf P+\sqrt{1-e^2}\cos E\mathbf Q]
$$

For classical elements with active right-handed rotations of column vectors, P and Q are the first two columns of Rz(Ω) Rx(i) Rz(ω). Alternatively choose P from the eccentricity direction and Q = ĥ × P; in a circular case select P from the epoch radius and set phase accordingly. Convert back to world position and velocity using the parent's state at t. Document the mapping from this mathematical z-up convention to Godot's coordinate convention; do not mix reference axes.

For hyperbolic/parabolic trajectories, the elliptic formula above is invalid. Extend with hyperbolic Kepler equation M = e sinh H − H, Barker's equation for parabolic orbits, or preferably a tested universal-variable Kepler propagator using Stumpff functions. Until supported, keep ordinary objects with such trajectories Dynamic (or use an explicitly implemented ballistic model only when gravity is absent). Reject unsupported celestial trajectories; they cannot fall back to Dynamic. Do not silently clamp e or a into elliptic ranges.

Analytic propagation means an exact solution of the chosen two-body differential equation in mathematical real arithmetic, evaluated numerically. Root tolerances, floating point and clock representation still cause finite error, but unchanged reference data prevents cumulative per-tick integration drift.

## 6. Integration with Orbitum and Godot

Existing SpaceObject is an unmanaged struct in 128-slot pages; it currently has Position, Velocity, Rotation, Mass, RelativePosition and identity/validity, plus tick-local Acceleration and public NextPosition/NextVelocity staging fields, parent IDs, planet flags, motion deltas and pre-tick inherited-velocity caches, but no orbit data. Keep the storage design, stable ulong IDs, and no direct Godot dependency. Candidate mode-specific unmanaged records, not class references inside SpaceObject:

~~~csharp
enum SimulationMode { Dynamic, Keplerian }
// Conceptual signatures; not an implemented API.
StateVector EvaluateState(ulong objectId, double time);
bool TryEnterKeplerian(ulong objectId, double time);
void EnterDynamic(ulong objectId, double time);
~~~

Candidate fields: mode discriminator, state epoch, last external disturbance time, dynamic acceleration cache, and a mode-specific payload or index into a separately managed unmanaged pool. Measure actual struct size and locality before choosing inline storage versus separate pools. Preserve IDs through transitions and avoid exposing stale refs; do not add managed references to ArrayPage<T> where T : unmanaged. A query for a Dynamic object returns its state at the published tick (or defined interpolation/prediction), not arbitrary exact past/future state; Keplerian objects support analytical arbitrary-time evaluation within the validity interval of their trajectory. Queries must not mutate canonical state.

The planned hybrid tick extends the current command, integration and publication phases. The owner drains commands, determines interactions, evaluates the celestial hierarchy at both step endpoints and prepares immutable force snapshots. Page workers independently integrate assigned Dynamic objects. The owner joins workers, completes ordinary-object transitions and events, updates any spatial index and publishes consistent state. Celestial objects stay Keplerian by design and use time-consistent parent states in a cycle-free hierarchy. Handle lifecycle, reparenting and changes to mass or μ at explicit boundaries. Preserve stable IDs across mode transitions.

Godot currently displays relative float positions with a zero origin. The target uses a moving observer origin and a defined authority for each object's state during local collision and gameplay. Activate ordinary local interaction bodies before contact. Celestial bodies remain prescribed collision geometry and do not receive impulses that change their motion. Exchange impulses or transfer integration authority under a contract that applies each force once. If Godot is temporarily authoritative for a local interaction, recover both position and velocity in the correct inertial frame at handoff. Local proximity and rendering are independent of analytic propagation.

### Player-driven activation, sparse chunks and observer output (planned, 2026-12-14)

- Separate global simulation relevance from per-observer presentation relevance. The core accepts generic activation zones and output regions (not Godot player objects). Any player's zone can activate an ordinary object globally, once; overlapping zones do not duplicate integration. Remote Dynamic objects continue to simulate internally but are excluded from unrelated observers' output buffers.
- Use a sparse 3D spatial hash grid for Dynamic objects only, initially configurable 100 × 100 × 100 m cells. Key by three signed 64-bit chunk coordinates computed using floor(worldPosition / cellSize), including negative coordinates. Store only occupied cells; stable object IDs remain independent of chunk keys and the existing ArrayPage storage remains authoritative.
- After final positions including parent inheritance are resolved, calculate chunk assignments in parallel. Candidate implementation: reusable worker-local collections merged before publication; alternatively benchmark a concurrent dictionary with thread-safe values. Rebuilding the index each tick is an option, not a requirement. Never publish a partially built index.
- Ordinary Keplerian objects are not included in the spatial index or regular render output. Spread analytical discovery checks over ticks, initially using tick modulo N == object ID modulo N (example N=100 at 60 TPS, about 1.67 simulation seconds). Evaluate the trajectory at the actual simulation time, test against activation zones, and immediately transition relevant objects to Dynamic before indexing/output. Otherwise discard the sampled state; no per-tick integration or persistent chunk membership is required. Consider bucketed scheduling if scanning becomes costly.
- Point-in-time discovery alone can miss fast encounters or cause visible pop-in. Use conservative predicted relative motion, object extent, adaptive check cadence or enlarged activation margins as required to guarantee collision-relevant activation before contact. Teleports, new zones and externally initiated interactions require immediate checks where relevant. Exact thresholds and algorithms remain open to testing.
- Output queries select only relevant Dynamic chunks for each observer, then filter candidates against the requested region if needed. The activation region should cover the ordinary-object render region so that visible objects are already Dynamic. Objects leaving the region can remain Dynamic internally during the grace period without remaining visible. Large queries should avoid blindly enumerating vast numbers of empty cells; benchmark scanning occupied cells or a coarser hierarchy.
- Celestial bodies use a separate output path, independent of ordinary chunks, with observer-relative double-to-float conversion and appropriate large-distance rendering policy. They never enter Dynamic.
- Keep the spatial index and matching object state at the same tick. The simulation owns the global index; publish only selected per-observer object states plus celestial data through coherent reusable/triple-buffered snapshots. A shared full-world index need not be copied to Godot or network clients. Buffer ownership must prevent overwriting snapshots still being read. Godot queries/submits regions through the engine interface; rendering and network delivery do not determine canonical physics.
- This is a design proposal, not implemented or benchmarked functionality. Measure analytical discovery, index rebuild/merge, sparse queries, observer output and buffer costs with mixed workloads; validate negative coordinates, overlapping zones, rapid crossings, grace timing, remote activation and snapshot consistency.

For multiplayer, the authoritative host owns simulation time, mode transitions and force events. Dynamic objects use timestamped snapshots; Keplerian objects can replicate parent ID/revision, epoch and orbital state on creation/change and occasional correction. Clients may evaluate the same trajectory for interpolation and prediction; reconcile against authoritative versions (do not promise bit-identical cross-platform floating point). Persist the canonical state, clock/epoch, parent reference and mode; advancing simulation while offline is a separate game rule, not a mandatory wall-clock policy.

## 7. Future extensions and limits

- Patched conics: model one dominant primary at a time. Detect entry/exit of a sphere of influence, evaluate the old trajectory at the crossing time, transform into the new primary frame and construct a new orbit preserving world position/velocity. The transition is an approximation to real multi-body gravity. Avoid rapid boundary switching; detect events even during time warp or lazy evaluation. For a small body on a roughly circular orbit a common Laplace SOI approximation is r_SOI ≈ a_parent (m/M)^(2/5); it is not a physical discontinuity.
- Surface collision, atmosphere, perturbations, docking constraints can be added as distinct capabilities for ordinary objects. Full N-body celestial dynamics would require revisiting the permanent Keplerian policy and is not part of this design. If they are enabled, a pure Kepler trajectory is only valid where those effects are negligible or intentionally excluded.
- Inactive objects can be evaluated after long intervals without replaying physics ticks, provided their parent, trajectory and relevant events remain valid. Detect impacts, escape and SOI crossings before blindly jumping past them.
- Time warp should advance Kepler trajectories cheaply while respecting scheduled events and active Dynamic integration constraints.

## 8. Implementation order and acceptance tests

The owner-reported 2026-12-03 run and the standalone 2026-12-04 .NET 8 review run passed all nine SpaceObject tests, covering stationary motion, constant velocity, constant acceleration, acceleration reset, summed accelerations, deceleration, constant-acceleration tick-rate independence, staged update and relative coordinates at large absolute positions. Simulation-level analytic checks also passed for 1,000 objects across eight ticks and 100,000 objects across one tick, including snapshot uniqueness and state consistency. All these cases use zero gravity. See [performance history](performance.md).

World-space external acceleration is implemented and held constant over each step. The ship prototype sends acceleration directly, so its mass is stored but does not scale that input. Object-local acceleration and force-to-acceleration conversion remain planned. See [tagged simulation commands](architecture.md#tagged-simulation-commands-and-command-buffer).

1. Build on existing Vector3d addition, subtraction, scaling and division. Add tested dot/cross/norm and finite checks, and define coordinate, time and parent conventions.
2. Extend the existing tagged commands, page-parallel Velocity Verlet and Godot visualization with dominant-source gravity and optional acceleration caching with invalidation.
3. Implement bound-orbit state conversion and propagation, including circular/equatorial handling. Choose canonical epoch representation and explicit unsupported-orbit policy.
4. Implement the permanently Keplerian celestial hierarchy, endpoint snapshots and ordinary-object transitions, configurable quiet interval and collision/interaction activation. Add parent/event handling and unified state queries.
5. Integrate observer-relative output, local Godot handoff, persistence, and eventually networking/time warp. Profile before optimizing storage and scheduling.

| Test | Expected result |
| --- | --- |
| Circular orbit: r=(r₀,0,0), v=(0,sqrt(μ/r₀),0) | Correct radius, period and tangent velocity |
| Earth-like reference: μ=3.986004418×10¹⁴ m³/s², r₀=7×10⁶ m | Circular speed ≈ 7546.05 m/s, period ≈ 5828.52 s |
| 100,000 analytical periods, including direct late-time queries | Canonical orbit unchanged; sampled states within defined phase/position/velocity tolerances |
| Elliptical, inclined, retrograde and equatorial/circular cases | State ↔ orbit round trip, finite results, correct plane and phase |
| High e and near-parabolic/radial/escape cases | Converged result or explicit unsupported/failure result; no NaN |
| Verlet against Kepler reference at fixed physical duration | In smooth regimes, halving dt reduces global error by about four in the asymptotic range |
| Energy and angular momentum without thrust | Kepler invariants within numeric tolerance; bounded Verlet energy error in tested stable regimes, no claim of exact conservation |
| Celestial mode invariant | Stars, planets and moons never enter Dynamic, including under invalid commands, proximity, collision and propagation failure |
| Celestial endpoint snapshots | Parent-before-child states at both endpoints; identical ordinary-object results regardless of page processing order |
| Dynamic ↔ Keplerian (ordinary objects, including repeated transitions) | Same position/velocity at boundary, no double impulse or spurious jump; track accumulated transition error |
| Prograde/retrograde and plane-change impulses | Correct changed energy, apsides and inclination; unbound state handled |
| Quiet timer, active thrust, collision risk, proximity hysteresis | Correct transition rules, no flapping, no premature sleep |
| Parent motion and reparenting; two observers | Consistent world position/velocity, independent local origins |
| Time warp, save/load and network prediction | Preserved epoch and canonical orbit, valid event handling, bounded reconciliation error |

Choose scale-aware absolute and relative error thresholds before implementation acceptance; exact equality of floating-point positions is not an appropriate criterion. Benchmark Dynamic-only, mixed and Keplerian-heavy worlds, lazy queries, page scans, memory and transition churn; the initial Dynamic-only measurement is recorded in [performance history](performance.md); mixed and gravitational workloads remain unmeasured.

## References and further reading

- [Orbital Mechanics & Astrodynamics — Classical Orbital Elements and the State Vector](https://orbital-mechanics.space/classical-orbital-elements/orbital-elements-and-the-state-vector.html)
- [Orbital Mechanics & Astrodynamics — Perifocal Frame](https://orbital-mechanics.space/classical-orbital-elements/perifocal-frame.html)
- [University of Bielefeld — The Verlet Algorithm and Symplectic Integration](https://roesner.pages.ub.uni-bielefeld.de/lectures/computational-physics/semester/sose2026/lecture/07_ode/06_verlet_symplectic.html)
- [Orbitum implementation architecture](architecture.md) and [roadmap](../roadmap.md).
