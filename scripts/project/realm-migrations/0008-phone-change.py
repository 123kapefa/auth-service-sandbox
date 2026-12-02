"""
Смена номера за человека (16.2): право users.phone.change в клиенте приложения сервиса входа (auth-api; в песочнице sandbox-api) и в роли admin.
Само право сервис заводит при старте (каталог прав, source=code), но в роль admin его кладёт только эта миграция — без неё админ проекта не увидит
кнопку «Сменить номер» в карточке пользователя. Идемпотентна: право и состав роли уже есть — ничего не меняется. Админам проекта — войти заново
(новое право придёт с новым токеном). Образ сервиса — этапа 16.
Второе: realm разрешает менять логин (editUsernameAllowed) — иначе Admin API не даст сменить логин-номер вместе с номером (error-user-attribute-read-only).
Менять логин всё равно может только админ: в профиле пользователя поле username доступно на запись только роли admin, кабинет Keycloak закрыт (0004).
"""
from keycloak_admin import load_script

PERMISSION = "users.phone.change"


def apply(admin):
    api = load_script("enable-sign-in-settings.py").first_client(admin, "auth-api", "sandbox-api")
    admin.call("POST", f"/clients/{api['id']}/roles", {
        "name": PERMISSION, "description": "Смена номера телефона за пользователя",
        "attributes": {"kind": ["permission"], "source": ["code"]}}, ok=(409,))
    permission = admin.role(api["id"], PERMISSION)
    admin.call("POST", f"/clients/{api['id']}/roles/admin/composites", [permission])
    admin.call("PUT", "", {"editUsernameAllowed": True})
    return f"право {PERMISSION} в роли admin ({api['clientId']}), логин-номер можно менять через Admin API"
