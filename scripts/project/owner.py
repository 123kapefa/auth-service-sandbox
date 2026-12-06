#!/usr/bin/env python3
"""
Защищённый владелец проекта (16.1.1, ADR 0035): посмотреть, поставить, снять защиту и передать владение. Только на сервере (мастер-админка Keycloak): из админки сервиса
метку не изменить — в этом и смысл защиты. Админ проекта — тот, у кого есть роль admin в приложении сервиса входа (auth-api; в песочнице sandbox-api — --client).
Человека указывают логином (номер цифрами или почта), любым видом номера (+7 999…), почтой или id.
  scripts/project/owner.py clickwise --status
  scripts/project/owner.py clickwise --unprotect owner@example.com      # владелец уходит или нужно удалить его аккаунт
  scripts/project/owner.py clickwise --protect owner@example.com        # поставить защиту (например, первому админу, созданному add-admin.py)
  scripts/project/owner.py clickwise --transfer-to second@example.com   # защита переходит к другому админу: у прежнего владельца снимается, у него ставится
Защита ставится только админу проекта. Скрипт ничего больше не меняет в аккаунтах.
"""
import argparse
import re
import urllib.parse

from keycloak_admin import Admin

ATTRIBUTE = "platform.owner"
PROTECTED = "protected"
ADMIN_ROLE = "admin"


def find_user(admin, who):
    """Человек по id, логину (номер цифрами или почта) или номеру в любом виде."""
    if re.fullmatch(r"[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}", who):
        return admin.call("GET", f"/users/{who}", ok=(404,))
    candidates = [who.strip().lower()]
    digits = re.sub(r"\D", "", who)
    if digits and re.fullmatch(r"[+\d\s()\-]+", who.strip()):
        if len(digits) == 11 and digits[0] == "8":
            digits = "7" + digits[1:]
        elif len(digits) == 10:
            digits = "7" + digits
        candidates.append(digits)
    for candidate in candidates:
        found = admin.call("GET", f"/users?username={urllib.parse.quote(candidate)}&exact=true")
        if found:
            return found[0]
    found = admin.call("GET", f"/users?email={urllib.parse.quote(who.strip().lower())}&exact=true")
    return found[0] if found else None


def admins(admin, client_id):
    """Люди с ролью admin проекта (прямая выдача — так их выдают add-admin.py и первичная настройка)."""
    client = admin.client(client_id)
    if client is None:
        raise SystemExit(f"В проекте {admin.realm} нет приложения {client_id}: укажите его через --client")
    return admin.call("GET", f"/clients/{client['id']}/roles/{ADMIN_ROLE}/users?first=0&max=1000") or []


def protected_owners(admin):
    return admin.call("GET", f"/users?q={urllib.parse.quote(ATTRIBUTE)}:{PROTECTED}&max=100") or []


def set_protection(admin, user, protect):
    """Атрибут читается и пишется целиком (PUT заменяет атрибуты): остальные не теряются."""
    full = admin.call("GET", f"/users/{user['id']}")
    attributes = dict(full.get("attributes") or {})
    if protect:
        attributes[ATTRIBUTE] = [PROTECTED]
    else:
        attributes.pop(ATTRIBUTE, None)
    full["attributes"] = attributes
    admin.call("PUT", f"/users/{user['id']}", full)


def label(user):
    return f"{user['username']} (id {user['id']})"


def main():
    parser = argparse.ArgumentParser(description="Защищённый владелец проекта (ADR 0035)")
    parser.add_argument("realm", help="код проекта")
    parser.add_argument("--client", default="auth-api", help="приложение сервиса входа (по умолчанию auth-api)")
    group = parser.add_mutually_exclusive_group(required=True)
    group.add_argument("--status", action="store_true", help="показать защищённых владельцев и админов проекта")
    group.add_argument("--unprotect", metavar="ЧЕЛОВЕК", help="снять защиту")
    group.add_argument("--protect", metavar="ЧЕЛОВЕК", help="поставить защиту админу проекта")
    group.add_argument("--transfer-to", metavar="ЧЕЛОВЕК", help="передать владение: защита переходит к этому админу проекта")
    args = parser.parse_args()
    admin = Admin(args.realm)

    if args.status:
        owners = protected_owners(admin)
        print("Защищённые владельцы: " + (", ".join(label(user) for user in owners) or "нет"))
        print("Админы проекта: " + (", ".join(label(user) for user in admins(admin, args.client)) or "нет"))
        return

    who = args.unprotect or args.protect or args.transfer_to
    user = find_user(admin, who)
    if user is None:
        raise SystemExit(f"Человека «{who}» в проекте {args.realm} нет")

    if args.unprotect:
        if (user.get("attributes") or {}).get(ATTRIBUTE) != [PROTECTED]:
            print(f"У {label(user)} защиты нет")
            return
        set_protection(admin, user, False)
        print(f"Защита снята: {label(user)}")
        return

    if user["id"] not in {candidate["id"] for candidate in admins(admin, args.client)}:
        raise SystemExit(f"{label(user)} — не админ проекта (нет роли {ADMIN_ROLE} в {args.client}): защита ставится только админу")

    if args.protect:
        set_protection(admin, user, True)
        print(f"Защита поставлена: {label(user)}")
        return

    # передача: сначала у нового (если сбой посередине — защищены оба, а не никто), потом у прежних
    previous = [owner for owner in protected_owners(admin) if owner["id"] != user["id"]]
    set_protection(admin, user, True)
    for owner in previous:
        set_protection(admin, owner, False)
    print(f"Владение передано: {label(user)}" + (f"; защита снята: {', '.join(label(owner) for owner in previous)}" if previous else ""))


if __name__ == "__main__":
    main()
