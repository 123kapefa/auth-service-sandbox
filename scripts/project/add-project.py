#!/usr/bin/env python3
"""
Добавить проект на установку одной командой (19.8, ADR 0039): realm из шаблона, связь со входом сотрудников, экземпляр сервиса (Docker Compose), адрес и прокси.
Вход сотрудников — тоже проект с кодом staff (общий адрес админки): добавляется тем же скриптом, до или после обычных проектов.
  scripts/project/add-project.py staff "Сотрудники" admin.company.com
  scripts/project/add-project.py shop "Магазин" shop.company.com
  scripts/project/add-project.py crm "CRM" crm.company.com
Что делает: проверяет код и домен (домен или поддомен, пути на общем домене не поддерживаются: у проектов были бы общие cookie) → создаёт realm (create-project.sh;
для staff ещё setup-staff.py) → связывает проект со входом сотрудников (link-staff.py) и заводит ему ключ «создать приглашение коллеги» → записывает проект в реестр
(AUTH_DIR/projects/registry.json), пересобирает файлы экземпляров (projects.py) и секреты (projects/<код>/env, права 600).
Дальше — запуск: scripts/project/compose-all.sh up -d; серверный блок прокси — projects/<код>/nginx.conf; первый админ — первичная настройка в браузере.
Повторный запуск для уже добавленного проекта отказывает; чтобы пересобрать файлы — projects.py render, чтобы доделать связь со staff — --connect.
Keycloak — KC (по умолчанию http://localhost:$AUTH_KEYCLOAK_PORT), мастер-админка — как у остальных скриптов (KEYCLOAK_ADMIN_PASSWORD в .env установки).
--no-keycloak — только реестр и файлы (без realm и связи): для проверки и подготовки; секреты тогда случайные и в Keycloak не заведены.
"""
import argparse
import json
import os
import secrets
import subprocess
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import projects  # noqa: E402

HERE = Path(__file__).resolve().parent
PERMISSION = "service.colleagues.invite"
INTERNAL_KEYCLOAK = os.environ.get("AUTH_KEYCLOAK_INTERNAL", projects.KEYCLOAK_INTERNAL)


def token():
    return secrets.token_urlsafe(32)


def run(command, **env):
    result = subprocess.run(command, env={**os.environ, **env}, capture_output=True, text=True, check=False)
    if result.returncode != 0:
        sys.stderr.write(result.stdout + result.stderr)
        raise SystemExit(f"Не удалось: {' '.join(str(part) for part in command[:2])}")
    return result.stdout


def create_realm(entry, secret):
    keycloak_url = os.environ.get("AUTH_KEYCLOAK_URL") or os.environ.get("KC") or "http://localhost:8180"
    run([str(HERE / "create-project.sh"), entry["code"], entry["name"], f"https://{entry['domain']}", f"http://{projects.service_name(entry)}:8080"],
        AUTH_BFF_CLIENT_SECRET=secret, AUTH_KEYCLOAK_URL=keycloak_url)
    if entry["role"] == "Staff":
        run([str(HERE / "setup-staff.py"), entry["code"]])


def connect(entry, entries, enforce=True):
    """Связь проекта со входом сотрудников: провайдер staff и ключ «создать приглашение коллеги». Идемпотентно. Возвращает секрет ключа."""
    from keycloak_admin import Admin  # noqa: E402

    public = os.environ.get("AUTH_KEYCLOAK_URL") or os.environ.get("KC") or "http://localhost:8180"
    run([str(HERE / "link-staff.py"), entry["code"], "--staff-realm", projects.STAFF, "--public", public, "--internal", INTERNAL_KEYCLOAK] + ([] if enforce else ["--no-enforce"]))
    staff = Admin(projects.STAFF)
    api = staff.client("auth-api")
    client_id = f"{entry['code']}-colleagues"
    existing = staff.client(client_id)
    secret = projects.read_env(entry).get("StaffDirectory__ClientSecret") or token()
    desired = {
        "clientId": client_id, "name": f"Проект {entry['code']}: приглашение коллег", "protocol": "openid-connect", "enabled": True, "publicClient": False,
        "serviceAccountsEnabled": True, "standardFlowEnabled": False, "directAccessGrantsEnabled": False, "secret": secret,
        "protocolMappers": [
            # Права ключа в токене (маппер плагина) и адресат — сервис входа сотрудников.
            {"name": "roles", "protocol": "openid-connect", "protocolMapper": "platform-app-roles",
             "config": {"roles.client": "auth-api", "access.token.claim": "true", "userinfo.token.claim": "true"}},
            {"name": "audience", "protocol": "openid-connect", "protocolMapper": "oidc-audience-mapper",
             "config": {"included.client.audience": "auth-api", "access.token.claim": "true", "id.token.claim": "false"}},
        ],
    }
    if existing is None:
        staff.call("POST", "/clients", desired)
        existing = staff.client(client_id)
    else:
        # У Keycloak нет PUT /client-secret (только GET и POST «сгенерировать»): секрет задаётся обновлением клиента.
        staff.call("PUT", f"/clients/{existing['id']}", {**existing, "secret": secret})
    role = staff.call("GET", f"/clients/{api['id']}/roles/{PERMISSION}", ok=(404,))
    if role is None:
        # kind=permission — так права отличаются от ролей (режимов): плагин кладёт в токен ключа только права. Сервис входа сотрудников при старте дополняет описание (каталог прав).
        staff.call("POST", f"/clients/{api['id']}/roles", {"name": PERMISSION, "description": "Создать рабочий аккаунт приглашаемого коллеги (ADR 0039)",
                                                           "attributes": {"kind": ["permission"]}})
        role = staff.call("GET", f"/clients/{api['id']}/roles/{PERMISSION}")
    elif (role.get("attributes") or {}).get("kind") != ["permission"]:
        staff.call("PUT", f"/clients/{api['id']}/roles/{PERMISSION}", {**role, "attributes": {**(role.get("attributes") or {}), "kind": ["permission"]}})
        role = staff.call("GET", f"/clients/{api['id']}/roles/{PERMISSION}")
    account = staff.call("GET", f"/clients/{existing['id']}/service-account-user")
    staff.call("POST", f"/users/{account['id']}/role-mappings/clients/{api['id']}", [role])
    return secret


def add_existing(args, entries):
    """Действующий проект: в реестр и связь со входом сотрудников (если staff уже добавлен); значения для .env его сервиса — на экран."""
    if args.code == projects.STAFF:
        raise SystemExit("--existing — для действующего проекта, не для входа сотрудников")
    projects.safe_name(args.name)
    problem = projects.validate(args.code, args.domain, entries)
    if problem:
        raise SystemExit(problem)
    entry = projects.external(args.code, args.name, args.domain)
    entries.append(entry)
    projects.save(entries)
    projects.render(entries)
    staff = projects.staff_entry(entries)
    print(f"Действующий проект «{args.name}» ({args.code}) внесён в реестр: https://{args.domain}. Экземпляр и прокси не менялись.")
    if staff is None:
        print("Входа сотрудников ещё нет: добавьте его (add-project.py staff «Сотрудники» <домен>), затем повторите с --connect.")
        return
    if args.no_keycloak:
        return
    secret = connect(entry, entries, enforce=False)  # режим «управление только через вход сотрудников» включает adopt-staff.py --enforce, когда у админов есть рабочие аккаунты
    projects.write_env(entry, {**projects.read_env(entry), "StaffDirectory__ClientSecret": secret})  # запоминаем: повторная связь не должна менять ключ действующего сервиса
    print("В .env установки (действующий сервис проекта) добавьте и перезапустите его (docker compose up -d auth-service) после adopt-staff.py --apply:")
    print("  AUTH_STAFF_LOGIN=true")
    print(f"  AUTH_STAFF_SERVICE_URL=http://{projects.service_name(staff)}:8080")
    print(f"  AUTH_STAFF_TOKEN_URL={projects.KEYCLOAK_INTERNAL}/realms/{projects.STAFF}/protocol/openid-connect/token")
    print(f"  AUTH_STAFF_CLIENT_ID={entry['code']}-colleagues")
    print(f"  AUTH_STAFF_CLIENT_SECRET={secret}")
    others = [other for other in entries if other["code"] not in (projects.STAFF, entry["code"])]
    for index, other in enumerate([entry] + others):
        print(f"  Installation__Projects__{index}__Code={other['code']}  Installation__Projects__{index}__Name={other['name']}  Installation__Projects__{index}__Url=https://{other['domain']}  # переключатель проектов")


def main():
    parser = argparse.ArgumentParser(description="Добавить проект на установку")
    parser.add_argument("code", help="код проекта (realm): латиница, цифры, дефис; staff — вход сотрудников")
    parser.add_argument("name", help="название проекта")
    parser.add_argument("domain", help="адрес проекта: домен или поддомен (shop.company.com)")
    parser.add_argument("--no-keycloak", action="store_true", help="только реестр и файлы, без realm и связи со входом сотрудников")
    parser.add_argument("--existing", action="store_true",
                        help="действующий проект (realm уже есть и работает на auth-service основного compose.yaml): только в реестр (список проектов, связь со входом сотрудников); "
                             "печатает значения для .env действующего сервиса. Права и роли не трогает — переход админов: adopt-staff.py")
    parser.add_argument("--connect", action="store_true", help="для уже добавленного проекта: доделать связь со входом сотрудников (если staff добавили позже)")
    args = parser.parse_args()

    entries = projects.load()
    if args.connect:
        entry = projects.find(entries, args.code)
        if entry is None or entry["role"] == "Staff" or projects.staff_entry(entries) is None:
            raise SystemExit("--connect: нужен добавленный проект (не staff) и добавленный staff")
        # Действующий проект: режим «управление только через вход сотрудников» включает только adopt-staff.py --enforce, когда у админов есть рабочие аккаунты.
        secret = connect(entry, entries, enforce=not entry.get("external"))
        projects.write_env(entry, {**projects.read_env(entry), "StaffDirectory__ClientSecret": secret})
        projects.render(entries)
        print(f"Проект {args.code} связан со входом сотрудников; применить: scripts/project/compose-all.sh up -d")
        return

    projects.safe_name(args.name)
    problem = projects.validate(args.code, args.domain, entries)
    if problem:
        raise SystemExit(problem)
    if args.existing:
        add_existing(args, entries)
        return
    entry = projects.allocate(entries, args.code, args.name, args.domain)
    bff_secret = token()
    env = {"Keycloak__ClientSecret": bff_secret}
    staff_exists = projects.staff_entry(entries) is not None
    if not args.no_keycloak:
        create_realm(entry, bff_secret)
        if entry["role"] == "Project" and staff_exists:
            env["StaffDirectory__ClientSecret"] = connect(entry, entries)
    elif entry["role"] == "Project" and staff_exists:
        env["StaffDirectory__ClientSecret"] = token()
    entries.append(entry)
    projects.save(entries)
    projects.write_env(entry, env)
    projects.render(entries)

    # Добавили вход сотрудников после проектов: связываем уже добавленные проекты (им нужны связь и ключ).
    if entry["role"] == "Staff":
        for other in entries:
            if other["code"] != projects.STAFF and not args.no_keycloak:
                secret = connect(other, entries, enforce=not other.get("external"))
                projects.write_env(other, {**projects.read_env(other), "StaffDirectory__ClientSecret": secret})
            elif other["code"] != projects.STAFF:
                projects.write_env(other, {**projects.read_env(other), "StaffDirectory__ClientSecret": token()})

    base = projects.projects_dir()
    print(f"Проект «{args.name}» ({args.code}) добавлен: https://{args.domain}, экземпляр {projects.service_name(entry)}, порт {entry['port']}, база {entry['database']}, Redis {entry['redisDb']}")
    print(f"  1. Запуск (и обновление остальных экземпляров с новым списком проектов): scripts/project/compose-all.sh up -d")
    print(f"  2. Прокси и сертификат: {base / args.code / 'nginx.conf'} (certbot certonly --nginx -d {args.domain}); realm в блок Keycloak — {base / 'keycloak-realms.conf'}")
    print(f"  3. Первый админ: " + ("scripts/project/main-admin.py --add <почта> после первичной настройки в браузере" if entry["role"] == "Staff" else "главный админ входит через вход сотрудников; первичная настройка не нужна, если staff уже есть"))


if __name__ == "__main__":
    main()
