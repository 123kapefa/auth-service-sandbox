#!/usr/bin/env bash
# docker compose для всей установки (19.8, ADR 0039): основной compose.yaml и файлы всех проектов из projects/ — одной командой.
#   scripts/project/compose-all.sh up -d                 # запустить / обновить все экземпляры
#   scripts/project/compose-all.sh ps | logs auth-service-shop | config -q
# Обновление версии: AUTH_VERSION в .env установки → scripts/project/compose-all.sh pull && scripts/project/compose-all.sh up -d — обновляются Keycloak, миграторы
# и все экземпляры (мигратор базы каждого проекта и мигратор realm идут перед сервисами). Каталог установки — AUTH_DIR (по умолчанию deploy/ репозитория).
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
DIR="${AUTH_DIR:-$ROOT/deploy}"
ARGS=(--project-directory "$DIR" -f "$DIR/compose.yaml")
[ -f "$DIR/.env" ] && ARGS+=(--env-file "$DIR/.env")
# Прокси установки (Caddy перед сервисами), если он описан рядом: compose.proxy.yaml (20.10; раньше его нужно было указывать руками).
[ -f "$DIR/compose.proxy.yaml" ] && ARGS+=(-f "$DIR/compose.proxy.yaml")
if [ -d "$DIR/projects" ]; then
  for FILE in "$DIR"/projects/*/compose.yaml; do
    [ -f "$FILE" ] && ARGS+=(-f "$FILE")
  done
fi
exec docker compose "${ARGS[@]}" "$@"
