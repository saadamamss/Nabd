# P6 spec 05 S1 — dependency scan baseline (2026-12-04, dev rig)

**Environment:** dev rig (dotnet `10.0.403`, npm `11.12.1`, node `v24.15.0`), commit `7d05e33`.
**Script:** `scripts/deps-scan.sh`. **Artifacts:** `out/deps-scan/<UTC>/` (gitignored) —
`report.md`, `report.json`, `nuget-vulnerable.json`, `npm-audit.json`, `nuget-restore.log`,
`nuget-list.stderr`, `npm-audit.stderr`.

## Result: PASS — 0 advisories in either ecosystem

```
→ npm audit (src/Web/Nabd.Web)
  npm audit exit 0 (non-zero means advisories were found — parsed, not trusted)
→ dotnet restore Nabd.slnx (audit warnings demoted so the report can exist)
  restore 5 s
→ dotnet list package --vulnerable --include-transitive
  NuGet   projects  29  advisories   0  (critical 0 · high 0 · moderate 0 · low 0)
  npm     packages 507  advisories   0  (critical 0 · high 0 · moderate 0 · low 0)
  verdict PASS (gate: critical)
DEPENDENCY SCAN PASS          # exit 0
```

| surface | measured |
|---|---|
| NuGet projects in `Nabd.slnx` | **29** |
| NuGet advisories (direct + transitive) | **0** |
| npm packages | **507** — 58 prod · 450 dev · 174 optional |
| npm advisories | **0** (info 0 · low 0 · moderate 0 · high 0 · critical 0, `npm audit` exit 0) |
| restore (audit demoted) | **5 s** |
| whole scan, warm | **~10 s** (npm ~1 s + restore 5 s + list) |

## The three traps, measured (the probe is a throwaway project, since deleted)

**Probe:** a `net10.0` classlib with `Newtonsoft.Json 12.0.1` (GHSA-5crp-9r3c-p9vr, **High**), under
`spikes/` so it never enters the repo.

1. **`dotnet list package --vulnerable` exits 0 with an advisory present.**

   ```
   dotnet list probe.csproj package --vulnerable --include-transitive --format json > /dev/null
   LIST_EXIT=0
   ```

   The JSON carried `"severity": "High"` and the advisory URL. **The exit code cannot be the gate** — the
   script parses the JSON and decides; `--fail-on high` on the same probe returned **exit 2**, and the
   default `--fail-on critical` returned **exit 0** (the threshold is real, not decorative):

   ```
   NuGet   projects   1  advisories   1  (critical 0 · high 1 · moderate 0 · low 0)
   verdict FAIL (gate: high)        → exit 2
   verdict PASS (gate: critical)    → exit 0
   ```

2. **`TreatWarningsAsErrors=true` turns the audit into a restore failure, before any report exists.**

   ```
   dotnet restore probe.csproj -p:TreatWarningsAsErrors=true
   error NU1903: Warning As Error: Package 'Newtonsoft.Json' 12.0.1 has a known high severity
                 vulnerability, https://github.com/advisories/GHSA-5crp-9r3c-p9vr
   RESTORE_STRICT_EXIT=1
   ```

   With the settings inherited from `Directory.Build.props` (`NuGetAudit=true`, `NuGetAuditLevel=low`,
   `NuGetAuditMode=all`), **any** advisory — Low included — fails the normal build today. That is a good
   net, but it yields no severity breakdown and no artifact, and it would stop the scan itself. The scan
   therefore passes `-p:TreatWarningsAsErrors=false` **to its own restore only**; the build keeps its
   strictness. If someone removes that flag, the scan dies exactly when it matters.

3. **`npm audit` needs no `node_modules`.** `--package-lock-only` answered in about a second from the
   lockfile, so the scan adds no install and no build to CI. `npm audit` exits non-zero when it finds
   advisories; the script tolerates that exit and reads `metadata.vulnerabilities` instead, so the policy
   stays in one place.

## What this baseline proves, and what it does not

- Proven on this tree: both ecosystems are scannable with no database, no network service and no install,
  the report renders every advisory row (ecosystem, package, severity, version, scope, advisory URL), and
  the gate demonstrably fails on a real advisory.
- Not proven: that the GitHub Actions jobs run (S2), or that the 7-day response clock is anything but a
  runbook line (S3). The numbers are a dev-rig measurement; the advisory feed is live, so a later run may
  legitimately differ.
- **Not in scope, by his word:** the image secret grep (`07 §11`) — there is no built image in any commit
  to grep. It waits for the container spec.

## Reproduce

```bash
bash scripts/deps-scan.sh                       # baseline: PASS, exit 0
bash scripts/deps-scan.sh --fail-on high        # gate at High instead of Critical
bash scripts/deps-scan.sh --no-gate             # report only, never red
grep -c . out/deps-scan/<UTC>/report.md         # the artifact CI uploads
```
