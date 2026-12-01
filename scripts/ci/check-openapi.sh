#!/usr/bin/env bash
# Описание API в репозитории (docs/api/openapi.json) совпадает с тем, что сервис генерирует из своего кода (14.5).
# Сервис собирается в памяти (тест OpenApiDocumentTests, без Docker и Keycloak), описание пишется во временный файл и
# сравнивается с закоммиченным. Расхождение — ошибка с diff и командой обновления.
# Дополнительные аргументы идут в dotnet test; в CI после сборки: scripts/ci/check-openapi.sh --configuration Release --no-build
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
COMMITTED="$ROOT/docs/api/openapi.json"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
GENERATED="$WORK/openapi.json"

OPENAPI_OUTPUT="$GENERATED" dotnet test "$ROOT/tests/AuthService.IntegrationTests" \
  --filter "FullyQualifiedName~OpenApiDocumentTests.Committed_description_matches_code" "$@"

if [ ! -s "$GENERATED" ]; then
  echo "Не удалось сгенерировать описание API (тест не записал файл)." >&2
  exit 1
fi
if ! diff -u "$COMMITTED" "$GENERATED" > "$WORK/changes.diff"; then
  head -n 80 "$WORK/changes.diff" >&2
  echo "Описание API (docs/api/openapi.json) разошлось с кодом сервиса. Обновите: scripts/api/update-openapi.sh — и закоммитьте файл." >&2
  exit 1
fi
echo "Описание API актуально: docs/api/openapi.json."
