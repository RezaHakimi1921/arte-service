#!/usr/bin/env sh
# Daily Postgres dump + uploads volume archive.
# Install with: crontab -e  →  15 3 * * * /home/cluadai/arte-service/deploy/backup.sh
#
# Layout (doc 55)
# - Prefer /var/backups/arte (mode 700, outside the git checkout) when that directory is writable.
#   Otherwise keep writing to deploy/backups/ and print a note. The download API only sees the folder
#   mounted into the api container (docker-compose: BACKUP_DIR → /var/backups/arte, read-only).
#   If those two paths differ, downloads will not see these files.
# - Daily DB: arte-YYYYMMDD-HHMM.dump  (pg_dump -Fc). usage.events* data is left out so the file stays small.
# - Daily files: uploads-YYYYMMDD-HHMM.tgz from Docker volume arte-service_uploads.
#   Those two are deleted after 14 days (find -delete). Encrypted twins (*.age) follow the same rule.
# - Raw usage: usage-YYYYMM.dump for the current UTC month (rewritten every run) and for closed months
#   (written once). Names starting with usage- are NOT deleted by find.
# - Optional: if AGE_PUBLIC_KEY is set in the environment or deploy/.env, each finished file is encrypted
#   with age (public key only; the private key stays with the owner) and the plaintext is removed.
#   If age is not installed, the script leaves plaintext and says so. The key is never printed.
#
# The api container user must be able to read this directory (the image user is often uid 1654).
# Mode 700 owned by the deploy user is not readable inside the container. After the first run, either:
#   setfacl -m u:1654:rX /var/backups/arte && setfacl -R -m u:1654:r /var/backups/arte
# or, when AGE_PUBLIC_KEY is set and the files are ciphertext, chmod 755 the directory and 644 the files.
#
# Restore (examples; do not overwrite a live backup file — pick a new extract dir or stop api first)
# - DB:  docker compose exec -T db pg_restore -U arte -d arte --clean --if-exists < arte-….dump
# - Files: mkdir -p /tmp/uploads-restore && tar xzf uploads-….tgz -C /tmp/uploads-restore
#          then copy sms-charges/ (and the rest) back into the uploads volume, e.g.
#          docker run --rm \
#            -v arte-service_uploads:/u \
#            -v /tmp/uploads-restore:/src \
#            alpine sh -c 'cp -a /src/. /u/'
#   Receipts path after restore: /app/uploads/sms-charges/<tenantN>/<id>.<ext>
# - Usage month: pg_restore -t usage.events_YYYY_MM into a database that already has the parent table.
#   Decrypt first when the file ends in .age: age -d -i key.txt -o usage.dump usage.dump.age
#
# Assumptions not verified from this script alone: compose project name still yields volume
# arte-service_uploads; Storage:Root is not overridden away from /app/uploads on the server.
set -eu
cd "$(dirname "$0")"

if [ -f .env ]; then
  # Only the public age recipient. Do not source the whole file (it holds other secrets).
  _age=$(grep -E '^AGE_PUBLIC_KEY=' .env | head -n 1 | cut -d= -f2- | tr -d '\r' || true)
  if [ -n "${_age}" ]; then
    AGE_PUBLIC_KEY=${AGE_PUBLIC_KEY:-$_age}
  fi
  unset _age
fi

if mkdir -p /var/backups/arte 2>/dev/null && [ -w /var/backups/arte ]; then
  BACKUP_ROOT=/var/backups/arte
else
  BACKUP_ROOT="$(pwd)/backups"
  mkdir -p "$BACKUP_ROOT"
  echo "note: /var/backups/arte is not writable; writing to ${BACKUP_ROOT}." >&2
  echo "note: point BACKUP_DIR at this folder and mount it read-only on the api service, or downloads will miss these files." >&2
fi
chmod 700 "$BACKUP_ROOT" 2>/dev/null || true
umask 077

encrypt_file() {
  src=$1
  if [ -z "${AGE_PUBLIC_KEY:-}" ]; then
    return 0
  fi
  if ! command -v age >/dev/null 2>&1; then
    echo "note: AGE_PUBLIC_KEY is set but age is not installed; leaving the file unencrypted." >&2
    return 0
  fi
  age -r "$AGE_PUBLIC_KEY" -o "${src}.age" "$src"
  rm -f "$src"
}

dump_usage_month() {
  tag=$1
  part=$2
  open=$3
  final="$BACKUP_ROOT/usage-$tag.dump"
  if [ "$open" != "yes" ] && { [ -f "$final" ] || [ -f "${final}.age" ]; }; then
    return 0
  fi
  exists=$(docker compose exec -T db psql -U arte -d arte -tAc "SELECT to_regclass('usage.${part}')" || true)
  exists=$(printf '%s' "$exists" | tr -d '[:space:]')
  if [ -z "$exists" ]; then
    return 0
  fi
  tmp="$BACKUP_ROOT/usage-$tag.dump.tmp"
  docker compose exec -T db pg_dump -U arte -d arte -Fc -t "usage.${part}" > "$tmp"
  rm -f "$final" "${final}.age"
  mv "$tmp" "$final"
  encrypt_file "$final"
}

stamp=$(date +%Y%m%d-%H%M)
db_tmp="$BACKUP_ROOT/arte-$stamp.dump.tmp"
docker compose exec -T db pg_dump -U arte -d arte -Fc --exclude-table-data='usage.events*' > "$db_tmp"
mv "$db_tmp" "$BACKUP_ROOT/arte-$stamp.dump"
encrypt_file "$BACKUP_ROOT/arte-$stamp.dump"

# Read-only mount of the live uploads volume; never deletes or rewrites prior archives here
# except the age-based cleanup below.
uploads_tmp="$BACKUP_ROOT/uploads-$stamp.tgz.tmp"
docker run --rm -v arte-service_uploads:/u:ro -v "$BACKUP_ROOT":/b alpine \
  tar czf "/b/uploads-$stamp.tgz.tmp" -C /u .
mv "$uploads_tmp" "$BACKUP_ROOT/uploads-$stamp.tgz"
encrypt_file "$BACKUP_ROOT/uploads-$stamp.tgz"

# Current UTC month is refreshed; the previous six closed months are dumped once.
y=$(date -u +%Y)
# dash (Ubuntu's /bin/sh) rejects 10# for base-10; strip a leading zero instead (doc 57 B1).
m=$(date -u +%m)
m=${m#0}
i=0
while [ "$i" -le 6 ]; do
  tag=$(printf '%04d%02d' "$y" "$m")
  part=$(printf 'events_%04d_%02d' "$y" "$m")
  if [ "$i" -eq 0 ]; then open=yes; else open=no; fi
  dump_usage_month "$tag" "$part" "$open"
  m=$((m - 1))
  if [ "$m" -eq 0 ]; then
    m=12
    y=$((y - 1))
  fi
  i=$((i + 1))
done

# Daily dumps only. usage-* (open month and closed months) stay.
find "$BACKUP_ROOT" -name 'arte-*.dump' -mtime +14 -delete
find "$BACKUP_ROOT" -name 'arte-*.dump.age' -mtime +14 -delete
find "$BACKUP_ROOT" -name 'uploads-*.tgz' -mtime +14 -delete
find "$BACKUP_ROOT" -name 'uploads-*.tgz.age' -mtime +14 -delete

# Doc 57 B2: umask 077 + chmod 700 block the api container (uid 1654) from reading downloads.
# Re-open the folder and finished files so Backup__Token downloads work without sudo.
chmod 755 "$BACKUP_ROOT" 2>/dev/null || true
chmod a+r "$BACKUP_ROOT"/arte-*.dump "$BACKUP_ROOT"/arte-*.dump.age \
  "$BACKUP_ROOT"/uploads-*.tgz "$BACKUP_ROOT"/uploads-*.tgz.age \
  "$BACKUP_ROOT"/usage-*.dump "$BACKUP_ROOT"/usage-*.dump.age 2>/dev/null || true
find "$BACKUP_ROOT" -name '*.tmp' -mtime +1 -delete
