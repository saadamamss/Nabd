#!/usr/bin/env bash
# scripts/erase-tenant.sh — erase ONE tenant from the dev rig. Owner's hand only.
#
#   bash scripts/erase-tenant.sh <tenant-uuid>            # dry run: counts only
#   bash scripts/erase-tenant.sh <tenant-uuid> execute    # deletes, atomically
#
# The SQL is scripts/erase-tenant.sql, run as the DB OWNER (`nabd`): RLS would hide
# these rows from the app role and the deletes would report success while touching
# nothing. One transaction (`-1`), the whole file or none of it.
#
# NABD_PG_CONTAINER / NABD_PG_DB override the target, like scripts/db-roles.sh.
set -euo pipefail

cd "$(dirname "$0")"

TENANT=${1:-}
MODE=${2:-dry-run}

if [[ -z $TENANT ]]; then
    echo "usage: bash scripts/erase-tenant.sh <tenant-uuid> [dry-run|execute]" >&2
    exit 2
fi

if [[ ! $TENANT =~ ^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$ ]]; then
    echo "not a uuid: $TENANT" >&2
    exit 2
fi

if [[ $MODE != dry-run && $MODE != execute ]]; then
    echo "mode must be dry-run or execute, not: $MODE" >&2
    exit 2
fi

CONTAINER=${NABD_PG_CONTAINER:-nabd-postgres}
DB=${NABD_PG_DB:-nabd}

echo "erase-tenant $TENANT mode=$MODE on $CONTAINER/$DB"

cat erase-tenant.sql | docker exec -i \
    -e PGOPTIONS="-c nabd.tenant=$TENANT -c nabd.mode=$MODE" \
    "$CONTAINER" psql -U nabd -d "$DB" -1 -v ON_ERROR_STOP=1 -f -
