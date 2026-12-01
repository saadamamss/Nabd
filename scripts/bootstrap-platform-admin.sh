#!/usr/bin/env bash
set -euo pipefail
# P5 spec 09b S6 — the first platform admin. Run ONCE, by the owner.
# The password is read silently, lives only in this process's environment, and is never
# written to a file, an argv or a log (NFR-08).
read -r -p "email: "  NABD_BOOTSTRAP_EMAIL
read -r -p "name:  "  NABD_BOOTSTRAP_NAME
read -r -s -p "password (min 8): " NABD_BOOTSTRAP_PASSWORD; echo
NABD_BOOTSTRAP_LOCALE="${NABD_BOOTSTRAP_LOCALE:-en}"
export NABD_BOOTSTRAP_EMAIL NABD_BOOTSTRAP_NAME NABD_BOOTSTRAP_PASSWORD NABD_BOOTSTRAP_LOCALE

# errexit is off for the one command whose status we must forward, so the password is
# unset on EVERY path (a failure must not leave it in the shell).
set +e
dotnet run --project src/Tools/Nabd.BootstrapPlatformAdmin
status=$?
set -e

unset NABD_BOOTSTRAP_PASSWORD
exit "$status"
