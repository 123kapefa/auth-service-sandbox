#!/usr/bin/env bash
# Проверка этапа 13.6 (docs/load-testing.md): сценарии нагрузки k6 работают против стенда — вход, refresh, проверка токена, API сервисов.
# Это дымок, а не замер (20 человек и сессий: подготовка быстрая даже на медленном раннере): по 5 запросов в секунду по 8 секунд на сценарий, пороги k6 (ни одной ошибки HTTP, проверки проходят, p95 до 3 с) и
# что итоги записались. Предел стенда ищет scripts/load/bench.sh.
# Нужны: стенд, Docker (k6 запускается контейнером grafana/k6), для сценария services — разрешение на регистрацию ключей
# (scripts/keycloak/registration-token.sh --write-env).
# Запуск: scripts/keycloak/check-load.sh
set -uo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
# shellcheck source=lib.sh
source "$(dirname "$0")/lib.sh"

require_service
OUT="$WORK/out"; mkdir -p "$OUT"

for scenario in login refresh revocation services; do
  echo "$scenario"
  if OUT="$OUT" THRESHOLDS=1 USERS_COUNT=20 MAX_VUS=20 "$ROOT/scripts/load/run.sh" "$scenario" 5 8s > "$WORK/$scenario.log" 2>&1; then
    ok "k6 $scenario: пороги выдержаны ($(grep -E "^$scenario:" "$WORK/$scenario.log" | head -1))"
  else
    bad "k6 $scenario: пороги не выдержаны"; sed 's/^/    /' "$WORK/$scenario.log" | tail -12
  fi
  check "$scenario: итоги записаны и ни одной пропущенной итерации" \
    "$(python3 -c 'import json,sys; s=json.load(open(sys.argv[1])); print(s["scenario"], s["dropped"], s["iterations"] > 0)' "$OUT/summary-$scenario.json" 2>/dev/null)" "$scenario 0 True"
done

summary
