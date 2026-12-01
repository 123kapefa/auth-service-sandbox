"""
Согласие на обработку персональных данных (15.1): действие Keycloak platform-consent (плагин code-login) регистрируется
в realm включённым и не по умолчанию — само по себе оно ничего не спрашивает. Согласие включает проект настройками
(атрибуты realm platform.consent.*, админка); пока они не заданы, вход не меняется, поэтому атрибуты миграция не создаёт.
Идемпотентна: действие уже есть — только включается. Образ Keycloak — этапа 15.
"""
ACTION = "platform-consent"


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
