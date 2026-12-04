# Runbook — dependency CVE scans (P6 spec 05, plan/09 §6)

**Owner of the clock:** the person on release duty. **Policy:** a **Critical** advisory is red
immediately; the plan's *"no Critical open > 7 days"* is a **response** deadline, not a scanner
threshold, so it is tracked by hand in the table at the bottom.

## What runs, and where

| job | trigger | command | red when |
|---|---|---|---|
| `deps` in `.github/workflows/ci.yml` | every push / PR | `bash scripts/deps-scan.sh --out out/deps-scan` | any **Critical** (NuGet or npm) |
| `scan` in `.github/workflows/dependency-scan.yml` | Mondays 06:00 UTC + manual dispatch | `bash scripts/deps-scan.sh --out out/deps-scan --fail-on critical` | any **Critical** |

Both call **the same script** — there is no second copy of the policy to drift. Each job uploads the run
directory as an artifact (30 days in CI, 90 days weekly), including on the failing run: the report is the
thing to read, not just the red X. A scan needs no database, no build, no secret and `contents: read`.

Dependency advisories are published against versions **already merged**, which is why the weekly run
exists: the PR scan cannot see an advisory that did not exist when the PR ran.

## Reading a red run

1. Open the run's artifact → `out/deps-scan/<UTC>/report.md`. The advisory table gives ecosystem, package,
   severity, resolved version, scope (direct/transitive/prod/dev), fixed-in version where published, and
   the advisory URL.
2. `report.json` is the same data normalized, for anything scripted.
3. Confirm it is not a stale lockfile or a scanner hiccup: rerun locally (below). If the local run is green
   and CI is red, compare the commit — CI runs the pushed tree, not your working copy.

## Reproduce locally

```bash
bash scripts/deps-scan.sh                          # PASS/FAIL, exit 0/2, report under out/deps-scan/
bash scripts/deps-scan.sh --fail-on high           # stricter gate, same report
bash scripts/deps-scan.sh --no-gate                # report only, never red (local triage)
open out/deps-scan/<UTC>/report.md
```

Exit codes: **0** no advisory at/above the gate · **2** gate breached · **3** no report could be produced
(network/index failure, missing lockfile, broken restore). **Exit 3 is not a pass** — treat it as unknown
and rerun; never record it as 0 advisories.

## Fixing a Critical

1. Bump the package to the fixed version the report names (`fixed in` column). Prefer the smallest bump that
   leaves the fixed version range.
2. `dotnet restore Nabd.slnx` — the repo's own NuGet audit (`TreatWarningsAsErrors=true`) will fail the build
   on **any** remaining advisory, which is the second net; do not treat that failure as unrelated.
3. Run the affected suites (`dotnet test tests/Nabd.IsolationSuite`, `npm test` in `src/Web/Nabd.Web` when a
   front-end package moved), then `bash scripts/deps-scan.sh` again.
4. No fixed version published yet? Record it in the table below with the date first seen and the reason the
   package cannot move (pinned by a framework, no release). That record **is** the clock. An unrecorded
   Critical is an open Critical.

## The 7-day clock (fill by hand, one row per open Critical)

| advisory | package | ecosystem | first seen | age | why it cannot move yet |
|---|---|---|---|---|---|
| — | — | — | — | — | none open on 2026-12-04 |

## Never do this to go green

- Add `NU1901`–`NU1904` to `<NoWarn>` or set `NuGetAuditLevel=none` / `NuGetAuditMode=direct` to hide a
  transitive hit. That disables the net, not the vulnerability.
- Run CI with `--no-gate`, or raise the threshold past `critical`.
- Use `npm audit fix --force` or a blind major bump: a bump is a reviewed change with its suites run.
- Record exit **3** (no report) as "0 advisories".

## What this does not cover

- **Image secret grep** (`07 §11`, 09 §6's other row) — **deferred by his word**: no image is built in this
  repo yet, so there is nothing to grep. It belongs to the container spec.
- SBOM, licence scanning, container/OS CVE scanning, repository secret scanning, Dependabot/Renovate
  auto-bumps, and any alert routing (spec 09's subject).
- The npm advisory feed and NuGet's index are **live**: two runs on different days may legitimately differ.
