"""
Второй фактор для ролей с правами управления (17.1): действие Keycloak platform-admin-second-factor (плагин code-login) регистрируется в realm
включённым и не по умолчанию — само по себе оно ничего не требует. Требование включает проект настройкой (атрибут realm platform.mfa.admin-required,
админка «Вход и коды»); пока её нет, вход не меняется, поэтому атрибут миграция не создаёт. Потоки входа не меняются: код из приложения-аутентификатора
спрашивает штатный условный шаг «conditional 2FA» (он включается наличием приложения у человека и от общего переключателя 2FA проекта не зависит).
Идемпотентна: действие уже есть — только включается. Образ Keycloak — этапа 17.
"""
ACTION = "platform-admin-second-factor"


def apply(admin):
    unregistered = {a["providerId"]: a for a in admin.call("GET", "/authentication/unregistered-required-actions")}
    if ACTION in unregistered:
        admin.call("POST", "/authentication/register-required-action",
                   {"providerId": ACTION, "name": unregistered[ACTION]["name"]})
    action = admin.call("GET", f"/authentication/required-actions/{ACTION}")
    action["enabled"] = True
    action["defaultAction"] = False
    admin.call("PUT", f"/authentication/required-actions/{ACTION}", action)
    return f"действие {ACTION} включено"
