{{/* Имена — от имени релиза: релиз auth → auth-service, auth-keycloak (как в deploy/compose.yaml). */}}
{{- define "auth.name" -}}{{ .Release.Name | trunc 40 | trimSuffix "-" }}{{- end -}}

{{- define "auth.labels" -}}
app.kubernetes.io/part-of: platform-auth
app.kubernetes.io/instance: {{ .Release.Name }}
app.kubernetes.io/version: {{ .Chart.AppVersion | quote }}
app.kubernetes.io/managed-by: {{ .Release.Service }}
helm.sh/chart: {{ .Chart.Name }}-{{ .Chart.Version }}
{{- end -}}

{{/* auth.selector <компонент> */}}
{{- define "auth.selector" -}}
app.kubernetes.io/instance: {{ .root.Release.Name }}
app.kubernetes.io/name: {{ .component }}
{{- end -}}

{{/* auth.image <имя образа> */}}
{{- define "auth.image" -}}
{{ .root.Values.images.registry }}{{ .image }}:{{ .root.Values.images.tag | default .root.Chart.AppVersion }}
{{- end -}}

{{- define "auth.secretName" -}}{{ .Values.secrets.name | default (printf "%s-secrets" (include "auth.name" .)) }}{{- end -}}
{{- define "auth.dataProtectionSecretName" -}}{{ .Values.dataProtection.secretName | default (printf "%s-data-protection" (include "auth.name" .)) }}{{- end -}}

{{/* Адреса баз и Redis: на стенде — внутри чарта, в бою — обязательны в values. */}}
{{- define "auth.dbHost" -}}
{{- if .Values.stand.enabled }}{{ include "auth.name" . }}-db{{ else }}{{ required "нужен database.host — Postgres сервиса входа" .Values.database.host }}{{ end -}}
{{- end -}}
{{- define "auth.keycloakDbHost" -}}
{{- if .Values.stand.enabled }}{{ include "auth.name" . }}-keycloak-db{{ else }}{{ required "нужен keycloakDatabase.host — Postgres Keycloak" .Values.keycloakDatabase.host }}{{ end -}}
{{- end -}}
{{- define "auth.redis" -}}
{{- if .Values.stand.enabled }}{{ include "auth.name" . }}-redis:6379{{ else }}{{ required "нужен redis — Redis проекта (host:port)" .Values.redis }}{{ end -}}
{{- end -}}

{{/* Строка подключения к базе сервиса; пароль — переменная AUTH_DB_PASSWORD, объявленная раньше в env. */}}
{{- define "auth.dbConnection" -}}
{{ include "auth.dbConnectionFor" (dict "root" . "name" .Values.database.name) }}
{{- end -}}

{{/* То же для базы конкретного проекта (19.8): общий сервер Postgres, своя база на проект. dict "root" . "name" <база> */}}
{{- define "auth.dbConnectionFor" -}}
Host={{ include "auth.dbHost" .root }};Port={{ .root.Values.database.port }};Database={{ .name }};Username={{ .root.Values.database.user }};Password=$(AUTH_DB_PASSWORD){{ with .root.Values.database.options }};{{ . }}{{ end }}
{{- end -}}

{{/*
Проекты установки (19.8, ADR 0039): values.projects — по записи на проект и (необязательно) вход сотрудников (role: Staff). Код — как у realm
(латиница, цифры, дефис); код и адрес не повторяются; у каждого своя база данных (по умолчанию auth_service_<код>) и номер базы Redis.
auth.projectIssues — текст первой найденной ошибки или пусто (helm fail — в service.yaml).
*/}}
{{- define "auth.projectValidate" -}}
{{- $seen := dict -}}
{{- $hosts := dict -}}
{{- $staff := 0 -}}
{{- $dbs := dict -}}
{{- $redis := dict -}}
{{- range $index, $p := .Values.projects -}}
{{- $code := required (printf "projects[%d].code: нужен код проекта" $index) $p.code -}}
{{- if not (regexMatch "^[a-z][a-z0-9-]*[a-z0-9]$" $code) -}}{{- fail (printf "projects[%d].code «%s»: строчная латиница, цифры и дефис, с буквы" $index $code) -}}{{- end -}}
{{- if eq $code "master" -}}{{- fail "projects: код master занят Keycloak" -}}{{- end -}}
{{- if hasKey $seen $code -}}{{- fail (printf "projects: код «%s» повторяется" $code) -}}{{- end -}}
{{- $_ := set $seen $code true -}}
{{- if and $.Values.realm (eq $code $.Values.realm) -}}{{- fail (printf "projects[%d].code «%s» совпадает с основным проектом (realm): два экземпляра на один realm" $index $code) -}}{{- end -}}
{{- $url := required (printf "projects[%d].url: нужен внешний адрес сервиса проекта (https://shop.company.com)" $index) $p.url -}}
{{- $host := (urlParse $url).hostname -}}
{{- $path := (urlParse $url).path | default "" -}}
{{- if or (not $host) (and $path (ne $path "/")) -}}{{- fail (printf "projects[%d].url «%s»: адрес проекта — домен или поддомен без пути (на общем домене у проектов были бы общие cookie)" $index $url) -}}{{- end -}}
{{- if hasKey $hosts $host -}}{{- fail (printf "projects: адрес %s занят двумя проектами" $host) -}}{{- end -}}
{{- if and $.Values.realm $.Values.publicUrls.service (eq $host (urlParse $.Values.publicUrls.service).hostname) -}}{{- fail (printf "projects: адрес %s занят основным проектом" $host) -}}{{- end -}}
{{- $_ := set $hosts $host true -}}
{{- $db := default (printf "auth_service_%s" (replace "-" "_" $code)) $p.database -}}
{{- if hasKey $dbs $db -}}{{- fail (printf "projects: база %s у двух проектов — данные проектов не должны смешиваться" $db) -}}{{- end -}}
{{- $_ := set $dbs $db true -}}
{{- if and $.Values.realm (eq $db $.Values.database.name) -}}{{- fail (printf "projects: база %s — та же, что у основного проекта (database.name)" $db) -}}{{- end -}}
{{- if not $.Values.redisFromSecret -}}
{{- $rdb := required (printf "projects[%d].redisDb: нужен номер базы Redis (у каждого проекта свой, 1–15)" $index) $p.redisDb -}}
{{- if or (lt (int $rdb) 1) (gt (int $rdb) 15) -}}{{- fail (printf "projects[%d].redisDb %v: от 1 до 15 (0 — база основного проекта)" $index $rdb) -}}{{- end -}}
{{- if hasKey $redis (toString $rdb) -}}{{- fail (printf "projects: база Redis %v у двух проектов — отметки отзыва токенов не должны смешиваться" $rdb) -}}{{- end -}}
{{- $_ := set $redis (toString $rdb) true -}}
{{- end -}}
{{- if eq (default "Project" $p.role) "Staff" -}}{{- $staff = add $staff 1 -}}{{- if ne $code "staff" -}}{{- fail "projects: вход сотрудников (role: Staff) — проект с кодом staff" -}}{{- end -}}{{- end -}}
{{- end -}}
{{- if gt $staff 1 -}}{{- fail "projects: вход сотрудников один" -}}{{- end -}}
{{- end -}}

{{/* Секреты проекта называются как у основного, с кодом в конце: AUTH_BFF_CLIENT_SECRET_SHOP (код — прописными, дефис — подчёркивание). */}}
{{- define "auth.projectKey" -}}{{ .base }}_{{ .code | upper | replace "-" "_" }}{{- end -}}

{{/* secretEnv <имя переменной> <ключ Secret> [optional] */}}
{{- define "auth.secretEnv" -}}
- name: {{ .name }}
  valueFrom:
    secretKeyRef:
      name: {{ include "auth.secretName" .root }}
      key: {{ .key }}
      {{- if .optional }}
      optional: true
      {{- end }}
{{- end -}}

{{- define "auth.keycloakInternalUrl" -}}http://{{ include "auth.name" . }}-keycloak:8180{{- end -}}

{{/* Код проекта (realm Keycloak). Проверяется один раз для всех шаблонов: тот же вид, что у scripts/project/new-project.py, и не
     master — realm master наружу публиковать нельзя (Ingress), а Authority сервиса на нём не имеет смысла. */}}
{{- define "auth.realm" -}}
{{- $realm := required "нужен realm — код проекта" .Values.realm -}}
{{- if not (regexMatch "^[a-z][a-z0-9-]*[a-z0-9]$" $realm) -}}
{{- fail (printf "realm «%s»: код проекта — строчная латиница, цифры и дефис, с буквы (как у scripts/project/new-project.py)" $realm) -}}
{{- end -}}
{{- if eq $realm "master" -}}
{{- fail "realm не может быть master: это мастер-realm Keycloak, его нельзя ни публиковать, ни брать кодом проекта" -}}
{{- end -}}
{{- $realm -}}
{{- end -}}
