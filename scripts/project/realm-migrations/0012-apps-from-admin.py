"""
Приложения проекта из админки (16.1.2, ADR 0036): роль realm manage-apps и она у служебной учётки сервиса входа (плагин platform-apps пускает создавать приложения
только с ней), право apps.manage в клиенте приложения сервиса входа и в роли admin — как enable-apps.py. Общие роли realm-management сервису не выдаются.
Идемпотентна. Образ Keycloak — с плагином platform-apps (16.1.2).
"""
from keycloak_admin import load_script


def apply(admin):
    apps = load_script("enable-apps.py")
    account, api = apps.enable(admin)
    return f"роль {apps.ROLE} у {account}, право {apps.PERMISSION} в роли admin ({api})"
