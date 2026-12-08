#!/usr/bin/env python3
"""
Приложения проекта из админки (платформа 16.1.2, ADR 0036) в проекте, созданном раньше, и на живом стенде песочницы (realm импортируется только в пустую базу).
Новые проекты получают всё из шаблона realm (new-project.py).
  - роль realm manage-apps и она у служебной учётки сервиса входа (auth-bff; в песочнице sandbox-bff) — плагин platform-apps пускает создавать приложения и менять адреса
    возврата только с ней; общие роли realm-management (manage-clients, manage-realm, manage-authorization) сервису не нужны;
  - право apps.manage в клиенте приложения сервиса входа (auth-api; в песочнице sandbox-api) и в роли admin: приложения создаёт только админ проекта.
Повторный запуск ничего не ломает. Образ Keycloak — с плагином platform-apps (docker compose up -d --build).
  scripts/project/enable-apps.py sandbox
"""
import argparse

from keycloak_admin import Admin

ROLE = "manage-apps"
PERMISSION = "apps.manage"


def first_client(admin, *client_ids):
    for client_id in client_ids:
        client = admin.client(client_id)
        if client:
            return client
    raise SystemExit(f"В realm {admin.realm} нет клиента {' или '.join(client_ids)}")


def enable(admin):
    """Роль manage-apps у служебной учётки и право apps.manage в роли admin. Возвращает (учётка, клиент API)."""
    admin.call("POST", "/roles", {"name": ROLE, "description": "Служебная: создавать приложения проекта и менять адреса возврата (плагин platform-apps) — у учётки сервиса входа"}, ok=(409,))
    role = admin.call("GET", f"/roles/{ROLE}")
    bff = first_client(admin, "auth-bff", "sandbox-bff")
    account = admin.call("GET", f"/clients/{bff['id']}/service-account-user")
    admin.call("POST", f"/users/{account['id']}/role-mappings/realm", [role])

    api = first_client(admin, "auth-api", "sandbox-api")
    admin.call("POST", f"/clients/{api['id']}/roles", {
        "name": PERMISSION, "description": "Приложения проекта: создать, сменить адреса возврата",
        "attributes": {"kind": ["permission"], "source": ["code"], "stepUp": ["recent"]}}, ok=(409,))
    permission = admin.role(api["id"], PERMISSION)
    # Создание приложений — опасное действие: нужен свежий вход (step-up recent, ADR 0031/0036). Уровень ставим и на уже созданную роль.
    if (permission.get("attributes") or {}).get("stepUp") != ["recent"]:
        permission["attributes"] = {**(permission.get("attributes") or {}), "stepUp": ["recent"]}
        admin.call("PUT", f"/clients/{api['id']}/roles/{PERMISSION}", permission)
        permission = admin.role(api["id"], PERMISSION)
    admin.call("POST", f"/clients/{api['id']}/roles/admin/composites", [permission])
    return account["username"], api["clientId"]


def main():
    parser = argparse.ArgumentParser(description="Приложения из админки (16.1.2) в проекте, созданном раньше")
    parser.add_argument("realm")
    args = parser.parse_args()
    account, api = enable(Admin(args.realm))
    print(f"Приложения из админки в {args.realm}: роль {ROLE} у {account}, право {PERMISSION} в роли admin ({api}).")
    print("Админам проекта — войти заново (новое право придёт с новым токеном).")


if __name__ == "__main__":
    main()
