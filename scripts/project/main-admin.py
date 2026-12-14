#!/usr/bin/env python3
"""
Главные админы установки (19.3, ADR 0039): посмотреть, назначить, снять и передать. Только на сервере (мастер-админка Keycloak): из админки сервиса отметку
не поставить и не снять — главный админ защищён тем, что его нельзя ограничить через сервис. Главный админ — рабочий аккаунт в realm staff с отметкой
main_admin=true; проекты признают его админом проекта при каждом входе сотрудников. Роль admin в приложении сервиса входа staff выдаётся вместе с отметкой:
по ней сервис входа сотрудников пускает человека в свою админку. Главных может быть сколько угодно, друг друга они не ограничивают.
  scripts/project/main-admin.py --status
  scripts/project/main-admin.py --add boss@company.com
  scripts/project/main-admin.py --remove boss@company.com        # последнего главного без --force не снимет
  scripts/project/main-admin.py --transfer-to new@company.com    # новый становится единственным главным, остальные перестают быть главными
Человека указывают логином (почта или номер цифрами), любым видом номера, почтой или id. Рабочий аккаунт должен уже быть создан (первичная настройка или
приглашение коллеги). При снятии сессии человека в staff завершаются, а значит и во всех проектах (back-channel logout): роль админа проекта уходит сразу,
а не через срок токена.
"""
import argparse
import importlib.util
import os

from keycloak_admin import Admin

ATTRIBUTE = "main_admin"
TRUE = "true"
ADMIN_ROLE = "admin"


def _owner_module():
    spec = importlib.util.spec_from_file_location("owner", os.path.join(os.path.dirname(os.path.abspath(__file__)), "owner.py"))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def is_main(user):
    return (user.get("attributes") or {}).get(ATTRIBUTE) == [TRUE]


def main_admins(admin):
    return [user for user in admin.call("GET", f"/users?q={ATTRIBUTE}:{TRUE}&max=1000") or [] if is_main(user)]


def set_main(admin, client, user, main):
    """Отметка и роль вместе. Отметка читается и пишется целиком (PUT заменяет атрибуты): остальные не теряются."""
    full = admin.call("GET", f"/users/{user['id']}")
    attributes = dict(full.get("attributes") or {})
    if main:
        attributes[ATTRIBUTE] = [TRUE]
    else:
        attributes.pop(ATTRIBUTE, None)
    full["attributes"] = attributes
    admin.call("PUT", f"/users/{user['id']}", full)
    role = admin.role(client["id"], ADMIN_ROLE)
    mapping = f"/users/{user['id']}/role-mappings/clients/{client['id']}"
    admin.call("POST" if main else "DELETE", mapping, [role])
    if not main:
        admin.call("POST", f"/users/{user['id']}/logout")


def label(user):
    return f"{user['username']} (id {user['id']})"


def main():
    parser = argparse.ArgumentParser(description="Главные админы установки (ADR 0039)")
    parser.add_argument("--realm", default="staff", help="realm входа сотрудников (по умолчанию staff)")
    parser.add_argument("--client", default="auth-api", help="приложение сервиса входа сотрудников (по умолчанию auth-api)")
    parser.add_argument("--force", action="store_true", help="разрешить снять последнего главного админа")
    group = parser.add_mutually_exclusive_group(required=True)
    group.add_argument("--status", action="store_true", help="показать главных админов")
    group.add_argument("--add", metavar="ЧЕЛОВЕК", help="назначить главным админом")
    group.add_argument("--remove", metavar="ЧЕЛОВЕК", help="снять отметку главного админа")
    group.add_argument("--transfer-to", metavar="ЧЕЛОВЕК", help="передать: он единственный главный, остальные — нет")
    args = parser.parse_args()

    admin = Admin(args.realm)
    client = admin.client(args.client)
    if client is None:
        raise SystemExit(f"В realm {args.realm} нет приложения {args.client}: это не вход сотрудников (создайте его через create-project.sh и setup-staff.py)")

    current = main_admins(admin)
    if args.status:
        print("Главные админы: " + (", ".join(label(user) for user in current) or "нет"))
        return

    find_user = _owner_module().find_user
    who = args.add or args.remove or args.transfer_to
    user = find_user(admin, who)
    if user is None:
        raise SystemExit(f"Рабочего аккаунта «{who}» в realm {args.realm} нет: сначала он должен быть создан (приглашение коллеги или первичная настройка)")

    if args.add or args.transfer_to:
        if not user.get("enabled", True):
            raise SystemExit(f"{label(user)} заблокирован: главным админом можно назначить только действующий аккаунт")
        set_main(admin, client, user, True)  # сначала новый: при сбое главных больше, а не меньше
        print(f"Главный админ: {label(user)}")
        if args.transfer_to:
            for other in current:
                if other["id"] != user["id"]:
                    set_main(admin, client, other, False)
                    print(f"Больше не главный: {label(other)}")
        return

    if not is_main(user):
        print(f"{label(user)} не главный админ")
        return
    if len(current) <= 1 and not args.force:
        raise SystemExit("Это последний главный админ: без него в проектах не останется общих админов. Назначьте другого (--add) или передайте (--transfer-to); --force снимает всё равно")
    set_main(admin, client, user, False)
    print(f"Больше не главный: {label(user)} (сессии завершены)")


if __name__ == "__main__":
    main()
