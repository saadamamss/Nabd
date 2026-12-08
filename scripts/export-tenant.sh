#!/usr/bin/env bash
# scripts/export-tenant.sh — export ONE tenant to CSV files. Owner's hand only.
#
#   bash scripts/export-tenant.sh <tenant-uuid>             # writes into ./exports/
#   bash scripts/export-tenant.sh <tenant-uuid> /path/dir   # writes into /path/dir
#
# The SQL is scripts/export-tenant.sql, run as the DB OWNER (`nabd`): through RLS the app role would
# see zero rows and every file would be an empty header — a silent lie. The database writes the files
# (server-side COPY), this wrapper creates a scratch directory for them, copies them out, and removes
# the scratch directory whatever happens.
#
# The files carry personal data (emails, names, device names, chat ids). Deliver them over a channel
# you trust and delete your copies once the tenant has them.
#
# NABD_PG_CONTAINER / NABD_PG_DB override the target, like scripts/erase-tenant.sh.
set -euo pipefail

TENANT=${1:-}
OUT=${2:-exports}

if [[ -z $TENANT ]]; then
    echo "usage: bash scripts/export-tenant.sh <tenant-uuid> [outdir]" >&2
    exit 2
fi

if [[ ! $TENANT =~ ^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$ ]]; then
    echo "not a uuid: $TENANT" >&2
    exit 2
fi

# resolve the output directory BEFORE changing directory, so a relative path means what the caller meant
case $OUT in
    /*) ;;
    *) OUT="$(pwd)/$OUT" ;;
esac

cd "$(dirname "$0")"

CONTAINER=${NABD_PG_CONTAINER:-nabd-postgres}
DB=${NABD_PG_DB:-nabd}
DIR=/tmp/nabd-export-$TENANT

# files are not transactional: whatever happens, the scratch directory goes
cleanup() { docker exec -u postgres "$CONTAINER" rm -rf "$DIR" >/dev/null 2>&1 || true; }
trap cleanup EXIT

mkdir -p "$OUT"
docker exec -u postgres "$CONTAINER" rm -rf "$DIR"
docker exec -u postgres "$CONTAINER" mkdir -p "$DIR"

echo "export-tenant $TENANT → $OUT"

cat export-tenant.sql | docker exec -i \
    -e PGOPTIONS="-c nabd.tenant=$TENANT -c nabd.export_dir=$DIR" \
    "$CONTAINER" psql -U nabd -d "$DB" -1 -q -v ON_ERROR_STOP=1 -f -

docker cp "$CONTAINER:$DIR/." "$OUT/"

echo
echo "in $OUT:"
find "$OUT" -maxdepth 1 -name "nabd-$TENANT-*" -printf '  %10s  %f\n' | sort -k2

echo
echo "These files contain personal data. Deliver them over a channel you trust, and delete"
echo "your copies once the tenant has them."
