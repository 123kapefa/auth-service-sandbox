#!/usr/bin/env bash
# Проверка этапа 19.9 (ADR 0039): переход действующей установки на вход сотрудников — scripts/project/adopt-staff.py на копии установки (realm adopt-old и adopt-staff).
# Только на одноразовом Keycloak или стенде: создаёт и удаляет эти два realm. Нужен Keycloak с плагинами 19.9.
#   scripts/keycloak/check-adopt-staff.sh
set -uo pipefail
exec python3 "$(cd "$(dirname "$0")" && pwd)/check_adopt_staff.py"
