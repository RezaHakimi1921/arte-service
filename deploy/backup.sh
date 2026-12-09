#!/usr/bin/env sh
# Daily Postgres dump + uploads volume archive, kept 14 days.
# Install with: crontab -e  →  15 3 * * * /home/cluadai/arte-service/deploy/backup.sh
#
# What is covered
# - DB: backups/arte-YYYYMMDD-HHMM.dump  (pg_dump -Fc)
# - Files: backups/uploads-YYYYMMDD-HHMM.tgz from Docker volume arte-service_uploads
#   That volume is mounted at /app/uploads on the API container (compose service `api`).
#   Storage:Root defaults to ContentRoot/uploads → /app/uploads, so sms-charges live at
#   /app/uploads/sms-charges/... and are included in the same tarball (alongside case photos).
#
# Restore (examples; do not overwrite a live backup file — pick a new extract dir or stop api first)
# - DB:  docker compose exec -T db pg_restore -U arte -d arte --clean --if-exists < backups/arte-….dump
# - Files: mkdir -p /tmp/uploads-restore && tar xzf backups/uploads-….tgz -C /tmp/uploads-restore
#          then copy sms-charges/ (and the rest) back into the uploads volume, e.g.
#          docker run --rm \
#            -v arte-service_uploads:/u \
#            -v /tmp/uploads-restore:/src \
#            alpine sh -c 'cp -a /src/. /u/'
#   Receipts path after restore: /app/uploads/sms-charges/<tenantN>/<id>.<ext>
#
# Assumptions not verified from this script alone: compose project name still yields volume
# arte-service_uploads; Storage:Root is not overridden away from /app/uploads on the server.
set -eu
cd "$(dirname "$0")"
mkdir -p backups
umask 077
docker compose exec -T db pg_dump -U arte -d arte -Fc > "backups/arte-$(date +%Y%m%d-%H%M).dump"
# Read-only mount of the live uploads volume; never deletes or rewrites prior .tgz/.dump files here
# except the age-based cleanup below on this backups/ directory only.
docker run --rm -v arte-service_uploads:/u:ro -v "$(pwd)/backups":/b alpine \
  tar czf "/b/uploads-$(date +%Y%m%d-%H%M).tgz" -C /u .
find backups -name 'arte-*.dump' -mtime +14 -delete
find backups -name 'uploads-*.tgz' -mtime +14 -delete
