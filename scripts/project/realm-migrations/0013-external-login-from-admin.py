"""
Внешний вход из админки (18.1, ADR 0037): роль realm manage-external-login и она у служебной учётки сервиса входа (плагин platform-external-login пускает настраивать
провайдеров только с ней), право external-login.manage в клиенте приложения сервиса входа и в роли admin, сценарии внешнего входа, если их нет — как enable-external-login-admin.py.
Общие роли realm-management сервису не выдаются. Идемпотентна. Образ Keycloak — с плагином platform-external-login (18.1).
"""
from keycloak_admin import load_script


def apply(admin):
    external = load_script("enable-external-login-admin.py")
    account, api, created = external.enable(admin)
    return (f"роль {external.ROLE} у {account}, право {external.PERMISSION} в роли admin ({api})"
            + (f", сценарии созданы: {', '.join(created)}" if created else ""))
