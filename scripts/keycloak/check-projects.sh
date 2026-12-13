#!/usr/bin/env bash
# Проверка этапа 19.8 (ADR 0039): несколько проектов на одной установке — реестр, файлы экземпляров, секреты, compose, отказы. Без Keycloak.
#   scripts/keycloak/check-projects.sh
# Вместе с Keycloak (создаёт и удаляет realm staff, check-shop, check-crm — только на стенде и одноразовом Keycloak, не на боевом):
#   CHECK_PROJECTS_KEYCLOAK=1 KC=http://localhost:8180 scripts/keycloak/check-projects.sh
set -uo pipefail
exec python3 "$(cd "$(dirname "$0")" && pwd)/check_projects.py"
