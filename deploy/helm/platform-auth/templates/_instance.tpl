{{/*
Экземпляр сервиса входа (Deployment, Service, PodDisruptionBudget) одного проекта: основного (realm в values) и каждого из projects (19.8, ADR 0039).
Вызов: include "auth.instance" (dict "root" . "inst" <дескриптор>); дескриптор собирает service.yaml (auth.instanceMain и auth.instanceProject).
*/}}
{{- define "auth.instance" -}}
{{- $r := .root -}}
{{- $inst := .inst -}}
{{- $sel := dict "root" $r "component" $inst.component -}}
apiVersion: apps/v1
kind: Deployment
metadata:
  name: {{ $inst.name }}
  labels:
    {{- include "auth.labels" $r | nindent 4 }}
    app.kubernetes.io/name: {{ $inst.component }}
spec:
  replicas: {{ $inst.replicas }}
  selector:
    matchLabels:
      {{- include "auth.selector" $sel | nindent 6 }}
  template:
    metadata:
      labels:
        {{- include "auth.labels" $r | nindent 8 }}
        app.kubernetes.io/name: {{ $inst.component }}
      annotations:
        # Метрики Prometheus — порт 9100 пода (Metrics:Port); в Service и Ingress он не входит, наружу не публикуется.
        prometheus.io/scrape: "true"
        prometheus.io/port: "9100"
        prometheus.io/path: /metrics
        {{- with $r.Values.service.podAnnotations }}
        {{- toYaml . | nindent 8 }}
        {{- end }}
    spec:
      # dotnet не должен быть PID 1 (иначе упавший при старте процесс зависает): PID 1 — pause, как init: true в compose.
      shareProcessNamespace: true
      securityContext:
        runAsNonRoot: true
        # Встроенный пользователь образа aspnet (app); fsGroup — чтобы читать сертификат DataProtection из Secret.
        runAsUser: 1654
        runAsGroup: 1654
        fsGroup: 1654
      {{- with $r.Values.images.pullSecrets }}
      imagePullSecrets:
        {{- toYaml . | nindent 8 }}
      {{- end }}
      # Сервис стартует после Keycloak (как depends_on в compose): при старте он сверяет каталог прав с Keycloak, а
      # первый запуск Keycloak со сборкой дольше, чем сервис готов ждать.
      initContainers:
        - name: wait-keycloak
          image: {{ include "auth.image" (dict "root" $r "image" $r.Values.images.realmMigrator) }}
          imagePullPolicy: {{ $r.Values.images.pullPolicy }}
          command:
            - python3
            - -c
            - |
              import time, urllib.request
              url = "{{ include "auth.keycloakInternalUrl" $r }}/realms/master"
              while True:
                  try:
                      urllib.request.urlopen(url, timeout=5)
                      break
                  except Exception as error:
                      print(f"Keycloak ещё не готов: {error}", flush=True)
                      time.sleep(5)
          resources:
            {{- toYaml $r.Values.migrations.resources | nindent 12 }}
          securityContext:
            allowPrivilegeEscalation: false
            capabilities: { drop: [ALL] }
      containers:
        - name: service
          image: {{ include "auth.image" (dict "root" $r "image" $r.Values.images.service) }}
          imagePullPolicy: {{ $r.Values.images.pullPolicy }}
          ports:
            - name: http
              containerPort: 8080
            - name: metrics
              containerPort: 9100
          env:
            - name: ASPNETCORE_ENVIRONMENT
              value: {{ $r.Values.service.environment | quote }}
            {{- include "auth.secretEnv" (dict "root" $r "name" "AUTH_DB_PASSWORD" "key" "AUTH_DB_PASSWORD") | nindent 12 }}
            - name: ConnectionStrings__AuthDb
              value: {{ include "auth.dbConnectionFor" (dict "root" $r "name" $inst.dbName) | quote }}
            {{- if $r.Values.redisFromSecret }}
            {{- include "auth.secretEnv" (dict "root" $r "name" "ConnectionStrings__Redis" "key" $inst.keys.redis) | nindent 12 }}
            {{- else }}
            - name: ConnectionStrings__Redis
              value: {{ printf "%s%s" (include "auth.redis" $r) $inst.redisSuffix | quote }}
            {{- end }}
            {{- with $r.Values.tracing.otlpEndpoint }}
            - name: OTEL_EXPORTER_OTLP_ENDPOINT
              value: {{ . | quote }}
            {{- end }}
            - name: TokenRevocation__OnStoreFailure
              value: {{ $r.Values.service.revocationOnStoreFailure | quote }}
            - name: Authentication__Audience
              value: {{ $r.Values.service.audience | quote }}
            - name: Keycloak__ClientId
              value: {{ $r.Values.service.clientId | quote }}
            - name: Authentication__Authority
              value: {{ printf "%s/realms/%s" (required "нужен publicUrls.keycloak — внешний адрес сервера входа" $r.Values.publicUrls.keycloak) $inst.realm | quote }}
            # Ключи и адреса сервера входа — по внутреннему адресу кластера; iss остаётся внешним (Authority).
            - name: Authentication__MetadataAddress
              value: {{ printf "%s/realms/%s/.well-known/openid-configuration" (include "auth.keycloakInternalUrl" $r) $inst.realm | quote }}
            - name: Authentication__RequireHttpsMetadata
              value: "false"
            {{- include "auth.secretEnv" (dict "root" $r "name" "Keycloak__ClientSecret" "key" $inst.keys.bff) | nindent 12 }}
            # Прежний секрет — только на время смены секрета (docs/secrets.md).
            {{- include "auth.secretEnv" (dict "root" $r "name" "Keycloak__PreviousClientSecret" "key" $inst.keys.bffPrevious "optional" true) | nindent 12 }}
            {{- include "auth.secretEnv" (dict "root" $r "name" "Keycloak__RegistrationToken" "key" $inst.keys.registration "optional" true) | nindent 12 }}
            - name: AllowedHosts
              value: {{ $inst.allowedHosts | quote }}
            # Сертификат ключей DataProtection — файлом из Secret (docs/secrets.md); прежний — только на время смены.
            - name: DataProtection__CertificatePath
              value: /run/secrets/data-protection/certificate.pfx
            {{- include "auth.secretEnv" (dict "root" $r "name" "DataProtection__CertificatePassword" "key" "AUTH_DATA_PROTECTION_CERT_PASSWORD" "optional" true) | nindent 12 }}
            {{- if $r.Values.dataProtection.previous }}
            - name: DataProtection__PreviousCertificatePath
              value: /run/secrets/data-protection/previous.pfx
            {{- include "auth.secretEnv" (dict "root" $r "name" "DataProtection__PreviousCertificatePassword" "key" "AUTH_DATA_PROTECTION_PREVIOUS_CERT_PASSWORD" "optional" true) | nindent 12 }}
            {{- end }}
            {{- if $r.Values.service.cookies.domain }}
            {{- fail "service.cookies.domain убран: cookie с токенами только для хоста сервиса входа (иначе токены уходят на все поддомены). Удалите значение; приложениям проекта — вход по PKCE и токен в заголовке." }}
            {{- end }}
            - name: Cookies__Secure
              value: {{ $r.Values.service.cookies.secure | quote }}
            {{- range $n, $origin := (required "нужен service.returnOrigins — адреса приложений проекта" $inst.returnOrigins) }}
            - name: ReturnUrls__AllowedOrigins__{{ $n }}
              value: {{ $origin | quote }}
            {{- end }}
            - name: ReturnUrls__Default
              value: {{ $inst.returnDefault | quote }}
            # X-Forwarded-* — только от Ingress-контроллера (сети подов кластера).
            {{- range $i, $network := $r.Values.service.trustedNetworks }}
            - name: ForwardedHeaders__TrustedNetworks__{{ $i }}
              value: {{ $network | quote }}
            {{- end }}
            {{- with $inst.env }}
            {{- . | nindent 12 }}
            {{- end }}
            {{- with $r.Values.service.extraEnv }}
            {{- toYaml . | nindent 12 }}
            {{- end }}
          volumeMounts:
            - name: data-protection
              mountPath: /run/secrets/data-protection
              readOnly: true
          # live — процесс отвечает; ready — есть база и Redis (HealthChecksConfiguration). Host: localhost — kubelet
          # ходит по IP пода, а его AllowedHosts не пропустит.
          startupProbe:
            httpGet: { path: /health/live, port: http, httpHeaders: [{ name: Host, value: localhost }] }
            periodSeconds: 2
            failureThreshold: 60
          livenessProbe:
            httpGet: { path: /health/live, port: http, httpHeaders: [{ name: Host, value: localhost }] }
            periodSeconds: 10
            timeoutSeconds: 3
          readinessProbe:
            httpGet: { path: /health/ready, port: http, httpHeaders: [{ name: Host, value: localhost }] }
            periodSeconds: 5
            timeoutSeconds: 3
          resources:
            {{- toYaml $r.Values.service.resources | nindent 12 }}
          securityContext:
            allowPrivilegeEscalation: false
            capabilities: { drop: [ALL] }
      volumes:
        - name: data-protection
          secret:
            secretName: {{ include "auth.dataProtectionSecretName" $r }}
            defaultMode: 0440
      {{- with $r.Values.service.nodeSelector }}
      nodeSelector:
        {{- toYaml . | nindent 8 }}
      {{- end }}
      {{- with $r.Values.service.tolerations }}
      tolerations:
        {{- toYaml . | nindent 8 }}
      {{- end }}
      affinity:
        {{- if $r.Values.service.affinity }}
        {{- toYaml $r.Values.service.affinity | nindent 8 }}
        {{- else }}
        # Реплики — по разным узлам, если узлов хватает.
        podAntiAffinity:
          preferredDuringSchedulingIgnoredDuringExecution:
            - weight: 100
              podAffinityTerm:
                topologyKey: kubernetes.io/hostname
                labelSelector:
                  matchLabels:
                    {{- include "auth.selector" $sel | nindent 20 }}
        {{- end }}
---
apiVersion: v1
kind: Service
metadata:
  name: {{ $inst.name }}
  labels:
    {{- include "auth.labels" $r | nindent 4 }}
    app.kubernetes.io/name: {{ $inst.component }}
spec:
  type: {{ $r.Values.service.serviceType }}
  selector:
    {{- include "auth.selector" $sel | nindent 4 }}
  ports:
    - name: http
      port: 8080
      targetPort: http
      {{- with $r.Values.service.nodePort }}
      nodePort: {{ . }}
      {{- end }}
---
apiVersion: policy/v1
kind: PodDisruptionBudget
metadata:
  name: {{ $inst.name }}
  labels:
    {{- include "auth.labels" $r | nindent 4 }}
spec:
  minAvailable: {{ $r.Values.podDisruptionBudget.minAvailable }}
  selector:
    matchLabels:
      {{- include "auth.selector" $sel | nindent 6 }}
{{- end -}}
