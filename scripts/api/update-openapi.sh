#!/usr/bin/env bash
# Обновить описание публичного API (docs/api/openapi.json) из кода сервиса (14.5). Запускать после правки эндпоинтов,
# контрактов или текстов описания (src/AuthService.Api/Configuration/ApiDescriptions.cs), изменённый файл закоммитить.
# Дополнительные аргументы идут в dotnet test (например, --configuration Release --no-build).
# Проверка, что файл актуален: scripts/ci/check-openapi.sh (она же в CI).
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
OPENAPI_UPDATE=1 dotnet test "$ROOT/tests/AuthService.IntegrationTests" \
  --filter "FullyQualifiedName~OpenApiDocumentTests.Committed_description_matches_code" "$@"
echo "Обновлено: docs/api/openapi.json — просмотрите изменения и закоммитьте файл."
