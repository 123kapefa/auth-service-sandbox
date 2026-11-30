#!/usr/bin/env bash
# Проверка этапа 13.6: счётчики защиты от накрутки кодов в кластере из двух реплик Keycloak (docs/load-testing.md, «Счётчики кодов»).
# Лимиты и бюджет держат атомарные слоты в общем хранилище Keycloak (AtomicSlots, putIfAbsent): сколько бы запросов ни пришло разом
# на обе реплики, сверх лимита не уйдёт, и ни один не потеряется. Скрипт шлёт N одновременных запросов кода на один номер при лимите
# «L в час»; сверяется с метриками обеих реплик. Сначала по очереди (через обе реплики): ушло ровно L, остальным отказ — лимит общий. Потом всплеск из N
# запросов разом: метрики обеих реплик сходятся с тем, что увидели клиенты (лимит этот раздел не проверяет: запросы гасит пауза перед повтором).
# Нужен кластер из scripts/k8s/check-kind.sh (KEEP=1): сервис и Keycloak в двух репликах, NodePort 8080 и 8180; kubectl, контекст kind-auth-kind.
# Запуск: scripts/keycloak/check-code-cluster.sh   (CLUSTER, NS — если кластер назван иначе; N, LIMIT — число запросов и лимит)
set -uo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
CLUSTER="${CLUSTER:-auth-kind}"
NS="${NS:-auth-kind}"
RELEASE="${RELEASE:-auth}"
N=${N:-120}
LIMIT=${LIMIT:-10}
KCTX="kind-$CLUSTER"
k() { kubectl --context "$KCTX" -n "$NS" "$@"; }
export KEYCLOAK_EXEC="kubectl --context $KCTX -n $NS exec -i deploy/$RELEASE-keycloak --"
export KEYCLOAK_ADMIN=${KEYCLOAK_ADMIN:-admin} KEYCLOAK_ADMIN_PASSWORD=${KEYCLOAK_ADMIN_PASSWORD:-admin}

# shellcheck source=lib.sh
source "$(dirname "$0")/lib.sh"

KC="${KC:-http://localhost:${KEYCLOAK_PORT:-8180}}"
REALM_URL="$KC/admin/realms/sandbox"
KEYS="cooldowns target-per-hour target-per-day ip-per-hour range-per-hour range-digits captcha-after countries daily-budget sms-cost call-cost phone-channels budget-alert-percent zone"

require_service
read -ra PODS <<< "$(k get pods -l app.kubernetes.io/name=keycloak -o jsonpath='{.items[*].metadata.name}')"
check "Keycloak в двух репликах" "${#PODS[@]}" 2

[ -n "$(master_token)" ] || { echo "Нет токена админки Keycloak"; exit 1; }
limits() {
  # Токен админки живёт около минуты, а скрипт идёт дольше: берём свежий перед каждой записью (иначе cleanup молча получил бы 401 и оставил лимиты).
  TOKEN=$(master_token)
  LIMITS_CHANGED=1
  python3 - "$KEYS" "$@" > "$WORK/attrs.json" <<'PY'
import json, sys
attrs = {"platform.codes." + key: "" for key in sys.argv[1].split()}
for pair in sys.argv[2:]:
    key, value = pair.split("=", 1)
    attrs["platform.codes." + key] = value
print(json.dumps({"attributes": attrs}))
PY
  put_realm_attributes "$REALM_URL" "$TOKEN" "$WORK/attrs.json"
}
LIMITS_CHANGED=
trap '[ -z "$LIMITS_CHANGED" ] || limits > /dev/null; rm -rf "$WORK"' EXIT

# pod_metric <под> <метрика> — сумма значений метрики подом (порт управления 9000; в образе нет curl — через bash /dev/tcp)
pod_metric() {
  k exec "$1" -- bash -c 'exec 3<>/dev/tcp/127.0.0.1/9000 && printf "GET /metrics HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n" >&3 && cat <&3' 2> /dev/null |
    grep "^$2" | awk '{ s += $2 } END { printf "%d\n", s }'
}
total_metric() { local sum=0 pod; for pod in "${PODS[@]}"; do sum=$((sum + $(pod_metric "$pod" "$1"))); done; echo "$sum"; }

# classify <экран|сообщение Keycloak> — sent (код ушёл), refused (лимит), pause («Код уже отправлен») или other (сеть, 429, что-то ещё)
classify() {
  case "$1" in
    *"Слишком много запросов кода"*) echo refused ;;
    "Отправили код"*"|" | "Вам звонят"*"|") echo sent ;;
    *"|Код уже отправлен"*) echo pause ;;
    *) echo other ;;
  esac
}
new_phone() { echo "7995$(printf '%07d' $(( (RANDOM * 32768 + RANDOM) % 10000000 )))"; }
# per_pod <метрика> — «значение под1 значение под2»
per_pod() { local pod; for pod in "${PODS[@]}"; do printf '%s ' "$(pod_metric "$pod" "$1")"; done; }

echo "1. По очереди, через обе реплики: лимит $LIMIT в час на номер общий, а не по одному на реплику"
# Запросы идут на NodePort — kube-proxy раскидывает их по репликам. Если бы счётчик был у каждой реплики свой, лимит в $LIMIT пропускал бы
# до 2 × $LIMIT кодов. Пауза между отправками — 1 с (минимальная), чтобы упираться в лимит, а не в паузу.
check "настройки проекта приняты (лимит на номер $LIMIT в час, пауза 1 с)" "$(limits cooldowns=1 captcha-after=1000 target-per-hour=$LIMIT)" 204
PHONE=$(new_phone)
SENT_BEFORE=$(total_metric platform_code_sent)
REFUSED_BEFORE=$(total_metric platform_code_refused)
read -ra SENT_POD_BEFORE <<< "$(per_pod platform_code_sent) $(per_pod platform_code_refused)"
SENT=0; REFUSED=0; PAUSED=0; OTHER=0
for ((i = 1; i <= LIMIT + 5; i++)); do
  jar="$WORK/seq$i"; : > "$jar"
  curl() { command curl -H "$CSRF_HEADER" -H "X-Forwarded-For: 10.1.$((i / 250)).$((i % 250 + 1))" "$@"; }
  screen=$(code_start "$jar" "$PHONE")
  case "$(classify "$screen|$(feedback "$WORK/page.html")")" in sent) SENT=$((SENT + 1)) ;; refused) REFUSED=$((REFUSED + 1)) ;; pause) PAUSED=$((PAUSED + 1)) ;; *) OTHER=$((OTHER + 1)); echo "  ? $screen" ;; esac
  sleep 1.2
done
# Обёртка lib.sh (CSRF-заголовок) возвращается: переопределение внутри цикла её затёрло.
curl() { command curl -H "$CSRF_HEADER" "$@"; }
echo "    отправлено $SENT, отказ лимита $REFUSED, пауза $PAUSED, прочее $OTHER (запросов: $((LIMIT + 5)))"
check "других исходов нет (сеть, 429 сервиса)" "$OTHER" 0
check "ушло ровно $LIMIT кодов — столько, сколько разрешает лимит" "$SENT" "$LIMIT"
check "остальные 5 запросов — отказ лимита" "$REFUSED" 5
check "суммы метрик обеих реплик: platform_code_sent выросла на $LIMIT" "$(($(total_metric platform_code_sent) - SENT_BEFORE))" "$LIMIT"
check "суммы метрик обеих реплик: platform_code_refused выросла на 5" "$(($(total_metric platform_code_refused) - REFUSED_BEFORE))" 5
SERVED=0
read -ra NOW <<< "$(per_pod platform_code_sent) $(per_pod platform_code_refused)"
for idx in 0 1; do
  delta=$(( NOW[idx] - SENT_POD_BEFORE[idx] + NOW[idx + 2] - SENT_POD_BEFORE[idx + 2] ))
  echo "    ${PODS[$idx]}: обработал $delta запросов кода"
  [ "$delta" -gt 0 ] && SERVED=$((SERVED + 1))
done
check "запросы обработали обе реплики" "$SERVED" 2

echo "2. Всплеск: $N запросов разом на другой номер — метрики обеих реплик сходятся с исходами"
# Пауза «0» Keycloak округляет до 1 с, поэтому почти все запросы всплеска отклоняет пауза, а не лимит, и до лимита дело не доходит. Здесь проверяется
# не лимит (его проверяет раздел 1), а согласованность: метрики обеих реплик сходятся с тем, что увидели клиенты, — ни потерянных, ни лишних отправок.
check "настройки проекта приняты (паузы — минимальные)" "$(limits cooldowns=0 captcha-after=1000 target-per-hour=$LIMIT)" 204
PHONE=$(new_phone)
SENT_BEFORE=$(total_metric platform_code_sent)
REFUSED_BEFORE=$(total_metric platform_code_refused)
# Каждая задача сначала открывает свою форму входа, потом ждёт общего сигнала и отправляет «Войти по коду» — все разом.
for ((i = 1; i <= N; i++)); do
  (
    WORK="$WORK/job$i"; mkdir -p "$WORK"; jar="$WORK/jar"; : > "$jar"; h="$WORK/h"; page="$WORK/page.html"
    curl() { command curl -H "$CSRF_HEADER" -H "X-Forwarded-For: 10.2.$((i / 250)).$((i % 250 + 1))" "$@"; }
    curl -s -o /dev/null -D "$h" -b "$jar" -c "$jar" "$API/auth/login?return_to=/me/"
    curl -s -o "$page" -b "$jar" -c "$jar" "$(header "$h" location)"
    action=$(form_action "$page")
    touch "$WORK/../ready-$i"
    until [ -e "$WORK/../go" ]; do sleep 0.02; done
    curl -s -o "$page" -b "$jar" -c "$jar" --data-urlencode "username=$PHONE" --data-urlencode "codeLogin=" "$action"
    echo "$(code_screen "$page")|$(feedback "$page")" > "$WORK/../result-$i.txt"
  ) &
done
for _ in $(seq 1 300); do [ "$(ls "$WORK" | grep -c '^ready-')" -ge "$N" ] && break; sleep 0.1; done
touch "$WORK/go"
wait
SENT=0; REFUSED=0; PAUSED=0; OTHER=0
for ((i = 1; i <= N; i++)); do
  result=$(cat "$WORK/result-$i.txt" 2> /dev/null)
  case "$(classify "$result")" in
    sent) SENT=$((SENT + 1)) ;;
    refused) REFUSED=$((REFUSED + 1)) ;;
    pause) PAUSED=$((PAUSED + 1)) ;;
    *) OTHER=$((OTHER + 1)); [ "$OTHER" -le 3 ] && echo "  ? ${result:-пустой ответ}" ;;
  esac
done
echo "    отправлено $SENT, отказ лимита $REFUSED, пауза перед повтором $PAUSED, прочее $OTHER (из $N)"
# Под всплеском из 120 процессов curl запрос может оборваться (перегружен раннер): такой исход — не ошибка кэша. Но запрос, ответ которого потерян, мог
# быть обработан, поэтому метрики сверяются с допуском на число прочих.
sleep 2
check "отправок не больше лимита ($SENT из $LIMIT; большинство запросов отклонила пауза, а не лимит)" "$([ "$SENT" -ge 1 ] && [ "$SENT" -le "$LIMIT" ] && echo да || echo нет)" да
DELTA_SENT=$(($(total_metric platform_code_sent) - SENT_BEFORE))
DELTA_REFUSED=$(($(total_metric platform_code_refused) - REFUSED_BEFORE))
check "метрики обеих реплик: platform_code_sent выросла на $SENT (ни потерянных; лишних — не больше числа оборванных запросов)" \
  "$([ "$DELTA_SENT" -ge "$SENT" ] && [ "$DELTA_SENT" -le $((SENT + OTHER)) ] && echo да || echo "нет: $DELTA_SENT")" да
check "метрики обеих реплик: platform_code_refused выросла на $REFUSED (то же)" \
  "$([ "$DELTA_REFUSED" -ge "$REFUSED" ] && [ "$DELTA_REFUSED" -le $((REFUSED + OTHER)) ] && echo да || echo "нет: $DELTA_REFUSED")" да

summary
