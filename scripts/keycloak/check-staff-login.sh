#!/usr/bin/env bash
# Проверка этапа 19.2 (ADR 0039): вход сотрудников — realm staff как внешний вход проекта. Два временных realm (staff-check и staff-check-shop) теми же скриптами, что и в бою:
# обязательные настройки связи (passMaxAge, FORCE, back-channel logout), вход с фактором (mfa_at), главный админ → роль admin, «войти заново», блокировка (сессия проекта умирает сразу),
# отказ поддельному logout_token. Нужен Keycloak с плагинами 19.2 (docker compose up -d --build keycloak).
#   scripts/keycloak/check-staff-login.sh
# KC — адрес Keycloak для браузера (по умолчанию стенд, :8180), KC_INTERNAL — он же изнутри Keycloak (по умолчанию = KC).
set -uo pipefail
exec python3 "$(cd "$(dirname "$0")" && pwd)/check_staff_login.py"
