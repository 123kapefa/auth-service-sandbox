#!/usr/bin/env python3
"""
Переход действующей установки на вход сотрудников (19.9, ADR 0039): рабочий аккаунт каждому админу проекта, привязка к его нынешнему аккаунту (роли и история сохраняются),
затем права управления у непривязанных аккаунтов снимаются. Обновление не должно ломать работающую установку, поэтому переход — по шагам и с планом:
  scripts/project/adopt-staff.py clickwise --public https://id.company.com --internal http://auth-keycloak:8180
        План (ничего не меняет): кто админ проекта, чей рабочий аккаунт будет создан (по подтверждённой почте или номеру), кого перевести нельзя (нет подтверждённого адреса),
        что снимется на шаге 3.
  scripts/project/adopt-staff.py clickwise --public … --apply [--main-admin owner@company.com …]
        Шаг 1–2: связь проекта со входом сотрудников БЕЗ включения режима (админы работают как раньше), рабочие аккаунты (без пароля: первый вход — код на почту или номер,
        затем настройка второго фактора) и привязка к нынешним аккаунтам; главные админы (--main-admin, можно несколько) — в staff с отметкой. Повторный запуск безопасен.
  scripts/project/adopt-staff.py clickwise --public … --enforce
        Шаг 3: включает режим (права управления — только в сессии через вход сотрудников) и снимает роли с правами управления у непривязанных аккаунтов; снятое пишется в
        файл отката. Не запускается, пока ни один главный админ не настроил второй фактор в staff (то есть не вошёл хотя бы раз): иначе управлять проектом станет некому.
  scripts/project/adopt-staff.py clickwise --public … --rollback adopt-staff-clickwise-….json
        Возвращает снятые роли и выключает режим.
Условия: realm staff создан (add-project.py staff … или create-project.sh staff + setup-staff.py), сервис входа сотрудников запущен. Группы Keycloak с ролями управления скрипт
не меняет — только сообщает (снимите роль у группы вручную). Права управления — users.roles.manage, roles.manage, users.credentials.manage, sign-in.manage, services.manage.
"""
import argparse
import datetime
import json
import re
import subprocess
import sys
import urllib.parse
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from keycloak_admin import Admin  # noqa: E402

HERE = Path(__file__).resolve().parent
PRIVILEGED = {"users.roles.manage", "roles.manage", "users.credentials.manage", "sign-in.manage", "services.manage"}
STAFF = "staff"
ATTRIBUTE = "platform.staff-only-admin"


def contact(user):
    """Адрес рабочего аккаунта: подтверждённая почта, иначе номер (атрибут phone подтверждается кодом при входе или регистрации). (канал, значение) или None."""
    email = (user.get("email") or "").strip().lower()
    if email and user.get("emailVerified"):
        return "email", email
    phone = ((user.get("attributes") or {}).get("phone") or [""])[0]
    digits = re.sub(r"\D", "", phone)
    if digits:
        return "phone", ("7" + digits[1:] if len(digits) == 11 and digits[0] == "8" else digits)
    return None


def effective_permissions(admin, client, role_name, seen=None):
    """Права управления в составе роли (с вложенными ролями приложения). Права распознаются по имени: список фиксирован (PRIVILEGED)."""
    seen = seen if seen is not None else set()
    if role_name in seen:
        return set()
    seen.add(role_name)
    found = set()
    for child in admin.call("GET", f"/clients/{client['id']}/roles/{urllib.parse.quote(role_name)}/composites") or []:
        if child["name"] in PRIVILEGED:
            found.add(child["name"])
        elif child.get("clientRole") and child.get("containerId") == client["id"]:
            found |= effective_permissions(admin, client, child["name"], seen)
    return found


def management_roles(admin):
    """(клиент, роль) — роли (режимы) приложений, в составе которых есть право управления."""
    out = []
    for client in admin.call("GET", "/clients?max=500"):
        for role in admin.call("GET", f"/clients/{client['id']}/roles?max=500") or []:
            if (role.get("attributes") or {}).get("kind") == ["permission"]:
                continue
            if effective_permissions(admin, client, role["name"]) & PRIVILEGED:
                out.append((client, role["name"]))
    return out


def holders(admin, roles):
    """Люди с этими ролями напрямую: {id: (пользователь, [(клиент, роль)…])}. Группы — отдельным списком."""
    people, groups = {}, set()
    for client, role in roles:
        base = f"/clients/{client['id']}/roles/{urllib.parse.quote(role)}"
        for user in admin.call("GET", f"{base}/users?first=0&max=1000") or []:
            people.setdefault(user["id"], (user, []))[1].append((client["clientId"], role))
        for group in admin.call("GET", f"{base}/groups?first=0&max=1000") or []:
            groups.add(f"{group['name']} ({client['clientId']}/{role})")
    return people, sorted(groups)


def linked(admin, user_id):
    return any(link["identityProvider"] == STAFF for link in admin.call("GET", f"/users/{user_id}/federated-identity") or [])


def ensure_staff_account(staff, kind, value):
    """Рабочий аккаунт на адрес: найти или создать (без пароля, как в colleague-accounts). (id, логин, создан)."""
    found = staff.call("GET", f"/users?username={urllib.parse.quote(value)}&exact=true")
    if not found and kind == "email":
        # По почте — только у подтверждённой: чужой неподтверждённый адрес в рабочем аккаунте не должен подхватывать привязку админа проекта.
        found = [user for user in staff.call("GET", f"/users?email={urllib.parse.quote(value)}&exact=true") or [] if user.get("emailVerified")]
    if found:
        return found[0]["id"], found[0]["username"], False
    body = {"username": value, "enabled": True}
    if kind == "email":
        body["email"] = value
        body["emailVerified"] = False
    else:
        body["attributes"] = {"phone": [f"+{value}"]}
    staff.call("POST", "/users", body)
    created = staff.call("GET", f"/users?username={urllib.parse.quote(value)}&exact=true")[0]
    return created["id"], created["username"], True


def main():
    parser = argparse.ArgumentParser(description="Переход действующей установки на вход сотрудников (ADR 0039)")
    parser.add_argument("project", help="realm действующего проекта")
    parser.add_argument("--public", required=True, help="адрес Keycloak для браузера")
    parser.add_argument("--internal", help="адрес Keycloak для запросов между realm (по умолчанию --public)")
    parser.add_argument("--staff-realm", default=STAFF)
    parser.add_argument("--apply", action="store_true", help="шаги 1–2: связь без режима, рабочие аккаунты и привязка")
    parser.add_argument("--main-admin", action="append", default=[], metavar="ПОЧТА_ИЛИ_НОМЕР", help="сделать главным админом (с --apply; можно несколько)")
    parser.add_argument("--enforce", action="store_true", help="шаг 3: включить режим и снять права управления у непривязанных")
    parser.add_argument("--rollback", metavar="ФАЙЛ", help="вернуть снятое шагом 3 и выключить режим")
    args = parser.parse_args()

    project, staff = Admin(args.project), Admin(args.staff_realm)
    for admin in (project, staff):
        if not admin.client("auth-api"):
            raise SystemExit(f"Realm {admin.realm} не из шаблона проекта (нет клиента auth-api); для staff — add-project.py staff … или create-project.sh + setup-staff.py")

    if args.rollback:
        data = json.loads(Path(args.rollback).read_text(encoding="utf-8"))
        for item in data["removed"]:
            client = project.client(item["client"])
            role = project.role(client["id"], item["role"])
            project.call("POST", f"/users/{item['user']}/role-mappings/clients/{client['id']}", [role])
        realm = project.call("GET", "")
        attributes = dict(realm.get("attributes") or {})
        attributes[ATTRIBUTE] = data.get("attributeBefore") or "false"
        project.call("PUT", "", {"attributes": attributes})
        print(f"Возвращено ролей: {len(data['removed'])}; режим «управление только через вход сотрудников»: {attributes[ATTRIBUTE]}")
        return

    roles = management_roles(project)
    people, groups = holders(project, roles)
    plan = []
    for user_id, (user, held) in sorted(people.items(), key=lambda item: item[1][0].get("username", "")):
        plan.append({"user": user, "roles": held, "contact": contact(user), "linked": linked(project, user_id)})

    if not args.apply and not args.enforce:
        print(f"Проект {args.project}: роли с правами управления — " + (", ".join(f"{c['clientId']}/{r}" for c, r in roles) or "нет"))
        print(f"Админов проекта (роль выдана напрямую): {len(plan)}")
        for item in plan:
            kind_value = item["contact"]
            state = "уже привязан к входу сотрудников" if item["linked"] else (f"будет создан рабочий аккаунт на {kind_value[0]} {kind_value[1]}" if kind_value else "НЕЛЬЗЯ перевести: нет подтверждённой почты и номера")
            print(f"  - {item['user'].get('username')}: {', '.join(f'{c}/{r}' for c, r in item['roles'])} — {state}")
        if groups:
            print("Группы с ролями управления (скрипт их не меняет, снимите роль у группы вручную перед шагом 3): " + "; ".join(groups))
        stuck = [i for i in plan if not i["linked"] and not i["contact"]]
        if stuck:
            print(f"ВНИМАНИЕ: {len(stuck)} админов без подтверждённого адреса. Пока им нечего привязать, шаг 3 снимет у них права управления: добавьте им подтверждённую почту или номер.")
        print("Дальше: --apply (создаёт аккаунты и привязку, права не трогает), затем главный админ входит через staff, затем --enforce.")
        return

    if args.apply:
        public = args.public.rstrip("/")
        internal = (args.internal or args.public).rstrip("/")
        linked_run = subprocess.run([str(HERE / "link-staff.py"), args.project, "--staff-realm", args.staff_realm, "--public", public, "--internal", internal, "--no-enforce"],
                                    capture_output=True, text=True, check=False)
        if linked_run.returncode:
            sys.stderr.write(linked_run.stdout + linked_run.stderr)
            raise SystemExit("Связь со входом сотрудников не создана (link-staff.py): см. сообщение выше")
        created = bound = skipped = 0
        for item in plan:
            if item["linked"]:
                continue
            if not item["contact"]:
                skipped += 1
                print(f"  пропущен {item['user'].get('username')}: нет подтверждённого адреса")
                continue
            staff_id, login, new = ensure_staff_account(staff, *item["contact"])
            created += new
            project.call("POST", f"/users/{item['user']['id']}/federated-identity/{STAFF}", {"identityProvider": STAFF, "userId": staff_id, "userName": login})
            bound += 1
        for who in args.main_admin:
            subprocess.run([str(HERE / "main-admin.py"), "--realm", args.staff_realm, "--add", who], check=True)
        print(f"Готово: рабочих аккаунтов создано {created}, привязок {bound}, пропущено {skipped}. Режим «управление только через вход сотрудников» НЕ включён — админы работают как раньше.")
        return

    # --enforce
    mains = staff.call("GET", "/users?q=main_admin:true&max=100") or []
    ready = [m for m in mains if m.get("enabled", True) and any(c.get("type") == "otp" for c in staff.call("GET", f"/users/{m['id']}/credentials") or [])]
    if not ready:
        raise SystemExit("Нет главного админа с настроенным вторым фактором в staff: пусть войдёт через вход сотрудников и настроит его (иначе управлять проектом станет некому). "
                         "Главного назначают так: --apply --main-admin <почта или номер>")
    removed = []
    for item in plan:
        if item["linked"]:
            continue
        for client_id, role in item["roles"]:
            client = project.client(client_id)
            project.call("DELETE", f"/users/{item['user']['id']}/role-mappings/clients/{client['id']}", [project.role(client["id"], role)])
            removed.append({"user": item["user"]["id"], "username": item["user"].get("username"), "client": client_id, "role": role})
        project.call("POST", f"/users/{item['user']['id']}/logout")
    realm = project.call("GET", "")
    attributes = dict(realm.get("attributes") or {})
    before = attributes.get(ATTRIBUTE)
    attributes[ATTRIBUTE] = "true"
    project.call("PUT", "", {"attributes": attributes})
    stamp = datetime.datetime.now(datetime.timezone.utc).strftime("%Y%m%d-%H%M%S")
    path = Path(f"adopt-staff-{args.project}-{stamp}.json")
    path.write_text(json.dumps({"project": args.project, "attributeBefore": before, "removed": removed}, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"Режим включён. Снято ролей у непривязанных аккаунтов: {len(removed)}. Файл отката: {path} (adopt-staff.py {args.project} --public … --rollback {path})")


if __name__ == "__main__":
    main()
