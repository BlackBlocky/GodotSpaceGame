# AI workflow — documentation updates

This is the maintainer runbook for ChatGPT, Codex and other coding agents. It is not game architecture documentation. Follow it when the owner requests a documentation update (including "doc update"). Do not run updates or modify implementation autonomously.

## Review checkpoint

- Last fully reviewed source commit: `9c32f32d25cd30b68299d1cd49553f7e6200f580` (main).
- Review scope: all Orbitum source and tests, C#/GDScript Godot integration, scenes and project configuration, and the documentation tree plus README overview.
- Review date: 2026-12-04.
- Verification: standalone .NET 8 compilation and Orbitum test runner in a temporary copy, with 20/20 passing and three existing nullable warnings in `TestRunner.cs`. The full Godot project build stopped during SDK resolution because access to the user NuGet configuration was denied. Scene rendering, interactive input and shutdown were inspected in source. The historical benchmark environments were not reproduced.

The checkpoint identifies the exact repository snapshot inspected. See the [open integration findings](architecture.md#open-integration-findings).

Previous full review (2026-11-24): `7c3710a4a15ba081b2c98ac6101e66eb58689563`. It covered Orbitum source, Godot integration, project configuration and project documentation by source inspection.

Physics design update (2026-11-24): partial review at source head e3c752d092e0be28db0212ab180b016a63c5e404; inspected relevant Orbitum storage, architecture and roadmap, and the comparison against the prior checkpoint (only documentation workflow additions). Global full-review checkpoint retained; no build or tests performed.

Command architecture update (2026-11-24): partial review at source head e9bf5deb96e52a9fc19ac267ee8d4978a21fdf56; reviewed relevant Orbitum storage, architecture, physics, networking and roadmap. Comparison against the global checkpoint contained documentation-only changes. Global checkpoint retained; no build, tests or benchmarks performed.

Thread scheduling design update (2026-11-24): partial review at source head aa0d90f3359b6a72896915f123d229998cbef276; reviewed relevant simulation source, Godot bridge/configuration, command architecture, physics, networking and roadmap. Comparison against the global checkpoint contained documentation-only changes. Global checkpoint retained; no build, tests or benchmarks performed.

Snapshot bucket design update (2026-11-25): partial review at source head 2f4af155de7d39203c00c5843140fc3975554344; compared against the global checkpoint and inspected Core, Simulation, SpaceEngine and relevant architecture/roadmap. Recorded the manual tick prototype, unscheduled cleanup method and planned page-local snapshot buckets. Global checkpoint retained; no build, tests or benchmarks performed.

Parenting feature update (2026-12-14): partial source review at `2fad1683a60145baa24f259c31ff72b1849da29e` (`parentsAndPlanets`). Comparison with the global checkpoint shows 19 commits ahead and zero behind, with the checkpoint as merge base. Reviewed changed parenting implementation, test/benchmark source and runner configuration, Godot startup toggle, scene/configuration changes, and affected documentation. Owner reported all functional tests passed and supplied the final 3/3 benchmark output. No independent build, tests or benchmarks were performed; no full-tree review was completed. Global full-review checkpoint retained. Documented unsupported consecutive deletion ticks and cycles, and a proposed (not implemented) authoritative deletion-deferral guard.

## Incremental update procedure

1. Resolve the requested branch (default: main) to an immutable head SHA before reading. Read this runbook and existing relevant documentation.
2. Check that the checkpoint exists and is an ancestor of the target head. Inspect the diff from checkpoint to head, including added, removed, renamed and modified files. Example local commands:
   ```sh
   git merge-base --is-ancestor <checkpoint> <target>
   git diff --name-status <checkpoint> <target>
   git diff <checkpoint> <target> -- src/ docs/ README.md GodotSpaceGame.csproj project.godot scenes/
   ```
   With GitHub-only access, use the commit comparison API and fetch changed files at the pinned target SHA. Check for pagination/truncation; never assume a partial diff is complete.
3. Read affected implementations in context, including callers, dependencies, public interfaces, tests and configuration. Use the diff to limit investigation, not as the sole source of truth. If no relevant changes exist, avoid rewriting documents merely for activity.
4. Reconcile actual source with prior design decisions. Update only affected sections and cross-references. Preserve still-valid plans and explain superseded decisions where useful. Incorporate explicit new owner decisions, labeling them as plans if not implemented.
5. Review the resulting documentation for contradictions, outdated identifiers, broken links, misleading roadmap checkboxes and unsupported performance claims. Inspect the final diff.
6. Advance the checkpoint in this file to the immutable source SHA actually reviewed, along with date, scope and verification status. Never use the SHA of the documentation commit being created (self-reference). Do not advance the global checkpoint for a partial review that leaves other relevant changes unexamined; describe partial scope separately.
7. If authorized to write, commit the documentation and checkpoint together on the requested branch. Preserve unrelated changes, avoid force pushes, and verify the resulting branch/commit. If the branch moved, inspect new changes before rebasing or retrying. Report files, commit, review findings, limitations and any decisions made without explicit owner direction.

## Documentation map

| File | Responsibility |
| --- | --- |
| [README.md](../README.md) | Project overview, status, technology, documentation links and AI disclosure |
| [architecture.md](architecture.md) | Overall Godot/Orbitum boundaries and integration |
| [orbitum/architecture.md](orbitum/architecture.md) | Detailed simulation implementation, data structures, invariants, complexity, design and validation |
| [orbitum/physics.md](orbitum/physics.md) | Planned hybrid physics, Kepler propagation, Velocity Verlet, mode transitions, validation |
| [orbitum/performance.md](orbitum/performance.md) | Measured performance history, test protocol and future benchmark workloads |
| [networking.md](networking.md) | Multiplayer design, authority, replication and transport |
| [roadmap.md](roadmap.md) | Milestones and source-level implementation status |
| [milestones.md](milestones.md) | Chronological development record and historical screenshot in `docs/images/` |

Key source paths include `src/Orbitum/`, `src/SpaceEngine.cs`, `src/OrbitumNode.gd`, `src/tiny_ship.gd`, `project.godot` and `scenes/`. Expand this map when the project structure changes.

## Quality rules

- Write project documentation in English, matching the existing style.
- Distinguish implemented behavior, intended design, open questions and measured results. A TODO or illustrative code snippet is not an implemented feature.
- Treat source as authoritative for current behavior, and the owner's stated decisions as authoritative for future intent. Do not silently convert a suggestion into an accepted decision.
- Keep architecture details technically precise: ownership, data lifetime, validity, threading, complexity assumptions, numerical precision and failure cases. Avoid claiming performance without measurements.
- Keep roadmap items checked only when their stated scope is present in source. State whether tests were actually run.
- Preserve AI authorship disclosures. Do not alter licensing, unrelated source, dependencies or gameplay logic as part of documentation maintenance. Report discovered defects separately; add source TODOs only when requested.
- Avoid unnecessary duplication and wholesale rewrites. Keep useful context, design rationale and unimplemented plans unless explicitly superseded.
- If repository access, diffs or source are incomplete, state the limitation and do not mark the review complete.

## When to perform a full review

Prefer incremental updates after completed features or meaningful architecture changes, rather than every commit. Perform a broader review after major refactors, milestone completion, long gaps, inconsistent documentation, missing/non-ancestor checkpoints, or unreliable/truncated comparisons. Full reviews inspect the complete relevant source tree and all documentation, not just changed lines.

This runbook is maintained alongside the documentation and may be improved when the owner requests workflow changes.
