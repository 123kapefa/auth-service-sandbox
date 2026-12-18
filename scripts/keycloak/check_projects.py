#!/usr/bin/env python3
"""
Проверка «несколько проектов на одной установке» (19.8, ADR 0039). Запускает check-projects.sh.
Часть 1 (всегда): add-project.py --no-keycloak во временном каталоге установки (staff, shop, crm): реестр (порты, базы Redis, базы данных — разные), файлы экземпляров
(compose.yaml, nginx.conf), секреты (env, права 600, разные), docker compose config с основным compose.yaml, повторная сборка ничего не меняет, отказы (повторный код и домен,
домен с путём, служебный код master).
Часть 2 (CHECK_PROJECTS_KEYCLOAK=1, Keycloak по KC; создаёт и удаляет realm staff, check-shop, check-crm): add-project.py по-настоящему — realm, связь со входом сотрудников, ключ
«создать приглашение коллеги» (токен ключа несёт ровно это право и адресат auth-api), проект не видит людей соседа.
"""
import importlib.util
import json
import os
import shutil
import stat
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "scripts/project"))
PASS = FAIL = 0


def check(name, got, want=True):
    global PASS, FAIL
    if got == want:
        PASS += 1
        print(f"  \033[32m✓\033[0m {name}")
    else:
        FAIL += 1
        print(f"  \033[31m✗\033[0m {name} (ожидали {want!r}, получили {got!r})")


def add(directory, *args, **env):
    return subprocess.run([sys.executable, str(ROOT / "scripts/project/add-project.py"), *args], capture_output=True, text=True,
                          env={**os.environ, "AUTH_DIR": str(directory), **env}, check=False)


def tree_hash(directory):
    return {str(path.relative_to(directory)): path.read_text(encoding="utf-8") for path in sorted(directory.rglob("*")) if path.is_file() and path.name != "env"}


def part_files():
    print("1. Реестр и файлы экземпляров")
    work = Path(tempfile.mkdtemp(prefix="auth-projects-"))
    try:
        shutil.copy(ROOT / "deploy/compose.yaml", work / "compose.yaml")
        (work / ".env").write_text("\n".join([
            "AUTH_VERSION=0.5.0", "AUTH_KEYCLOAK_URL=https://id.company.com", "AUTH_KEYCLOAK_ADMIN_PASSWORD=x", "AUTH_KEYCLOAK_DB_PASSWORD=x", "AUTH_DB_PASSWORD=x",
            "AUTH_REALM=shop", "AUTH_BFF_CLIENT_SECRET=x", "AUTH_ALLOWED_HOSTS=a;localhost", "AUTH_RETURN_ORIGIN=https://x", "AUTH_DATA_PROTECTION_CERT=abc"]) + "\n", encoding="utf-8")
        for code, name, domain in (("staff", "Сотрудники", "admin.company.com"), ("shop", "Магазин", "shop.company.com"), ("crm", "CRM", "crm.company.com")):
            check(f"проект {code} добавлен", add(work, code, name, domain, "--no-keycloak").returncode, 0)
        registry = json.loads((work / "projects/registry.json").read_text(encoding="utf-8"))
        check("порты, базы Redis и базы данных — у каждого свои", [len({e[key] for e in registry}) for key in ("port", "redisDb", "database")], [3, 3, 3])
        check("Redis 0 остаётся прежнему единственному проекту", min(e["redisDb"] for e in registry) >= 1, True)
        shop = (work / "projects/shop/compose.yaml").read_text(encoding="utf-8")
        check("экземпляр shop смотрит на свою базу и свой realm", ("Database=auth_service_shop" in shop, "/realms/shop" in shop, "defaultDatabase=2" in shop), (True, True, True))
        check("в экземпляре shop нет базы, realm и секретов соседа", ("auth_service_crm" in shop, "/realms/crm" in shop, "crm-colleagues" in shop), (False, False, False))
        check("shop знает, что вход через staff, и список проектов для переключателя", ("Installation__StaffLogin" in shop, "Installation__Projects__1__Code: crm" in shop), (True, True))
        check("в проекте со входом сотрудников первичная настройка выключена, у staff — нет (20.11)", ('FirstSetup__Enabled: "false"' in shop, "FirstSetup__Enabled" in (work / "projects/staff/compose.yaml").read_text(encoding="utf-8")), (True, False))
        staff = (work / "projects/staff/compose.yaml").read_text(encoding="utf-8")
        check("экземпляр staff: роль Staff, возврат в админку, свой хост для запросов проектов", ("Installation__Role: Staff" in staff, "ReturnUrls__Default: ${AUTH_RETURN_DEFAULT_STAFF:-/admin/}" in staff, "auth-service-staff" in staff.split("AllowedHosts")[1].splitlines()[0]), (True, True, True))
        secrets = {code: (work / f"projects/{code}/env").read_text(encoding="utf-8") for code in ("staff", "shop", "crm")}
        check("секреты — в файлах с правами 600", {stat.S_IMODE((work / f"projects/{code}/env").stat().st_mode) for code in secrets}, {0o600})
        check("секреты проектов разные", len({line for text in secrets.values() for line in text.splitlines() if "ClientSecret" in line}), 5)
        check("env не попадает в git (.gitignore)", "*/env" in (work / "projects/.gitignore").read_text(encoding="utf-8"), True)
        nginx = (work / "projects/shop/nginx.conf").read_text(encoding="utf-8")
        check("nginx: домен проекта и порт его экземпляра", ("server_name shop.company.com;" in nginx, "proxy_pass http://127.0.0.1:8101;" in nginx), (True, True))
        realms = (work / "projects/keycloak-realms.conf").read_text(encoding="utf-8")
        check("в блок Keycloak попадают realm всех проектов (по сегментам, без префикса-обхода)", all(f"location = /realms/{c} " in realms for c in ("staff", "shop", "crm")), True)

        caddy = (work / "projects/shop/Caddyfile").read_text(encoding="utf-8")
        check("Caddy: блок домена проекта и экземпляр по имени в сети compose (20.10)", ("shop.company.com {" in caddy, "reverse_proxy auth-service-shop:8080" in caddy), (True, True))
        caddy_realms = (work / "projects/keycloak-realms.caddy").read_text(encoding="utf-8")
        check("Caddy: realm всех проектов в одном матчере, без префикса-обхода", all(f"/realms/{c} /realms/{c}/*" in caddy_realms for c in ("staff", "shop", "crm")) and "/realms/shop*" not in caddy_realms, True)
        import projects as projects_module
        sample = [
            {"code": "staff", "name": "Сотрудники", "domain": "admin.company.com", "role": "Staff"},
            {"code": "old", "name": "Старый $ проект", "domain": "old.company.com", "role": "Project", "external": True},
            {"code": "shop", "name": "Магазин", "domain": "shop.company.com", "role": "Project"},
        ]
        listing = projects_module.render_installation_projects(sample)
        check("список проектов для действующего сервиса: без staff, $ экранирован (env_file), домены https (20.10)",
              ("Installation__Projects__0__Code=old" in listing, "Installation__Projects__1__Code=shop" in listing, "Installation__Projects__0__Name=Старый $$ проект" in listing, "staff" in listing.split("# ", 1)[-1].split("\n", 1)[-1]), (True, True, True, False))
        check("нет действующего проекта — списка нет", projects_module.render_installation_projects([sample[0], sample[2]]), "")

        compose = subprocess.run([str(ROOT / "scripts/project/compose-all.sh"), "config", "--services"], capture_output=True, text=True, env={**os.environ, "AUTH_DIR": str(work)}, check=False)
        services = set(compose.stdout.split())
        check("docker compose собирает основной файл и файлы проектов", {"auth-service-staff", "auth-service-shop", "auth-service-crm", "auth-migrator-shop", "auth-keycloak"} <= services, True)

        before = tree_hash(work / "projects")
        subprocess.run([sys.executable, str(ROOT / "scripts/project/projects.py"), "render"], env={**os.environ, "AUTH_DIR": str(work)}, check=True, capture_output=True)
        check("повторная сборка файлов ничего не меняет", tree_hash(work / "projects"), before)

        check("тот же код отказан", add(work, "shop", "Другой", "other.company.com", "--no-keycloak").returncode != 0, True)
        check("тот же домен отказан", add(work, "other", "Другой", "shop.company.com", "--no-keycloak").returncode != 0, True)
        check("путь на общем домене отказан", add(work, "other", "Другой", "company.com/other", "--no-keycloak").returncode != 0, True)
        check("служебный код master отказан", add(work, "master", "Другой", "m.company.com", "--no-keycloak").returncode != 0, True)
        check("кириллица и верхний регистр в коде отказаны", add(work, "Магазин", "Другой", "m2.company.com", "--no-keycloak").returncode != 0, True)
        check("после отказов реестр прежний", len(json.loads((work / "projects/registry.json").read_text(encoding="utf-8"))), 3)

        # Смена домена (20.9): сначала план (ничего не пишет), потом изменение, старого домена нигде не остаётся.
        def change(*args):
            return subprocess.run([sys.executable, str(ROOT / "scripts/project/change-domain.py"), *args], capture_output=True, text=True,
                                  env={**os.environ, "AUTH_DIR": str(work)}, check=False)

        before_plan = tree_hash(work)
        plan = change("shop", "shop.new-company.com", "--no-keycloak")
        check("смена домена: без --apply ничего не пишется", (plan.returncode, tree_hash(work)), (0, before_plan))
        check("смена домена: домен занят другим проектом отказан", change("shop", "crm.company.com", "--no-keycloak").returncode != 0, True)
        check("смена домена: домен с путём отказан", change("shop", "company.com/shop", "--no-keycloak").returncode != 0, True)
        check("смена домена: неизвестный проект отказан", change("nope", "x.company.com", "--no-keycloak").returncode != 0, True)
        changed = change("shop", "shop.new-company.com", "--no-keycloak", "--apply")
        check("смена домена: применено, старого домена не осталось", (changed.returncode, "нигде не найден" in changed.stdout), (0, True))
        registry = {entry["code"]: entry["domain"] for entry in json.loads((work / "projects/registry.json").read_text(encoding="utf-8"))}
        check("смена домена: в реестре новый домен, у соседей прежние", registry, {"staff": "admin.company.com", "shop": "shop.new-company.com", "crm": "crm.company.com"})
        shop_files = {name: (work / "projects/shop" / name).read_text(encoding="utf-8") for name in ("compose.yaml", "nginx.conf", "Caddyfile")}
        check("смена домена: compose, nginx и Caddyfile экземпляра — на новом домене",
              ["shop.new-company.com" in text and "shop.company.com" not in text for text in shop_files.values()], [True, True, True])
        staff_compose = (work / "projects/staff/compose.yaml").read_text(encoding="utf-8")
        check("смена домена: переключатель проектов у staff показывает новый адрес", ("https://shop.new-company.com" in staff_compose, "https://shop.company.com" in staff_compose), (True, False))
        check("смена домена: соседний проект и его файлы не тронуты", "crm.company.com" in (work / "projects/crm/nginx.conf").read_text(encoding="utf-8"), True)
        check("смена домена: повторная проверка «старого не осталось»", change("shop", "shop.new-company.com", "--verify-only", "--old", "shop.company.com", "--no-keycloak").returncode, 0)
        leftover = change("shop", "shop.new-company.com", "--verify-only", "--old", "crm.company.com", "--no-keycloak")
        check("смена домена: остатки домена находятся и печатаются без содержимого строк", (leftover.returncode, "осталось: projects/crm/nginx.conf" in leftover.stdout), (1, True))
        env_before = (work / ".env").read_text(encoding="utf-8")
        (work / ".env").write_text(env_before + "AUTH_SOMETHING=https://shop.company.com\n", encoding="utf-8")
        stale = change("shop", "shop.new-company.com", "--verify-only", "--old", "shop.company.com", "--no-keycloak")
        check("смена домена: остаток в .env находится по номеру строки, без содержимого", (stale.returncode, "осталось: .env:" in stale.stdout, "https://shop" in stale.stdout), (1, True, False))
        (work / ".env").write_text(env_before, encoding="utf-8")

        spec = importlib.util.spec_from_file_location("change_domain", ROOT / "scripts/project/change-domain.py")
        change_module = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(change_module)
        old, new = "shop.company.com", "shop.new.com"
        check("граница домена: целиком, с портом, в адресе и в списке — меняется",
              [change_module.replace_domain(text, old, new) for text in ("https://shop.company.com/*", "shop.company.com;localhost", "https://shop.company.com:8443/x", "SHOP.COMPANY.COM")],
              ["https://shop.new.com/*", "shop.new.com;localhost", "https://shop.new.com:8443/x", "shop.new.com"])
        check("граница домена: поддомен, продолжение имени и более длинный адрес — не трогаются",
              [change_module.replace_domain(text, old, new) for text in ("https://api.shop.company.com/", "https://shop.company.com.evil.com/", "myshop.company.com", "shop.company.com-x")],
              ["https://api.shop.company.com/", "https://shop.company.com.evil.com/", "myshop.company.com", "shop.company.com-x"])
        replaced, count = change_module.replace_in({"redirectUris": ["https://shop.company.com/auth/callback"], "attributes": {"post.logout.redirect.uris": "https://shop.company.com/*##https://other.com/*"}, "n": 1}, old, new)
        check("замена в клиенте Keycloak: во вложенных значениях, структура сохранена", (count, replaced["attributes"]["post.logout.redirect.uris"], replaced["n"]),
              (2, "https://shop.new.com/*##https://other.com/*", 1))
    finally:
        shutil.rmtree(work, ignore_errors=True)


def part_keycloak():
    from keycloak_admin import Admin, KC, master_token  # noqa: E402

    print("2. Keycloak: realm, связь со входом сотрудников, ключ приглашения коллег")
    work = Path(tempfile.mkdtemp(prefix="auth-projects-kc-"))
    master = master_token()
    codes = ("staff", "check-shop", "check-crm", "check-old")

    def clean():
        import urllib.request
        for code in codes:
            request = urllib.request.Request(f"{KC}/admin/realms/{code}", method="DELETE", headers={"Authorization": f"Bearer {master}"})
            try:
                urllib.request.urlopen(request)
            except Exception:
                pass

    clean()
    try:
        shutil.copy(ROOT / "deploy/compose.yaml", work / "compose.yaml")
        env = {"AUTH_KEYCLOAK_URL": KC, "AUTH_KEYCLOAK_INTERNAL": KC, "DEV": "1"}
        check("staff добавлен", add(work, "staff", "Сотрудники", "admin.company.test", **env).returncode, 0)
        shop = add(work, "check-shop", "Магазин", "shop.company.test", **env)
        check("проект добавлен одной командой", shop.returncode, 0)
        if shop.returncode:
            print(shop.stdout, shop.stderr)
        check("второй проект добавлен", add(work, "check-crm", "CRM", "crm.company.test", **env).returncode, 0)
        admin = {code: Admin(code, master) for code in codes[:3]}
        check("realm всех трёх есть и у проектов есть клиенты шаблона", all(admin[c].client("auth-api") and admin[c].client("auth-bff") for c in codes[:3]), True)
        idp = admin["check-shop"].call("GET", "/identity-provider/instances/staff")
        check("проект связан со входом сотрудников (passMaxAge, FORCE)", (idp["config"].get("passMaxAge"), idp["config"].get("syncMode")), ("true", "FORCE"))
        check("у проекта нет чужих провайдеров (crm не связан с shop)", [i["alias"] for i in admin["check-shop"].call("GET", "/identity-provider/instances")], ["staff"])
        secret = (work / "projects/check-shop/env").read_text(encoding="utf-8").split("StaffDirectory__ClientSecret=")[1].split()[0]
        import urllib.parse, urllib.request, base64
        body = urllib.parse.urlencode({"grant_type": "client_credentials", "client_id": "check-shop-colleagues", "client_secret": secret}).encode()
        with urllib.request.urlopen(f"{KC}/realms/staff/protocol/openid-connect/token", body) as response:
            access = json.load(response)["access_token"]
        payload = json.loads(base64.urlsafe_b64decode(access.split(".")[1] + "==="))
        check("токен ключа проекта: только право «создать приглашение коллеги»", payload.get("permissions"), ["service.colleagues.invite"])
        aud = payload.get("aud")
        check("токен ключа адресован сервису входа сотрудников", "auth-api" in (aud if isinstance(aud, list) else [aud]), True)
        # Действующий проект (ревью 19.9): вносится в реестр без экземпляра, режим «управление только через staff» не включается, повторная связь не меняет ключ.
        sys.path.insert(0, str(ROOT / "scripts/keycloak"))
        import check_staff_login as legacy
        legacy.create_realm(master, "check-old", "Действующий", 8093)
        existing = add(work, "check-old", "Действующий", "old.company.test", "--existing", **env)
        check("действующий проект внесён в реестр (--existing)", existing.returncode, 0)
        if existing.returncode:
            print(existing.stdout, existing.stderr)
        old_realm = Admin("check-old", master).call("GET", "")
        check("режим «управление только через staff» у действующего проекта НЕ включён", (old_realm.get("attributes") or {}).get("platform.staff-only-admin"), None)
        check("экземпляр и прокси действующему проекту не пишутся", (work / "projects/check-old/compose.yaml").exists(), False)
        first = (work / "projects/check-old/env").read_text(encoding="utf-8")
        again = add(work, "check-old", "Действующий", "old.company.test", "--connect", **env)
        check("повторная связь (--connect) проходит и не меняет ключ действующего сервиса", (again.returncode, (work / "projects/check-old/env").read_text(encoding="utf-8")), (0, first))
        check("и режим по-прежнему не включён", (Admin("check-old", master).call("GET", "").get("attributes") or {}).get("platform.staff-only-admin"), None)
        # Проект не видит людей соседа: человек из shop не находится в crm.
        admin["check-shop"].call("POST", "/users", {"username": "only-in-shop", "enabled": True})
        check("человек одного проекта не виден в другом", (len(admin["check-shop"].call("GET", "/users?username=only-in-shop&exact=true")), len(admin["check-crm"].call("GET", "/users?username=only-in-shop&exact=true"))), (1, 0))
    finally:
        clean()
        shutil.rmtree(work, ignore_errors=True)


def main():
    part_files()
    if os.environ.get("CHECK_PROJECTS_KEYCLOAK") == "1":
        part_keycloak()
    print(f"\nПройдено: {PASS}, не пройдено: {FAIL}")
    sys.exit(1 if FAIL else 0)


if __name__ == "__main__":
    main()
