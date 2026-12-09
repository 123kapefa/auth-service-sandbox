#!/usr/bin/env python3
"""
Внешний вход из админки (18.1, ADR 0037) в проекте, созданном раньше, и на живом стенде песочницы (realm импортируется только в пустую базу).
Новые проекты получают всё из шаблона realm (new-project.py).
  - роль realm manage-external-login и она у служебной учётки сервиса входа (auth-bff; в песочнице sandbox-bff) — плагин platform-external-login пускает настраивать
    провайдеров только с ней; общие роли realm-management (manage-identity-providers и др.) сервису не нужны;
  - право external-login.manage в клиенте приложения сервиса входа (auth-api; в песочнице sandbox-api) и в роли admin: настраивает внешний вход только админ проекта, со свежим входом;
  - сценарии внешнего входа («platform first external login», «platform after external login»), если их нет: без них плагин не создаст провайдера.
Не путать с enable-external-login.py: тот создаёт самих провайдеров (ключи проекта) скриптом на сервере. Повторный запуск ничего не ломает.
  scripts/project/enable-external-login-admin.py sandbox
"""
import argparse

from keycloak_admin import Admin, load_script

ROLE = "manage-external-login"
PERMISSION = "external-login.manage"


def enable(admin):
    """Роль, право и сценарии. Возвращает (учётка, клиент API, список созданных сценариев)."""
    apps = load_script("enable-apps.py")  # first_client — общий
    admin.call("POST", "/roles", {"name": ROLE, "description": "Служебная: настраивать вход через внешних провайдеров (плагин platform-external-login) — у учётки сервиса входа"}, ok=(409,))
    role = admin.call("GET", f"/roles/{ROLE}")
    bff = apps.first_client(admin, "auth-bff", "sandbox-bff")
    account = admin.call("GET", f"/clients/{bff['id']}/service-account-user")
    admin.call("POST", f"/users/{account['id']}/role-mappings/realm", [role])

    api = apps.first_client(admin, "auth-api", "sandbox-api")
    admin.call("POST", f"/clients/{api['id']}/roles", {
        "name": PERMISSION, "description": "Внешний вход: настроить Яндекс ID, включить и выключить",
        "attributes": {"kind": ["permission"], "source": ["code"], "stepUp": ["recent"]}}, ok=(409,))
    permission = admin.role(api["id"], PERMISSION)
    # Смена ключей входа — опасное действие: нужен свежий вход (step-up recent, ADR 0031/0037). Уровень ставим и на уже созданную роль.
    if (permission.get("attributes") or {}).get("stepUp") != ["recent"]:
        permission["attributes"] = {**(permission.get("attributes") or {}), "stepUp": ["recent"]}
        admin.call("PUT", f"/clients/{api['id']}/roles/{PERMISSION}", permission)
        permission = admin.role(api["id"], PERMISSION)
    admin.call("POST", f"/clients/{api['id']}/roles/admin/composites", [permission])

    created = load_script("enable-external-login.py").ensure_flows(admin)
    return account["username"], api["clientId"], created


def main():
    parser = argparse.ArgumentParser(description="Внешний вход из админки (18.1) в проекте, созданном раньше")
    parser.add_argument("realm")
    args = parser.parse_args()
    account, api, created = enable(Admin(args.realm))
    print(f"Внешний вход из админки в {args.realm}: роль {ROLE} у {account}, право {PERMISSION} в роли admin ({api})."
          + (f" Сценарии созданы: {', '.join(created)}." if created else ""))
    print("Админам проекта — войти заново (новое право придёт с новым токеном).")


if __name__ == "__main__":
    main()
