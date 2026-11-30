#!/usr/bin/env bash
# Поиск предела: ступени нагрузки одного сценария и, на каждой, — сколько процессора съел каждый компонент (cgroup: cpu.stat).
#   scripts/load/bench.sh <login|refresh|revocation|services> "<ступени через пробел>" [DURATION]
#   пример: scripts/load/bench.sh login "5 10 20 40 80" 30s
# Таблица — в markdown (для docs/load-testing.md) и в $OUT/bench-<сценарий>.md. Ступень «держит», если k6 не пропустил итерации, ошибок нет
# и p95 укладывается в BENCH_P95_MS (по умолчанию 1000); первая ступень, которая не держит, останавливает прогон.
# Цель — песочница Compose (по умолчанию) или кластер kind: LOAD_TARGET=kind (процессор подов — через kubectl exec).
# Процессор — ядра, а не проценты: 1.0 — одно занятое ядро (у Docker Desktop их столько, сколько отдано виртуальной машине). Среднее за окно
# всего прогона k6, включая подготовку сессий в setup (refresh и revocation): стоимость запроса надёжнее брать по наклону между ступенями.
set -uo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
SCENARIO=${1:?сценарий: login, refresh, revocation или services}
STEPS=${2:?ступени нагрузки, например "5 10 20 40"}
DURATION=${3:-30s}
OUT=${OUT:-$(mktemp -d)}
P95_LIMIT=${BENCH_P95_MS:-1000}
TARGET=${LOAD_TARGET:-compose}
dc() { docker compose --project-directory "$ROOT" "$@"; }
mkdir -p "$OUT"
# Людей для входа создаём один раз на серию: создание — сотни вызовов админки, в окне ступени они исказили бы загрузку процессора.
python3 "$ROOT/scripts/load/seed-users.py" "${USERS_COUNT:-300}" > /dev/null || { echo "Пользователи для нагрузки не созданы"; exit 1; }
export LOAD_SKIP_SEED=1

# targets — «подпись|команда выполнения внутри» для каждого компонента
targets() {
  if [ "$TARGET" = kind ]; then
    local ctx="kind-${CLUSTER:-auth-kind}" ns="${NS:-auth-kind}" pod
    for pod in $(kubectl --context "$ctx" -n "$ns" get pods -o name | grep -E 'service|keycloak|db|redis' | grep -v -E 'migrator|backup'); do
      echo "${pod#pod/}|kubectl --context $ctx -n $ns exec ${pod#pod/} --"
    done
  else
    local svc
    for svc in auth-service keycloak postgres keycloak-postgres redis; do
      echo "$svc|docker exec $(dc ps -q "$svc" | head -1)"
    done
  fi
}
# usage — «подпись микросекунды-процессора» по каждому компоненту и время снимка
usage() {
  python3 -c 'import time; print("time", time.time())'
  targets | while IFS='|' read -r name cmd; do
    # shellcheck disable=SC2086
    usec=$($cmd sh -c 'grep -E "^usage_usec" /sys/fs/cgroup/cpu.stat 2>/dev/null | cut -d" " -f2' 2>/dev/null | tr -d '\r')
    echo "$name ${usec:--}"
  done
}

echo "### $SCENARIO, цель: $TARGET, ступень $DURATION"
echo
echo "| в секунду | выдержано | пропущено | ошибок | p50, мс | p95, мс | p99, мс | процессор, ядер (среднее за ступень) | держит |"
echo "|---:|---:|---:|---:|---:|---:|---:|---|---|"
ROWS="$OUT/bench-$SCENARIO.md"
{ echo "| в секунду | выдержано | пропущено | ошибок | p50, мс | p95, мс | p99, мс | процессор, ядер | держит |"; echo "|---:|---:|---:|---:|---:|---:|---:|---|---|"; } > "$ROWS"

for rate in $STEPS; do
  usage > "$OUT/cpu-before.txt"
  step_out="$OUT/step-$rate"; mkdir -p "$step_out"
  rm -f "$step_out/summary-$SCENARIO.json" # итоги прошлой серии не должны сойти за новые, если k6 не стартовал
  OUT="$step_out" "$ROOT/scripts/load/run.sh" "$SCENARIO" "$rate" "$DURATION" > "$step_out/k6.log" 2>&1
  usage > "$OUT/cpu-after.txt"
  row=$(python3 - "$step_out/summary-$SCENARIO.json" "$OUT/cpu-before.txt" "$OUT/cpu-after.txt" "$rate" "$P95_LIMIT" <<'PY'
import json, sys
summary_path, before_path, after_path, rate, p95_limit = sys.argv[1:6]
try:
    s = json.load(open(summary_path))
except Exception:
    print("| %s | нет итогов k6 | | | | | | | нет |" % rate); sys.exit(0)
def read(path):
    out = {}
    for line in open(path):
        name, value = line.split()
        out[name] = float(value) if value != "-" else None
    return out
b, a = read(before_path), read(after_path)
elapsed = a["time"] - b["time"]
def cores(name):
    # Нет cgroup (cpu.stat) или счётчик пошёл назад (под перезапустился между снимками) — прочерк, а не ложный «0.00».
    if a.get(name) is None or b.get(name) is None or a[name] < b[name]:
        return "%s -" % name
    return "%s %.2f" % (name, (a[name] - b[name]) / 1e6 / elapsed)
cpu = ", ".join(cores(name) for name in a if name != "time" and name in b)
holds = s["dropped"] == 0 and s["http_failed_rate"] == 0 and s["checks_rate"] >= 0.999 and s["http_ms"]["p95"] <= int(p95_limit)
print("| %s | %s | %s | %.2f %% | %s | %s | %s | %s | %s |" % (
    rate, s["achieved_rate"], s["dropped"], s["http_failed_rate"] * 100, s["http_ms"]["p50"], s["http_ms"]["p95"], s["http_ms"]["p99"], cpu,
    "да" if holds else "**нет**"))
PY
)
  echo "$row"; echo "$row" >> "$ROWS"
  case "$row" in *'**нет**'*) echo; echo "Ступень $rate не держит — останавливаемся."; break ;; esac
done
echo
echo "Таблица: $ROWS"
