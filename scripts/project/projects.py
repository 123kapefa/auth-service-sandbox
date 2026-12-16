#!/usr/bin/env python3
"""
Несколько проектов на одной установке (19.8, ADR 0039): реестр проектов и всё, что из него получается для Docker Compose.

Установка — каталог с deploy/compose.yaml и .env (по умолчанию deploy/ репозитория; другой — AUTH_DIR). Реестр — AUTH_DIR/projects/registry.json: по записи на проект
(и одна запись «staff» — вход сотрудников). Из реестра для каждой записи пишутся файлы AUTH_DIR/projects/<код>/:
  compose.yaml — экземпляр сервиса входа и его мигратор (имена auth-service-<код>, auth-migrator-<код>); подключается ключом -f рядом с основным compose.yaml
                 (scripts/project/compose-all.sh делает это сам: docker compose с основным файлом и файлами всех проектов);
  env          — секреты экземпляра (секрет клиента проекта, ключ проекта во входе сотрудников); права 600, в git не кладётся;
  nginx.conf   — серверный блок для адреса проекта (https, прокси на порт экземпляра); Caddyfile — то же для Caddy (блок адреса проекта);
  (рядом) keycloak-realms.conf и keycloak-realms.caddy — realm всех проектов для блока Keycloak; AUTH_DIR/installation-projects.env — список проектов для действующего сервиса;
реестр — единственный источник правды: render пересобирает все файлы, повторный запуск ничего не меняет.

Что у каждого проекта своё: realm Keycloak (клиенты auth-api и auth-bff), экземпляр сервиса (тот же образ), база данных на общем сервере Postgres (auth_service_<код>),
номер базы Redis (отметки отзыва токенов), порт на машине и адрес (домен или поддомен: путей на одном домене нет — у проектов были бы общие cookie).

  scripts/project/projects.py render        # пересобрать файлы из реестра
  scripts/project/projects.py list          # показать реестр
"""
import argparse
import json
import os
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
STAFF = "staff"
CODE = re.compile(r"^[a-z][a-z0-9-]{1,30}$")
DOMAIN = re.compile(r"^(?=.{4,253}$)([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,}$")
FIRST_PORT = 8100
REDIS_DATABASES = 16  # у Redis по умолчанию 16 баз: 0 — прежний единственный проект, дальше — по одной на экземпляр

# Адрес и ключи Keycloak внутри сети Compose (имена — из deploy/compose.yaml).
KEYCLOAK_INTERNAL = "http://auth-keycloak:8180"


def install_dir():
    return Path(os.environ.get("AUTH_DIR") or ROOT / "deploy").resolve()


def projects_dir():
    return install_dir() / "projects"


def registry_path():
    return projects_dir() / "registry.json"


def load():
    path = registry_path()
    return json.loads(path.read_text(encoding="utf-8")) if path.exists() else []


def save(entries):
    projects_dir().mkdir(parents=True, exist_ok=True)
    registry_path().write_text(json.dumps(entries, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def find(entries, code):
    return next((entry for entry in entries if entry["code"] == code), None)


def safe_name(name):
    """Название попадает в комментарии и значения YAML и nginx: перевод строки и управляющие знаки ломают файл («$» экранируется при записи значения)."""
    if not name or len(name) > 100 or any(ord(char) < 32 or char in '\x7f#`\\"' for char in name):
        raise SystemExit("Название проекта — от 1 до 100 знаков без переводов строки, кавычек, обратной косой черты, «#» и «`»")
    return name


def validate(code, domain, entries):
    """Ошибка в виде текста или None."""
    if not CODE.fullmatch(code):
        return "Код проекта — латиница в нижнем регистре, цифры и дефис, от 2 до 31 знака, с буквы"
    if code == "master":
        return "Код master занят Keycloak"
    if find(entries, code):
        return f"Проект {code} уже есть в реестре"
    if not DOMAIN.fullmatch(domain):
        return f"«{domain}» — не домен (shop.company.com): адрес проекта — домен или поддомен, пути на общем домене не поддерживаются"
    if any(entry["domain"] == domain for entry in entries):
        return f"Домен {domain} уже занят другим проектом"
    return None


def external(code, name, domain):
    """Действующий проект, который уже работает на своём экземпляре (auth-service основного compose.yaml): в реестре — для списка проектов и связи со входом сотрудников,
    файлов экземпляра и прокси ему не пишется."""
    return {"code": code, "name": name, "domain": domain, "role": "Project", "external": True, "port": None, "redisDb": None, "database": None}


def allocate(entries, code, name, domain):
    """Новая запись: порт, база Redis и база данных — по первому свободному."""
    taken_ports = {entry["port"] for entry in entries if entry.get("port")}
    taken_redis = {entry["redisDb"] for entry in entries if entry.get("redisDb")}
    port = next(candidate for candidate in range(FIRST_PORT, FIRST_PORT + 200) if candidate not in taken_ports)
    redis = next((candidate for candidate in range(1, REDIS_DATABASES) if candidate not in taken_redis), None)
    if redis is None:
        raise SystemExit(f"Баз Redis на установку — {REDIS_DATABASES - 1}: проектов больше не добавить (увеличьте databases в redis.conf и REDIS_DATABASES)")
    return {
        "code": code, "name": name, "domain": domain, "role": "Staff" if code == STAFF else "Project",
        "port": port, "redisDb": redis, "database": "auth_service_" + code.replace("-", "_"),
    }


def service_name(entry):
    return f"auth-service-{entry['code']}"


def staff_entry(entries):
    return find(entries, STAFF)


def _env_lines(entry, entries):
    """Настройки экземпляра, которые зависят от реестра: роль, список проектов (переключатель), связь со входом сотрудников."""
    lines = []
    staff = staff_entry(entries)
    others = [other for other in entries if other["code"] != STAFF]
    if entry["role"] == "Staff":
        lines.append("Installation__Role: Staff")
    elif staff:
        lines.append('Installation__StaffLogin: "true"')
        # Админов проекта со входом сотрудников назначают в «Сотрудниках»: первичная настройка (код в журнале) здесь не нужна и не должна уводить вход на /setup/ (20.11).
        lines.append('FirstSetup__Enabled: "false"')
        lines += [
            f"StaffDirectory__ServiceUrl: http://{service_name(staff)}:8080",
            f"StaffDirectory__TokenUrl: {KEYCLOAK_INTERNAL}/realms/{STAFF}/protocol/openid-connect/token",
            f"StaffDirectory__ClientId: {entry['code']}-colleagues",
        ]
    if entry["role"] == "Staff" or staff:
        for index, other in enumerate(others):
            lines += [
                f"Installation__Projects__{index}__Code: {other['code']}",
                f"Installation__Projects__{index}__Name: {json.dumps(other['name'].replace('$', '$$'), ensure_ascii=False)}",
                f"Installation__Projects__{index}__Url: https://{other['domain']}",
            ]
    return lines


def render_compose(entry, entries):
    code = entry["code"]
    name = service_name(entry)
    hosts = f"{entry['domain']};localhost" + (f";{name}" if entry["role"] == "Staff" else "")
    extra = "\n".join("      " + line for line in _env_lines(entry, entries))
    db = f"Host=${{AUTH_DB_HOST:-auth-db}};Port=5432;Database={entry['database']};Username=auth_service;Password=${{AUTH_DB_PASSWORD}}"
    return f"""# Сгенерировано scripts/project/projects.py из projects/registry.json — не править руками (render перезапишет).
# Экземпляр сервиса входа проекта «{entry['name']}» ({entry['role']}): realm {code}, база {entry['database']}, Redis {entry['redisDb']}, порт {entry['port']}.
services:
  auth-migrator-{code}:
    image: ${{AUTH_REGISTRY:-}}platform-auth-service:${{AUTH_VERSION:?нужен AUTH_VERSION}}
    entrypoint: ["./efbundle"]
    environment:
      AUTH_CONNECTION_STRING: {db}
    depends_on:
      auth-db:
        condition: service_healthy

  {name}:
    image: ${{AUTH_REGISTRY:-}}platform-auth-service:${{AUTH_VERSION:?нужен AUTH_VERSION}}
    init: true
    ports:
      - "${{AUTH_BIND:-127.0.0.1}}:{entry['port']}:8080"
    env_file:
      - projects/{code}/env
    environment:
      ASPNETCORE_ENVIRONMENT: ${{AUTH_ENVIRONMENT:-Production}}
      ConnectionStrings__AuthDb: {db}
      # Своя база Redis на проект: отметки отзыва токенов проектов не смешиваются.
      ConnectionStrings__Redis: ${{AUTH_REDIS:-auth-redis:6379}},defaultDatabase={entry['redisDb']}
      TokenRevocation__OnStoreFailure: ${{AUTH_REVOCATION_ON_STORE_FAILURE:-Open}}
      Authentication__Audience: auth-api
      Keycloak__ClientId: auth-bff
      Authentication__Authority: ${{AUTH_KEYCLOAK_URL}}/realms/{code}
      Authentication__MetadataAddress: {KEYCLOAK_INTERNAL}/realms/{code}/.well-known/openid-configuration
      Authentication__RequireHttpsMetadata: "false"
      AllowedHosts: "{hosts}"
      DataProtection__Certificate: ${{AUTH_DATA_PROTECTION_CERT:?нужен AUTH_DATA_PROTECTION_CERT}}
      DataProtection__CertificatePassword: ${{AUTH_DATA_PROTECTION_CERT_PASSWORD:-}}
      DataProtection__PreviousCertificate: ${{AUTH_DATA_PROTECTION_PREVIOUS_CERT:-}}
      DataProtection__PreviousCertificatePassword: ${{AUTH_DATA_PROTECTION_PREVIOUS_CERT_PASSWORD:-}}
      Cookies__Secure: ${{AUTH_COOKIES_SECURE:-true}}
      OTEL_EXPORTER_OTLP_ENDPOINT: ${{AUTH_OTEL_ENDPOINT:-}}
      ReturnUrls__AllowedOrigins__0: https://{entry['domain']}
      ReturnUrls__Default: ${{AUTH_RETURN_DEFAULT_{code.upper().replace('-', '_')}:-{'/admin/' if entry['role'] == 'Staff' else '/account/'}}}
      Notifications__PublicBaseUrl: https://{entry['domain']}
{extra}
    depends_on:
      auth-redis:
        condition: service_healthy
      auth-migrator-{code}:
        condition: service_completed_successfully
      auth-realm-migrator:
        condition: service_completed_successfully
      auth-keycloak:
        condition: service_healthy
"""


def render_nginx(entry):
    name = entry["domain"]
    return f"""# Сгенерировано scripts/project/projects.py. Сервис входа проекта «{entry['name']}»: https наружу, http на порт экземпляра.
# Сертификат: certbot certonly --nginx -d {name} (или ваш способ), пути ниже — как их ставит certbot.
server {{
	listen 443 ssl;
	server_name {name};
	ssl_certificate     /etc/letsencrypt/live/{name}/fullchain.pem;
	ssl_certificate_key /etc/letsencrypt/live/{name}/privkey.pem;

	proxy_buffer_size 128k;
	proxy_buffers 4 256k;
	proxy_busy_buffers_size 256k;

	proxy_http_version 1.1;
	proxy_set_header Host              $host;
	proxy_set_header X-Forwarded-For   $remote_addr;
	proxy_set_header X-Forwarded-Proto $scheme;
	proxy_set_header X-Forwarded-Host  $host;
	proxy_set_header X-Forwarded-Port  $server_port;

	location / {{ proxy_pass http://127.0.0.1:{entry['port']}; }}
}}
server {{
	listen 80;
	server_name {name};
	return 301 https://$host$request_uri;
}}
"""


def render_caddy(entry):
    """Блок Caddy для адреса проекта: https и сертификат Caddy берёт сам, запросы идут на экземпляр по имени в сети compose (20.10)."""
    return f"""# Сгенерировано scripts/project/projects.py. Сервис входа проекта «{entry['name']}»: добавьте в Caddyfile установки (вместо nginx.conf, если прокси — Caddy).
{entry['domain']} {{
	reverse_proxy {service_name(entry)}:8080
}}
"""


def render_caddy_realms(entries):
    """Что добавить в блок Keycloak в Caddyfile (deploy/proxy/Caddyfile.example): realm всех проектов вместо одного кода (20.10)."""
    paths = " ".join(f"/realms/{entry['code']} /realms/{entry['code']}/*" for entry in entries)
    return f"""# Сгенерировано scripts/project/projects.py. В блоке Keycloak (id.…) замените строку «@project path …» этой:
@project path {paths} /resources/*
"""


def render_installation_projects(entries):
    """Список проектов для действующего сервиса основного compose.yaml (env_file installation-projects.env): переключатель проектов; пусто — если действующего проекта
    со входом сотрудников нет."""
    if not staff_entry(entries) or not any(entry.get("external") for entry in entries):
        return ""
    lines = ["# Сгенерировано scripts/project/projects.py (add-project.py --existing). Не править руками: список проектов для переключателя действующего сервиса."]
    for index, other in enumerate(entry for entry in entries if entry["code"] != STAFF):
        lines += [
            f"Installation__Projects__{index}__Code={other['code']}",
            f"Installation__Projects__{index}__Name={other['name'].replace('$', '$$')}",
            f"Installation__Projects__{index}__Url=https://{other['domain']}",
        ]
    return "\n".join(lines) + "\n"


def render_keycloak_realms(entries):
    """Что добавить в серверный блок Keycloak (deploy/proxy/nginx.conf.example): по два location на realm каждого проекта."""
    out = ["# Сгенерировано scripts/project/projects.py. Добавьте в серверный блок Keycloak (id.…) вместо location с кодом проекта из deploy/proxy/nginx.conf.example:"]
    for entry in entries:
        code = entry["code"]
        out += [
            f"location = /realms/{code} {{ proxy_pass http://auth-keycloak:8180; }}",
            f"location /realms/{code}/  {{ limit_req zone=keycloak_realm burst=30 nodelay; proxy_pass http://auth-keycloak:8180; }}",
            f"location = /realms/{code}/protocol/openid-connect/certs {{ proxy_pass http://auth-keycloak:8180; }}",
        ]
    return "\n".join(out) + "\n"


def render(entries):
    """Пересобрать файлы всех проектов из реестра. Секреты (env) не трогает, если файл есть."""
    base = projects_dir()
    base.mkdir(parents=True, exist_ok=True)
    for entry in entries:
        if entry.get("external"):
            continue
        directory = base / entry["code"]
        directory.mkdir(parents=True, exist_ok=True)
        (directory / "compose.yaml").write_text(render_compose(entry, entries), encoding="utf-8")
        (directory / "nginx.conf").write_text(render_nginx(entry), encoding="utf-8")
        (directory / "Caddyfile").write_text(render_caddy(entry), encoding="utf-8")
    (base / "keycloak-realms.conf").write_text(render_keycloak_realms(entries), encoding="utf-8")
    (base / "keycloak-realms.caddy").write_text(render_caddy_realms(entries), encoding="utf-8")
    existing = render_installation_projects(entries)
    target = install_dir() / "installation-projects.env"
    if existing:
        target.write_text(existing, encoding="utf-8")
    elif target.exists():
        target.unlink()
    (base / ".gitignore").write_text("*/env\n", encoding="utf-8")


def write_env(entry, values):
    """Секреты экземпляра: файл создаётся с правами 600 и перезаписывается целиком (значения — из вызвавшего)."""
    path = projects_dir() / entry["code"] / "env"
    path.parent.mkdir(parents=True, exist_ok=True)
    fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)
    with os.fdopen(fd, "w", encoding="utf-8") as file:
        file.write("# Секреты экземпляра " + entry["code"] + " (scripts/project/add-project.py). Не в git, права 600.\n")
        for key, value in values.items():
            file.write(f"{key}={value}\n")
    os.chmod(path, 0o600)


def read_env(entry):
    path = projects_dir() / entry["code"] / "env"
    values = {}
    if path.exists():
        for line in path.read_text(encoding="utf-8").splitlines():
            if line and not line.startswith("#") and "=" in line:
                key, value = line.split("=", 1)
                values[key] = value
    return values


def main():
    parser = argparse.ArgumentParser(description="Реестр проектов установки")
    parser.add_argument("command", choices=["render", "list"])
    args = parser.parse_args()
    entries = load()
    if args.command == "list":
        for entry in entries:
            where = "действующий экземпляр auth-service" if entry.get("external") else f"порт {entry['port']}, Redis {entry['redisDb']}, база {entry['database']}"
            print(f"{entry['code']:<16} {entry['role']:<8} https://{entry['domain']:<32} {where}")
        if not entries:
            print("Проектов нет")
        return
    render(entries)
    print(f"Файлы {len(entries)} экземпляров пересобраны: {projects_dir()}")


if __name__ == "__main__":
    sys.exit(main())
