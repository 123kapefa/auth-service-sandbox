"""
Приглашения сотрудников (14.7): право invitations.manage в клиенте приложения сервиса входа (auth-api; в песочнице sandbox-api) и в роли admin.
Само право сервис заводит при старте (каталог прав, source=code), но в роль admin его кладёт только эта миграция — без неё админ проекта не увидит раздел
«Приглашения». Идемпотентна: право и состав роли уже есть — ничего не меняется. Админам проекта — войти заново (новое право придёт с новым токеном).
Образ сервиса — этапа 14 (таблица приглашений создаётся его миграцией базы).
"""
from keycloak_admin import load_script

PERMISSION = "invitations.manage"


def apply(admin):
    api = load_script("enable-sign-in-settings.py").first_client(admin, "auth-api", "sandbox-api")
    admin.call("POST", f"/clients/{api['id']}/roles", {
        "name": PERMISSION, "description": "Приглашения сотрудников в приложение",
        "attributes": {"kind": ["permission"], "source": ["code"]}}, ok=(409,))
    permission = admin.role(api["id"], PERMISSION)
    admin.call("POST", f"/clients/{api['id']}/roles/admin/composites", [permission])
    return f"право {PERMISSION} в роли admin ({api['clientId']})"
