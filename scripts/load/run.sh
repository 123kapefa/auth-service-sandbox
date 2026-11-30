#!/usr/bin/env bash
# Один сценарий нагрузки (k6 в контейнере): scripts/load/run.sh <login|refresh|revocation|services> [RATE] [DURATION]
#   RATE      — запросов (входов, обновлений…) в секунду, по умолчанию 5; DURATION — как у k6 (20s, 2m), по умолчанию 20s
# Стенд — тот, что по адресам API и KC (по умолчанию песочница Compose: localhost:8080 и :8180; кластер kind — те же порты).
# Переменные: OUT — каталог итогов (summary-<сценарий>.json), THRESHOLDS=1 — пороги k6 (проверка-дымок), MAX_VUS, USERS, K6_IMAGE.
# k6 из контейнера ходит к стенду через host.docker.internal; адреса из редиректов (localhost) подменяются на него (common.js).
# Сценарий services выдаёт временный ключ сервиса (нужно разрешение на регистрацию: scripts/keycloak/registration-token.sh --write-env).
set -uo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
SCENARIO=${1:?сценарий: login, refresh, revocation или services}
RATE=${2:-5}
DURATION=${3:-20s}
OUT=${OUT:-$(mktemp -d)}
K6_IMAGE=${K6_IMAGE:-grafana/k6:1.4.2}
HOST=${LOAD_HOST:-host.docker.internal}
API_PORT=${API_PORT:-8080}
KC_PORT=${KEYCLOAK_PORT:-8180}
mkdir -p "$OUT"
# Пользователи нагрузки (покупатели 79980000001…): создаются при первом запуске, повторно — безопасно.
USERS_COUNT=${USERS_COUNT:-300}
# Один раз на серию: bench.sh создаёт людей сам и ставит LOAD_SKIP_SEED=1 (создание — сотни вызовов админки, они не должны попадать в замер).
if [ -z "${LOAD_SKIP_SEED:-}" ]; then
  python3 "$ROOT/scripts/load/seed-users.py" "$USERS_COUNT" > /dev/null || { echo "Пользователи для нагрузки не созданы"; exit 1; }
fi
chmod 777 "$OUT" # k6 в контейнере пишет итоги от другого пользователя

env_args=(-e "SCENARIO=$SCENARIO" -e "RATE=$RATE" -e "DURATION=$DURATION" -e "OUT=/out"
  -e "API=http://$HOST:$API_PORT" -e "KC=http://$HOST:$KC_PORT"
  -e "PUBLIC_API=${PUBLIC_API:-http://localhost:$API_PORT}" -e "PUBLIC_KC=${PUBLIC_KC:-http://localhost:$KC_PORT}"
  -e "THRESHOLDS=${THRESHOLDS:-0}" -e "MAX_VUS=${MAX_VUS:-300}" -e "USERS_COUNT=$USERS_COUNT")
[ -z "${USERS:-}" ] || env_args+=(-e "USERS=$USERS")

if [ "$SCENARIO" = services ]; then
  # Ключ сервиса — на время прогона; удаляется в конце. Вход админа — через стенд, затем API админки.
  # shellcheck source=../keycloak/lib.sh
  source "$ROOT/scripts/keycloak/lib.sh"
  JAR="$WORK/admin"; : > "$JAR"
  CODE=load-test
  # Ключ удаляется при любом выходе, в том числе при сбое выдачи; trap — вместе с очисткой каталога lib.sh.
  trap 'curl -s -o /dev/null -b "$JAR" -X DELETE "$API/auth/admin/services/$CODE"; rm -rf "$WORK"' EXIT
  [ "$(login "$JAR" /me/ 1234567890)" = /me/ ] || { echo "Админ не вошёл"; exit 1; }
  curl -s -o /dev/null -b "$JAR" -X DELETE "$API/auth/admin/services/$CODE"
  R=$(curl -s -b "$JAR" -H 'Content-Type: application/json' \
    -d "{\"code\":\"$CODE\",\"name\":\"Нагрузочный прогон\",\"permissions\":[\"service.users.read\",\"service.access.check\"]}" "$API/auth/admin/services")
  SECRET=$(echo "$R" | python3 -c 'import json,sys; print(json.load(sys.stdin)["result"]["clientSecret"])') || { echo "Ключ не выдан: $R"; exit 1; }
  USER_ID=$(curl -s -b "$JAR" "$API/auth/admin/users?search=79990000001" | python3 -c 'import json,sys; d=json.load(sys.stdin)["result"]; print((d["items"] if isinstance(d, dict) else d)[0]["id"])') \
    || { echo "Пользователь для проверки не найден"; exit 1; }
  env_args+=(-e "CLIENT_ID=service-$CODE" -e "CLIENT_SECRET=$SECRET" -e "USER_ID=$USER_ID")
fi

docker run --rm --add-host host.docker.internal:host-gateway \
  -v "$ROOT/scripts/load/k6:/scripts:ro" -v "$OUT:/out" "${env_args[@]}" \
  "$K6_IMAGE" run --quiet --no-usage-report /scripts/scenarios.js
STATUS=$?
echo "Итоги: $OUT/summary-$SCENARIO.json"
exit $STATUS
