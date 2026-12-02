"""
Смена номера за человека (16.2): право users.phone.change в клиенте приложения сервиса входа (auth-api; в песочнице sandbox-api) и в роли admin.
Само право сервис заводит при старте (каталог прав, source=code), но в роль admin его кладёт только эта миграция — без неё админ проекта не увидит
кнопку «Сменить номер» в карточке пользователя. Идемпотентна: право и состав роли уже есть — ничего не меняется. Админам проекта — войти заново
(новое право придёт с новым токеном). Образ сервиса — этапа 16.
Второе: realm разрешает менять логин (editUsernameAllowed) — иначе Admin API не даст сменить логин-номер вместе с номером (error-user-attribute-read-only).
Менять логин всё равно может только админ — но это держится на профиле пользователя (username.edit = ["admin"]), поэтому миграция сначала ЧИТАЕТ профиль
(GET /users/profile) и принудительно закрывает его для обычных пользователей: username и phone правит только admin, у undeclared phone политика
неуправляемых атрибутов не ENABLED. Профиль прочитать нельзя или в нём нет username — миграция падает, флаг не включается. Кабинет Keycloak закрыт (0004).
"""
from keycloak_admin import load_script

PERMISSION = "users.phone.change"
ADMIN_ONLY = ["admin"]


def lock_profile(admin):
    """Профиль пользователя: username и phone правит только admin. Возвращает, что изменено (пусто — уже так). Не прочитан профиль — SystemExit."""
    profile = admin.call("GET", "/users/profile")
    if not isinstance(profile, dict) or not isinstance(profile.get("attributes"), list):
        raise SystemExit("Профиль пользователя не прочитан: логин менять через Admin API разрешать нельзя (editUsernameAllowed не включён)")
    attributes = {attribute["name"]: attribute for attribute in profile["attributes"]}
    if "username" not in attributes:
        raise SystemExit("В профиле пользователя нет атрибута username: кто его правит, неизвестно (editUsernameAllowed не включён)")

    changed = []
    for name in ("username", "phone"):
        attribute = attributes.get(name)
        if attribute is None:
            continue  # phone — неуправляемый атрибут: решает политика ниже
        permissions = attribute.setdefault("permissions", {})
        if permissions.get("edit") != ADMIN_ONLY:
            permissions["edit"] = ADMIN_ONLY
            permissions.setdefault("view", ["admin", "user"])
            changed.append(name)
    if "phone" not in attributes and profile.get("unmanagedAttributePolicy") == "ENABLED":
        profile["unmanagedAttributePolicy"] = "ADMIN_EDIT"  # ENABLED — человек сам правит неуправляемый phone через Account API
        changed.append("unmanagedAttributePolicy")
    if changed:
        admin.call("PUT", "/users/profile", profile)
    return changed


def apply(admin):
    api = load_script("enable-sign-in-settings.py").first_client(admin, "auth-api", "sandbox-api")
    admin.call("POST", f"/clients/{api['id']}/roles", {
        "name": PERMISSION, "description": "Смена номера телефона за пользователя",
        "attributes": {"kind": ["permission"], "source": ["code"]}}, ok=(409,))
    permission = admin.role(api["id"], PERMISSION)
    admin.call("POST", f"/clients/{api['id']}/roles/admin/composites", [permission])
    locked = lock_profile(admin)  # до флага: упадёт, если профиль не прочитать
    admin.call("PUT", "", {"editUsernameAllowed": True})
    profile = f", профиль закрыт для пользователей ({', '.join(locked)})" if locked else ", профиль уже закрыт для пользователей"
    return f"право {PERMISSION} в роли admin ({api['clientId']}), логин-номер можно менять через Admin API{profile}"
