#!/usr/bin/env sh
# Daily Postgres dump + uploads mirror + incremental archive (doc 58 / PR1).
# Install with: crontab -e  →  15 3 * * * /home/cluadai/arte-service/deploy/backup.sh
#
# Modes
#   (default)     DB dump, mirror sync, uploads-inc-YYYYMMDD.tar, usage dumps, 14-day cleanup,
#                 then update last-success (only on full success).
#   uploads-full  One-shot uploads-full-YYYYMMDD-HHMM.tar of the whole volume (excludes incoming/).
#                 Does not touch last-success. Encrypts like other daily files when AGE_PUBLIC_KEY is set.
#
# Layout
# - Prefer /var/backups/arte (mode 700, outside the git checkout) when writable; else deploy/backups/.
#   The download API only sees the folder mounted into the api container
#   (docker-compose: BACKUP_DIR → /var/backups/arte, read-only). If those paths differ, downloads miss files.
# - Daily DB: arte-YYYYMMDD-HHMM.dump (pg_dump -Fc). usage.events* data is left out.
# - Mirror: BACKUP_ROOT/mirror/ via rsync -a (no --delete) inside a container; excludes incoming/.
#   Mirror is plaintext and mode 700 — not listed or served by the download API.
# - Daily files: uploads-inc-YYYYMMDD.tar (no gzip) of files newer than last-success; kept 14 days.
# - Manual: uploads-full-*.tar (no auto-delete). Encrypted twins (*.age) follow the same rules as plaintext.
# - Raw usage: usage-YYYYMM.dump — names starting with usage- are NOT deleted by find.
# - last-success: UTC start time of the last fully successful daily run (ISO-8601). Used for incremental
#   and by the API freshness job (stale after 36h → SMS to SignupAlert recipients).
# - Optional AGE_PUBLIC_KEY (env or deploy/.env): encrypt finished daily/full files with age (public key
#   only; private key stays with the owner). Mirror is never encrypted. age missing → plaintext + note.
#
# Host has no sudo. Volume copy runs in a throwaway container with the uploads volume mounted :ro.
#
# Restore (examples; do not overwrite a live backup — pick a new extract dir or stop api first)
# - Decrypt when needed: age -d -i key.txt -o out.dump arte-….dump.age
# - DB:  docker compose exec -T db pg_restore -U arte -d arte --clean --if-exists < arte-….dump
# - Files from incremental/full:
#     mkdir -p /tmp/uploads-restore && tar xf uploads-inc-….tar -C /tmp/uploads-restore
#     docker run --rm \
#       -v arte-service_uploads:/u \
#       -v /tmp/uploads-restore:/src:ro \
#       alpine sh -c 'cp -a /src/. /u/'
# - Files from mirror (same host, if volume is gone):
#     docker run --rm \
#       -v arte-service_uploads:/u \
#       -v /var/backups/arte/mirror:/src:ro \
#       alpine sh -c 'cp -a /src/. /u/'
# - Usage month: pg_restore -t usage.events_YYYY_MM into a DB that already has the parent table.
#
# Self-test (no live volume): BACKUP_ROOT=/tmp/arte-b UPLOADS_DIR=/tmp/arte-u ./backup.sh
#   Two runs: second run's uploads-inc should only contain files newer than the first run's start.
#
# Assumptions: compose project name still yields volume arte-service_uploads;
# Storage:Root is not overridden away from /app/uploads on the server.
set -eu
cd "$(dirname "$0")"

MODE=${1:-daily}
UPLOADS_VOLUME=${UPLOADS_VOLUME:-arte-service_uploads}
ALPINE_IMAGE=${ALPINE_IMAGE:-alpine:3.20}

if [ -f .env ]; then
  # Only the public age recipient. Do not source the whole file (it holds other secrets).
  _age=$(grep -E '^AGE_PUBLIC_KEY=' .env | head -n 1 | cut -d= -f2- | tr -d '\r' || true)
  if [ -n "${_age}" ]; then
    AGE_PUBLIC_KEY=${AGE_PUBLIC_KEY:-$_age}
  fi
  unset _age
fi

if [ -n "${BACKUP_ROOT:-}" ]; then
  mkdir -p "$BACKUP_ROOT"
elif mkdir -p /var/backups/arte 2>/dev/null && [ -w /var/backups/arte ]; then
  BACKUP_ROOT=/var/backups/arte
else
  BACKUP_ROOT="$(pwd)/backups"
  mkdir -p "$BACKUP_ROOT"
  echo "note: /var/backups/arte is not writable; writing to ${BACKUP_ROOT}." >&2
  echo "note: point BACKUP_DIR at this folder and mount it read-only on the api service, or downloads will miss these files." >&2
fi
# Daily files and dumps must be readable by the api container (uid often 1654).
# Mirror stays 700 so it is not world-readable and is outside the download API surface.
chmod 755 "$BACKUP_ROOT" 2>/dev/null || true
umask 077

MARKER="$BACKUP_ROOT/last-success"
MARKER_STAMP="$BACKUP_ROOT/last-success.stamp"
MIRROR_DIR="$BACKUP_ROOT/mirror"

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

# Copy/sync from uploads into dest inside a container (host has no sudo; volume is :ro).
# UPLOADS_DIR set → local directory (self-test); otherwise Docker volume.
run_in_uploads() {
  script=$1
  out_bind=$2
  if [ -n "${UPLOADS_DIR:-}" ]; then
    docker run --rm \
      -v "$UPLOADS_DIR":/u:ro \
      -v "$out_bind":/b \
      "$ALPINE_IMAGE" sh -c "$script"
  else
    docker run --rm \
      -v "${UPLOADS_VOLUME}:/u:ro" \
      -v "$out_bind":/b \
      "$ALPINE_IMAGE" sh -c "$script"
  fi
}

sync_mirror() {
  mkdir -p "$MIRROR_DIR"
  chmod 700 "$MIRROR_DIR" 2>/dev/null || true
  # rsync is not in the base alpine image; install for this throwaway container only.
  run_in_uploads \
    'set -eu
     apk add --no-cache rsync >/dev/null
     rsync -a --exclude incoming/ --exclude incoming /u/ /b/' \
    "$MIRROR_DIR"
  chmod 700 "$MIRROR_DIR" 2>/dev/null || true
}

# Uncompressed tar of files newer than last-success.stamp (or all files on first run).
# Excludes incoming/. Writes uploads-inc-YYYYMMDD.tar.tmp under BACKUP_ROOT.
make_incremental() {
  day=$1
  tmp="$BACKUP_ROOT/uploads-inc-${day}.tar.tmp"
  rm -f "$tmp" "$BACKUP_ROOT/inc-list.txt"
  if [ -f "$MARKER" ]; then
    # Host (GNU) sets stamp mtime from the ISO time in the marker; container find -newer uses it.
    touch -d "$(cat "$MARKER")" "$MARKER_STAMP"
  else
    rm -f "$MARKER_STAMP"
  fi
  run_in_uploads \
    'set -eu
     cd /u
     list=/b/inc-list.txt
     if [ -f /b/last-success.stamp ]; then
       find . -type f ! -path "./incoming/*" ! -path "./incoming" -newer /b/last-success.stamp -print > "$list" || true
     else
       find . -type f ! -path "./incoming/*" ! -path "./incoming" -print > "$list" || true
     fi
     if [ ! -s "$list" ]; then
       tar -cf /b/uploads-inc-'"${day}"'.tar.tmp -T /dev/null
     else
       tar -cf /b/uploads-inc-'"${day}"'.tar.tmp -T "$list"
     fi
     rm -f "$list"' \
    "$BACKUP_ROOT"
  mv "$tmp" "$BACKUP_ROOT/uploads-inc-${day}.tar"
  encrypt_file "$BACKUP_ROOT/uploads-inc-${day}.tar"
}

make_full() {
  stamp=$1
  tmp="$BACKUP_ROOT/uploads-full-${stamp}.tar.tmp"
  rm -f "$tmp"
  run_in_uploads \
    'set -eu
     tar -cf /b/uploads-full-'"${stamp}"'.tar.tmp \
       --exclude=./incoming --exclude=./incoming/* \
       -C /u .' \
    "$BACKUP_ROOT"
  mv "$tmp" "$BACKUP_ROOT/uploads-full-${stamp}.tar"
  encrypt_file "$BACKUP_ROOT/uploads-full-${stamp}.tar"
}

mark_success() {
  started=$1
  printf '%s\n' "$started" > "$MARKER.tmp"
  mv "$MARKER.tmp" "$MARKER"
  # Keep stamp for operators; next run recreates it from the marker text.
  touch -d "$started" "$MARKER_STAMP" 2>/dev/null || true
}

chmod_downloadable() {
  # Doc 57 B2: reopen finished downloadable files for the api user. Never chmod -R mirror.
  chmod a+r "$BACKUP_ROOT"/arte-*.dump "$BACKUP_ROOT"/arte-*.dump.age \
    "$BACKUP_ROOT"/uploads-inc-*.tar "$BACKUP_ROOT"/uploads-inc-*.tar.age \
    "$BACKUP_ROOT"/uploads-full-*.tar "$BACKUP_ROOT"/uploads-full-*.tar.age \
    "$BACKUP_ROOT"/uploads-*.tgz "$BACKUP_ROOT"/uploads-*.tgz.age \
    "$BACKUP_ROOT"/usage-*.dump "$BACKUP_ROOT"/usage-*.dump.age \
    "$MARKER" 2>/dev/null || true
  # last-success must stay readable so the freshness job (api container) can parse it.
  if [ -f "$MARKER" ]; then chmod a+r "$MARKER" 2>/dev/null || true; fi
}

cleanup_daily() {
  # Daily dumps and incrementals only. usage-*, mirror/, uploads-full-* stay.
  find "$BACKUP_ROOT" -maxdepth 1 -name 'arte-*.dump' -mtime +14 -delete
  find "$BACKUP_ROOT" -maxdepth 1 -name 'arte-*.dump.age' -mtime +14 -delete
  find "$BACKUP_ROOT" -maxdepth 1 -name 'uploads-inc-*.tar' -mtime +14 -delete
  find "$BACKUP_ROOT" -maxdepth 1 -name 'uploads-inc-*.tar.age' -mtime +14 -delete
  # Legacy full daily gzip archives (pre doc 58).
  find "$BACKUP_ROOT" -maxdepth 1 -name 'uploads-*.tgz' -mtime +14 -delete
  find "$BACKUP_ROOT" -maxdepth 1 -name 'uploads-*.tgz.age' -mtime +14 -delete
  find "$BACKUP_ROOT" -maxdepth 1 -name '*.tmp' -mtime +1 -delete
}

case "$MODE" in
  uploads-full)
    stamp=$(date +%Y%m%d-%H%M)
    make_full "$stamp"
    chmod_downloadable
    echo "wrote uploads-full-${stamp}.tar (or .age) under ${BACKUP_ROOT}"
    exit 0
    ;;
  daily|"")
    ;;
  *)
    echo "usage: $0 [daily|uploads-full]" >&2
    exit 2
    ;;
esac

# --- daily run ---
# Capture start time first; only written to last-success after every step succeeds.
RUN_STARTED=$(date -u +%Y-%m-%dT%H:%M:%SZ)
day=$(date +%Y%m%d)
stamp=$(date +%Y%m%d-%H%M)

if [ -z "${UPLOADS_DIR:-}" ]; then
  db_tmp="$BACKUP_ROOT/arte-$stamp.dump.tmp"
  docker compose exec -T db pg_dump -U arte -d arte -Fc --exclude-table-data='usage.events*' > "$db_tmp"
  mv "$db_tmp" "$BACKUP_ROOT/arte-$stamp.dump"
  encrypt_file "$BACKUP_ROOT/arte-$stamp.dump"
fi

sync_mirror
make_incremental "$day"

if [ -z "${UPLOADS_DIR:-}" ]; then
  # Current UTC month is refreshed; the previous six closed months are dumped once.
  y=$(date -u +%Y)
  # dash rejects 10# for base-10; strip a leading zero instead (doc 57 B1).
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
fi

cleanup_daily
mark_success "$RUN_STARTED"
chmod_downloadable
echo "backup ok started=${RUN_STARTED} root=${BACKUP_ROOT}"
