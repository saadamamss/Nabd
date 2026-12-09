#!/usr/bin/env bash
# scripts/launch-funnel.sh — the launch gate's two database signals. Owner's hand only.
#
#   bash scripts/launch-funnel.sh <demo-tenant-uuid>
#
# The SQL is scripts/launch-funnel.sql, run as the DB OWNER (`nabd`): through RLS the app
# role would see one tenant and the funnel would look confident about it. The demo uuid is
# passed as a session setting (PGOPTIONS), because the suite runs the SQL byte for byte and
# a psql-only `-v` would force it to rewrite the shipped text (F1).
#
# Read-only: the file contains four SELECTs and no write. Intent and paying are not here —
# they come from the local outreach log (docs/launch/outreach-log.md).
#
# NABD_PG_CONTAINER / NABD_PG_DB override the target, like scripts/erase-tenant.sh.
set -euo pipefail

cd "$(dirname "$0")"

DEMO=${1:-}

if [[ -z $DEMO ]]; then
    echo "usage: bash scripts/launch-funnel.sh <demo-tenant-uuid>" >&2
    exit 2
fi

if [[ ! $DEMO =~ ^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$ ]]; then
    echo "not a uuid: $DEMO" >&2
    exit 2
fi

CONTAINER=${NABD_PG_CONTAINER:-nabd-postgres}
DB=${NABD_PG_DB:-nabd}

echo "launch-funnel demo=$DEMO on $CONTAINER/$DB"

cat launch-funnel.sql | docker exec -i \
    -e PGOPTIONS="-c nabd.demo_tenant=$DEMO" \
    "$CONTAINER" psql -U nabd -d "$DB" -v ON_ERROR_STOP=1 -f -
