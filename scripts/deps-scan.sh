#!/usr/bin/env bash
# P6 spec 05 — dependency CVE scan (NuGet + npm): measure, report, then gate.
#
# Why this exists: plan/09 §6 asks for a weekly dependency scan with "no Critical open > 7 days".
# Two measured traps on this tree shape the implementation:
#   1. `dotnet list package --vulnerable` exits 0 even when it finds an advisory, so the exit code
#      cannot be the gate — the JSON is parsed and the threshold is decided here.
#   2. Directory.Build.props sets TreatWarningsAsErrors=true, and NuGet audit is on at level=low,
#      mode=all: a vulnerable package fails `dotnet restore` with NU1903 before any report exists.
#      The scan therefore restores with -p:TreatWarningsAsErrors=false ON PURPOSE, so the audit
#      result becomes data; the normal build stays red — that is a second, independent net.
#
# Exit codes: 0 = no advisory at/above the gate · 2 = gate breached · 3 = report could not be produced.
#
# Usage: scripts/deps-scan.sh [--out DIR] [--fail-on critical|high|moderate|low] [--no-gate]
#                             [--no-restore] [--solution PATH] [--web-dir PATH] [-h]
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
OUT=""
THRESHOLD="critical"
NO_GATE=0
DO_RESTORE=1
SOLUTION="Nabd.slnx"
WEB_DIR="src/Web/Nabd.Web"

usage() {
  sed -n '2,20p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --out)        OUT="${2:?--out needs a directory}"; shift 2 ;;
    --fail-on)    THRESHOLD="${2:?--fail-on needs a severity}"; shift 2 ;;
    --no-gate)    NO_GATE=1; shift ;;
    --no-restore) DO_RESTORE=0; shift ;;
    --solution)   SOLUTION="${2:?--solution needs a path}"; shift 2 ;;
    --web-dir)    WEB_DIR="${2:?--web-dir needs a path}"; shift 2 ;;
    -h|--help)    usage; exit 0 ;;
    *)            echo "deps-scan: unknown argument '$1' (try --help)" >&2; exit 64 ;;
  esac
done

case "$THRESHOLD" in
  critical|high|moderate|low) ;;
  *) echo "deps-scan: --fail-on must be critical|high|moderate|low, got '$THRESHOLD'" >&2; exit 64 ;;
esac

cd "$ROOT"

TS="$(date -u +%Y%m%dT%H%M%SZ)"
OUT="${OUT:-$ROOT/out/deps-scan/$TS}"
mkdir -p "$OUT"

COMMIT="$(git rev-parse --short HEAD 2>/dev/null || echo unknown)"
DOTNET_VER="$(dotnet --version 2>/dev/null || echo missing)"
NPM_VER="$(npm --version 2>/dev/null || echo missing)"

NUGET_JSON="$OUT/nuget-vulnerable.json"
NPM_JSON="$OUT/npm-audit.json"

say() { printf '%s\n' "$*"; }

# ---------------------------------------------------------------------------
# 1) npm — first because it is seconds and needs no install (--package-lock-only).
#    npm exits non-zero when it finds advisories; that is expected data, not a failure.
# ---------------------------------------------------------------------------
say "→ npm audit ($WEB_DIR)"
NPM_STATUS=0
if [[ -f "$ROOT/$WEB_DIR/package-lock.json" ]]; then
  ( cd "$ROOT/$WEB_DIR" && npm audit --json --package-lock-only ) \
    > "$NPM_JSON" 2> "$OUT/npm-audit.stderr" || NPM_STATUS=$?
  say "  npm audit exit $NPM_STATUS (non-zero means advisories were found — parsed, not trusted)"
else
  say "  FAIL: $WEB_DIR/package-lock.json not found"
  printf '{"error":"package-lock.json not found"}\n' > "$NPM_JSON"
fi

# ---------------------------------------------------------------------------
# 2) NuGet — the audit warnings are demoted for this restore only (see header, trap 2).
# ---------------------------------------------------------------------------
if [[ ! -f "$ROOT/$SOLUTION" ]]; then
  say "FAIL: solution '$SOLUTION' not found under $ROOT"
  exit 3
fi

if (( DO_RESTORE )); then
  say "→ dotnet restore $SOLUTION (audit warnings demoted so the report can exist)"
  RESTORE_START=$(date +%s)
  if ! dotnet restore "$ROOT/$SOLUTION" -p:TreatWarningsAsErrors=false -v:q \
        > "$OUT/nuget-restore.log" 2>&1; then
    say "  FAIL: restore failed — see $OUT/nuget-restore.log"
    exit 3
  fi
  say "  restore $(( $(date +%s) - RESTORE_START )) s"
fi

say "→ dotnet list package --vulnerable --include-transitive"
if ! dotnet list "$ROOT/$SOLUTION" package --vulnerable --include-transitive --format json \
      > "$NUGET_JSON" 2> "$OUT/nuget-list.stderr"; then
  say "  FAIL: 'dotnet list' exited non-zero — see $OUT/nuget-list.stderr"
  exit 3
fi

# The command's exit code is useless (trap 1); the parse below is the gate.
if ! python3 -c 'import json,sys; json.load(open(sys.argv[1]))' "$NUGET_JSON" 2>/dev/null; then
  say "  FAIL: NuGet report is not valid JSON — see $OUT/nuget-list.stderr"
  exit 3
fi

# ---------------------------------------------------------------------------
# 3) One parse for both ecosystems: normalized report.json + human report.md + the verdict.
# ---------------------------------------------------------------------------
RC=0
python3 - "$NUGET_JSON" "$NPM_JSON" "$OUT" "$THRESHOLD" "$NO_GATE" \
         "$DOTNET_VER" "$NPM_VER" "$COMMIT" "$TS" <<'PY' || RC=$?
import json, os, sys

nuget_path, npm_path, out_dir, threshold, no_gate, dotnet_ver, npm_ver, commit, ts = sys.argv[1:10]
ORDER = {"low": 1, "moderate": 2, "high": 3, "critical": 4}
BUCKETS = ["critical", "high", "moderate", "low", "info"]

def load(path):
    with open(path) as f:
        return json.load(f)

def norm(sev):
    s = (sev or "").strip().lower()
    return s if s in BUCKETS else "unknown"

nuget = load(nuget_path)
npm = load(npm_path)

rows = []   # dict(ecosystem, package, severity, version, scope, fixed, url)
nuget_projects = 0
nuget_counts = {b: 0 for b in BUCKETS}

for project in nuget.get("projects", []):
    nuget_projects += 1
    for fw in project.get("frameworks", []) or []:
        for kind, key in (("direct", "topLevelPackages"), ("transitive", "transitivePackages")):
            for pkg in fw.get(key, []) or []:
                for v in pkg.get("vulnerabilities", []) or []:
                    sev = norm(v.get("severity"))
                    nuget_counts[sev] = nuget_counts.get(sev, 0) + 1
                    rows.append({
                        "ecosystem": "nuget", "package": pkg.get("id", "?"),
                        "severity": sev, "version": pkg.get("resolvedVersion", "?"),
                        "scope": kind, "fixed": "",
                        "url": v.get("advisoryurl", ""),
                        "project": os.path.basename(project.get("path", "")),
                    })

npm_meta = (npm.get("metadata") or {})
npm_counts = {b: 0 for b in BUCKETS}
npm_total = (npm_meta.get("dependencies") or {}).get("total", 0)
for name, adv in (npm.get("vulnerabilities") or {}).items():
    sev = norm(adv.get("severity"))
    npm_counts[sev] = npm_counts.get(sev, 0) + 1
    fix = adv.get("fixAvailable")
    fixed = fix.get("version", "") if isinstance(fix, dict) else ("yes" if fix is True else "")
    via = adv.get("via") or []
    url = ""
    for v in via:
        if isinstance(v, dict) and v.get("url"):
            url = v["url"]; break
    rows.append({
        "ecosystem": "npm", "package": name, "severity": sev,
        "version": adv.get("range", "?"),
        "scope": "direct" if adv.get("isDirect") else "transitive",
        "fixed": fixed, "url": url, "project": "Nabd.Web",
    })

if npm.get("error"):
    print(f"FAIL: npm audit produced no report ({npm['error']})", file=sys.stderr)
    sys.exit(3)

def gated(counts):
    return sum(n for b, n in counts.items() if b in ORDER and ORDER[b] >= ORDER[threshold])

breach = gated(nuget_counts) + gated(npm_counts)
verdict = "PASS" if breach == 0 else "FAIL"

report = {
    "generatedAt": ts, "commit": commit, "gate": threshold,
    "tools": {"dotnet": dotnet_ver, "npm": npm_ver},
    "verdict": verdict,
    "nuget": {"projects": nuget_projects, "counts": nuget_counts, "advisories": [r for r in rows if r["ecosystem"] == "nuget"]},
    "npm": {"packages": npm_total, "counts": npm_counts, "advisories": [r for r in rows if r["ecosystem"] == "npm"]},
}
with open(os.path.join(out_dir, "report.json"), "w") as f:
    json.dump(report, f, indent=2)
    f.write("\n")

def counts_line(c):
    return " · ".join(f"{b} {c.get(b, 0)}" for b in ("critical", "high", "moderate", "low"))

md = []
md.append("# Dependency CVE scan\n")
md.append(f"- generated **{ts}** at commit `{commit}` (dev rig)")
md.append(f"- tools: dotnet `{dotnet_ver}` · npm `{npm_ver}`")
md.append(f"- gate: fail on **{threshold}** or above\n")
md.append("| ecosystem | surface | advisories | breakdown |")
md.append("|---|---|---|---|")
md.append(f"| NuGet (direct + transitive) | {nuget_projects} projects | {sum(nuget_counts.values())} | {counts_line(nuget_counts)} |")
md.append(f"| npm | {npm_total} packages | {sum(npm_counts.values())} | {counts_line(npm_counts)} |")
md.append("")
if rows:
    md.append("| ecosystem | package | severity | version | scope | fixed in | advisory |")
    md.append("|---|---|---|---|---|---|---|")
    for r in sorted(rows, key=lambda r: -ORDER.get(r["severity"], 0)):
        md.append(f"| {r['ecosystem']} | `{r['package']}` | **{r['severity']}** | {r['version']} | "
                  f"{r['scope']} | {r['fixed'] or '—'} | {r['url'] or '—'} |")
    md.append("")
else:
    md.append("No advisories at any severity in either ecosystem.\n")
md.append(f"**Verdict: {verdict}** (gate: {threshold}{' — report only' if no_gate == '1' else ''})")
with open(os.path.join(out_dir, "report.md"), "w") as f:
    f.write("\n".join(md) + "\n")

print(f"  NuGet   projects {nuget_projects:>3}  advisories {sum(nuget_counts.values()):>3}  "
      f"({counts_line(nuget_counts)})")
print(f"  npm     packages {npm_total:>3}  advisories {sum(npm_counts.values()):>3}  "
      f"({counts_line(npm_counts)})")
print(f"  verdict {verdict} (gate: {threshold})")
print(f"  report  {os.path.join(out_dir, 'report.md')}")
print(f"  json    {os.path.join(out_dir, 'report.json')}")

if breach and no_gate != "1":
    sys.exit(2)
sys.exit(0)
PY

if (( RC == 0 )); then
  say "DEPENDENCY SCAN PASS"
elif (( RC == 2 )); then
  say "DEPENDENCY SCAN FAIL — advisory at or above '$THRESHOLD' (see report.md above)"
else
  say "DEPENDENCY SCAN UNKNOWN — no report produced (exit $RC)"
fi
exit "$RC"
