#!/usr/bin/env bash
# Проверка этапа 19.3 (ADR 0039): команда главных админов scripts/project/main-admin.py на временном realm staff-ma, собранном теми же скриптами, что и в бою.
# Нужен Keycloak стенда (docker compose up -d keycloak). KC — адрес Keycloak (по умолчанию :8180).
#   scripts/keycloak/check-main-admin.sh
set -uo pipefail
exec python3 "$(cd "$(dirname "$0")" && pwd)/check_main_admin.py"
