#!/usr/bin/env sh
# Generates deploy/.env with fresh random secrets. Run once on the server; never commit .env.
set -eu
cd "$(dirname "$0")"
if [ -f .env ]; then echo ".env already exists; refusing to overwrite." >&2; exit 1; fi
umask 077
cat > .env <<ENV
POSTGRES_PASSWORD=$(openssl rand -hex 32)
JWT_KEY=$(openssl rand -base64 48 | tr -d '\n')
OTP_PEPPER=$(openssl rand -hex 32)
SIGNUP_INVITE_CODE=$(openssl rand -hex 8)
SMS_PROVIDER=fake
SMS_ALLOW_FAKE=true
SMS_FAKE_MOBILE_1=${1:-}
SMS_FAKE_MOBILE_2=
# Faraz SMS / Iran Payamak: set SMS_PROVIDER=iranpayamak and fill the keys below once patterns are approved.
OTP_DIGITS=5
IRANPAYAMAK_API_KEY=
IRANPAYAMAK_LINE=
IRANPAYAMAK_OTP_PATTERN=
IRANPAYAMAK_OTP_PARAM=code
# SmartX SMS (docs/15). OTP always stays on SMS_PROVIDER (iranpayamak).
# Switch: SMARTX_ALL=true → every other message to SmartX; false → Faraz free-text. Or list keys in SMARTX_KEYS (not both; never auth.otp).
SMARTX_ALL=true
SMARTX_KEYS=
SMARTX_BASE_URL=https://api.smartx.ir
SMARTX_CLIENT_ID=
SMARTX_CLIENT_SECRET=
SMARTX_TENANT_ID=
SMARTX_SENDER_NUMBER=
SMARTX_REQUIRE_APPROVED=false
SMS_LINK_BASE=service.artepersia.com
# Bugsink error tracking: log in as admin@artepersia.com with the password after "admin@artepersia.com:".
BUGSINK_SECRET_KEY=$(openssl rand -hex 40)
BUGSINK_ADMIN=admin@artepersia.com:$(openssl rand -hex 12)
# Filled after creating the project in Bugsink (see CLAUDE.md, Server notes).
SENTRY_DSN=
# ArteGroups monitoring API (docs/52–53). Value is not printed.
MONITORING_TOKEN=$(openssl rand -hex 32)
MONITORING_ENVIRONMENT=production
MONITORING_ALLOWED_IPS=
MONITORING_RATE_LIMIT_PER_MINUTE=60
# Backup download API (docs/55). Empty token disables the routes. Not printed.
BACKUP_TOKEN=$(openssl rand -hex 32)
BACKUP_DIR=/var/backups/arte
BACKUP_RATE_LIMIT_PER_MINUTE=30
# Optional age recipient (public key only on the server). Generate once on your PC:
#   age-keygen -o arte-backup-age.key
# Put the public line (age1…) here. Keep the private key offline (password manager / USB), never on the server.
AGE_PUBLIC_KEY=
ENV
echo "Wrote $(pwd)/.env (mode 600)."
echo "Signup invite code: $(grep SIGNUP_INVITE_CODE .env | cut -d= -f2)"
echo "MONITORING_TOKEN was generated (not shown). Copy it into ArteGroups deploy/.env when wiring the panel."
echo "BACKUP_TOKEN was generated (not shown). ArteGroups will use it later to download backups."
