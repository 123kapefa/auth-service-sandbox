#!/usr/bin/env bash
# Чарт на нескольких проектах (19.8, ADR 0039): вход сотрудников и два проекта на общем Postgres и Redis. Без кластера — helm lint и helm template.
#   scripts/ci/check-helm-projects.sh
# Проверяет: у каждого проекта свой экземпляр, мигратор, база данных и база Redis, свой адрес и realm в Ingress (по сегментам), чужих путей нет; повторяющиеся код, адрес,
# база и номер Redis, адрес с путём, код master и второй вход сотрудников шаблон не принимает; установка на один проект собирается как раньше.
set -uo pipefail
cd "$(dirname "$0")/../.."
CHART=deploy/helm/platform-auth
VALUES=$CHART/ci/projects-values.yaml
SECRETS=(--set secrets.infisical.enabled=true --set secrets.infisical.identityId=id --set secrets.infisical.serviceAccount=auth)
FAIL=0
ok() { echo "  ✓ $1"; }
bad() { echo "  ✗ $1"; FAIL=1; }
render() { helm template auth "$CHART" -f "$VALUES" "${SECRETS[@]}" "$@"; }

helm lint --strict "$CHART" -f "$VALUES" "${SECRETS[@]}" > /dev/null && ok "helm lint --strict" || bad "helm lint --strict"
OUT=$(render) || { bad "helm template не собрался"; exit 1; }

count() { echo "$OUT" | grep -cE "$1"; }
[ "$(count '^  name: auth-service-(staff|shop|crm)$')" = 9 ] && ok "по Deployment, Service и PodDisruptionBudget на проект (staff, shop, crm)" || bad "экземпляры проектов"
[ "$(count '^  name: auth-migrator-(staff|shop|crm)$')" = 3 ] && ok "по мигратору базы на проект" || bad "миграторы проектов"
grep -q '^  name: auth-service$' <<<"$OUT" && bad "основной экземпляр не нужен, когда realm пуст" || ok "основного экземпляра нет (realm пуст, проекты перечислены)"
DBS=$(echo "$OUT" | grep -oE 'Database=auth_service[a-z_]*' | sort -u | tr '\n' ' ')
[ "$DBS" = "Database=auth_service_crm_custom Database=auth_service_shop Database=auth_service_staff " ] && ok "свои базы данных: $DBS" || bad "базы данных: $DBS"
REDIS=$(echo "$OUT" | grep -oE 'defaultDatabase=[0-9]+' | sort -u | tr '\n' ' ')
[ "$REDIS" = "defaultDatabase=1 defaultDatabase=2 defaultDatabase=3 " ] && ok "свои базы Redis: $REDIS" || bad "базы Redis: $REDIS"
PATHS=$(echo "$OUT" | grep -E '^[[:space:]]+- path: ' | sed -E 's/^[[:space:]]+- path: //' | sort | uniq -c | tr -s ' ' | tr '\n' ';')
EXPECT=" 3 /; 1 /realms/crm; 1 /realms/shop; 1 /realms/staff; 1 /resources;"
[ "$PATHS" = "$EXPECT" ] && ok "Ingress: realm каждого проекта и ничего лишнего ($PATHS)" || bad "пути Ingress: $PATHS"
HOSTS=$(echo "$OUT" | grep -E '^    - host: ' | sed -E 's/^    - host: //' | sort | tr '\n' ' ')
[ "$HOSTS" = "admin.company.com crm.company.com id.company.com shop.company.com " ] && ok "адреса: по домену на проект и Keycloak" || bad "адреса: $HOSTS"
grep -q 'name: StaffDirectory__ClientSecret' <<<"$OUT" && grep -q 'key: STAFFDIR_CLIENT_SECRET_SHOP' <<<"$OUT" && grep -q 'key: AUTH_BFF_CLIENT_SECRET_CRM' <<<"$OUT" && ok "секреты проектов — ключи с кодом проекта" || bad "секреты проектов"
grep -q 'value: Staff' <<<"$OUT" && grep -q 'name: Installation__StaffLogin' <<<"$OUT" && ok "роль Staff у входа сотрудников, StaffLogin у проектов" || bad "роли экземпляров"
grep -q 'name: FirstSetup__Enabled' <<<"$OUT" && ok "у проектов со входом сотрудников первичная настройка выключена (20.11)" || bad "FirstSetup__Enabled у проектов"

refused() {
  local name=$1; shift
  if render "$@" > /dev/null 2>&1; then bad "шаблон принял: $name"; else ok "отказ: $name"; fi
}
refused "повторяющийся код" --set 'projects[2].code=shop'
refused "код master" --set 'projects[2].code=master'
refused "код с заглавной" --set 'projects[2].code=Crm2' --set 'projects[2].url=https://x.company.com' --set 'projects[2].redisDb=9'
refused "адрес с путём" --set 'projects[1].url=https://company.com/shop'
refused "один адрес у двух проектов" --set 'projects[2].url=https://shop.company.com'
refused "одна база данных у двух проектов" --set 'projects[2].database=auth_service_shop'
refused "один номер Redis у двух проектов" --set 'projects[2].redisDb=2'
refused "второй вход сотрудников" --set 'projects[2].role=Staff'
refused "вход сотрудников с другим кодом" --set 'projects[1].role=Staff'

KIND=$(helm template auth "$CHART" -f scripts/k8s/kind-values.yaml 2>&1) && grep -q 'name: auth-service$' <<<"$KIND" && ! grep -qE '^  name: auth-service-' <<<"$KIND" && ok "установка на один проект (kind) собирается как раньше" || bad "один проект"
exit $FAIL
