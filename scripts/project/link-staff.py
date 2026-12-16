#!/usr/bin/env python3
"""
Связь проекта со входом сотрудников (19.2, ADR 0039): в проекте OIDC-провайдер staff, в realm staff — клиент проекта. Идемпотентна: повторный запуск правит настройки на месте
(провайдер не пересоздаётся: при уже привязанных аккаунтах это ломает вход), секрет клиента не меняется.
Обязательные настройки (проверяет check-staff-login.sh, отключить случайно нельзя):
  - passMaxAge — без него тихий вход через живую сессию staff ставит в проекте свежий auth_time, и правило «вход не старше 5 минут» (ADR 0031) обходится без пароля;
  - prompt=login передаётся во вход сотрудников («Войти заново» спрашивает пароль и фактор там);
  - back-channel logout клиента проекта в staff → /realms/{проект}/platform-staff-logout (плагин: блокировка в staff завершает сессии проекта, сервис отзывает токены);
  - синхронизация FORCE; mfa_at из входа сотрудников → заметка сессии проекта (второй фактор засчитывается проекту, ADR 0031);
  - отметка главного админа (атрибут main_admin=true на рабочем аккаунте) → роль admin в auth-api проекта при каждом входе, снята отметка — роли нет при следующем входе;
  - кнопки на публичной странице входа проекта нет (hideOnLogin): админка проекта сама отправляет на вход сотрудников (kc_idp_hint=staff).
  - права области админки (люди, роли, способы входа, сервисы, журнал и т. д.) есть в токене только в сессии, начатой через вход сотрудников (19.5, 19.9, атрибут realm
    platform.staff-only-admin): вход паролем в проект их не даёт никому, а уже выданные обычным аккаунтам роли перестают их давать сразу. Действующую установку с админами —
    только по порядку из 19.9 (adopt-staff.py; link-staff.py --no-enforce не включает режим).
Адреса: --public — Keycloak для браузера (https://keycloak.company.com), --internal — Keycloak для самого Keycloak при запросах между realm (по умолчанию = --public).
  scripts/project/link-staff.py shop --public https://keycloak.company.com
"""
import argparse
import json
import secrets

from keycloak_admin import Admin

ALIAS = "staff"
OIDC = "protocol/openid-connect"


def staff_client(staff, project, public, internal):
    """Клиент проекта в realm staff (создание или правка на месте). Возвращает (клиент, секрет)."""
    client_id = f"{project}-broker"
    existing = staff.client(client_id)
    redirect = f"{public}/realms/{project}/broker/{ALIAS}/endpoint"
    desired = {
        "clientId": client_id, "name": f"Проект {project}: вход сотрудников", "protocol": "openid-connect", "enabled": True,
        "publicClient": False, "standardFlowEnabled": True, "directAccessGrantsEnabled": False, "serviceAccountsEnabled": False,
        "redirectUris": [redirect], "webOrigins": [],
        "attributes": {
            "backchannel.logout.url": f"{internal}/realms/{project}/platform-staff-logout",
            "backchannel.logout.session.required": "true",
            "backchannel.logout.revoke.offline.tokens": "true",
            # Выход из проекта (19.4) ведёт браузер на выход из staff, и тот возвращает его в проект по этому адресу.
            "post.logout.redirect.uris": f"{redirect}/logout_response",
        },
        "protocolMappers": [
            # Время второго фактора (mfa_at): маппер плагина кладёт его в access-токен и userinfo; клиент ролей — auth-api realm staff (ролей в нём не нужно).
            {"name": "mfa_at", "protocol": "openid-connect", "protocolMapper": "platform-app-roles",
             "config": {"roles.client": "auth-api", "access.token.claim": "true", "userinfo.token.claim": "true", "introspection.token.claim": "true",
                        # Отметка «у рабочего аккаунта есть второй фактор» (claim second_factor): проект считает её выполненным требованием второго фактора для админов,
                        # в том числе на первом входе, когда приложение только настраивается (mfa_at при настройке не ставится, иначе украденная сессия получила бы подтверждение).
                        "second.factor.claim": "true"}},
            # Отметка главного админа: атрибут рабочего аккаунта (назначается только на сервере).
            {"name": "main_admin", "protocol": "openid-connect", "protocolMapper": "oidc-usermodel-attribute-mapper",
             "config": {"user.attribute": "main_admin", "claim.name": "main_admin", "jsonType.label": "String", "id.token.claim": "true",
                        "access.token.claim": "true", "userinfo.token.claim": "true"}},
            # Адрес и номер рабочего аккаунта (19.6): подписанные staff, подтверждены кодом при входе. Проект принимает по ним приглашение коллеги.
            {"name": "staff_email", "protocol": "openid-connect", "protocolMapper": "oidc-usermodel-property-mapper",
             "config": {"user.attribute": "email", "claim.name": "email", "jsonType.label": "String", "id.token.claim": "true",
                        "access.token.claim": "true", "userinfo.token.claim": "true"}},
            {"name": "staff_email_verified", "protocol": "openid-connect", "protocolMapper": "oidc-usermodel-property-mapper",
             "config": {"user.attribute": "emailVerified", "claim.name": "email_verified", "jsonType.label": "boolean", "id.token.claim": "true",
                        "access.token.claim": "true", "userinfo.token.claim": "true"}},
            {"name": "staff_phone", "protocol": "openid-connect", "protocolMapper": "oidc-usermodel-attribute-mapper",
             "config": {"user.attribute": "phone", "claim.name": "phone", "jsonType.label": "String", "id.token.claim": "true",
                        "access.token.claim": "true", "userinfo.token.claim": "true"}},
        ],
    }
    if existing is None:
        desired["secret"] = secrets.token_urlsafe(32)
        staff.call("POST", "/clients", desired)
    else:
        # Секрет и привязки к областям не трогаем: в ответе секрет маской, обратная отправка затёрла бы настоящий.
        merged = {**existing, **{k: v for k, v in desired.items() if k not in ("attributes", "protocolMappers")},
                  "attributes": {**(existing.get("attributes") or {}), **desired["attributes"]}}
        merged.pop("secret", None)
        staff.call("PUT", f"/clients/{existing['id']}", merged)
        have = {m["name"]: m for m in (staff.call("GET", f"/clients/{existing['id']}/protocol-mappers/models") or [])}
        for mapper in desired["protocolMappers"]:
            if mapper["name"] in have:
                staff.call("PUT", f"/clients/{existing['id']}/protocol-mappers/models/{have[mapper['name']]['id']}", {**mapper, "id": have[mapper["name"]]["id"]})
            else:
                staff.call("POST", f"/clients/{existing['id']}/protocol-mappers/models", mapper)
    client = staff.client(client_id)
    return client, staff.call("GET", f"/clients/{client['id']}/client-secret")["value"]


def project_provider(project, staff_realm, public, internal, client_id, secret):
    """Провайдер staff в проекте (создание или правка на месте) и его маппера."""
    admin = project
    outer = f"{public}/realms/{staff_realm}/{OIDC}"
    inner = f"{internal}/realms/{staff_realm}/{OIDC}"
    config = {
        "clientId": client_id, "clientSecret": secret, "clientAuthMethod": "client_secret_post", "defaultScope": "openid",
        "issuer": f"{public}/realms/{staff_realm}", "authorizationUrl": f"{outer}/auth", "tokenUrl": f"{inner}/token",
        "userInfoUrl": f"{inner}/userinfo", "jwksUrl": f"{inner}/certs", "logoutUrl": f"{outer}/logout",
        "useJwksUrl": "true", "validateSignature": "true", "passMaxAge": "true", "syncMode": "FORCE", "hideOnLogin": "true",
        "pkceEnabled": "true", "pkceMethod": "S256",
    }
    existing = admin.call("GET", f"/identity-provider/instances/{ALIAS}", ok=(404,))
    provider = {"alias": ALIAS, "displayName": "Вход сотрудников", "providerId": "oidc", "enabled": True, "hideOnLogin": True,
                # trustEmail=true в Keycloak 26.4.7: подтверждённость почты берётся из claim `email_verified` подписанного токена staff (claim есть всегда:
                # его кладёт клиент проекта в staff), при каждом входе (FORCE). Привязку к существующему аккаунту проекта по почте это не меняет — её по-прежнему
                # подтверждает первый вход (ADR 0039, «Реализация 20.4»).
                "trustEmail": True, "storeToken": False, "linkOnly": False, "config": config}
    if existing is None:
        admin.call("POST", "/identity-provider/instances", provider)
    else:
        admin.call("PUT", f"/identity-provider/instances/{ALIAS}", {**existing, **provider, "config": {**existing.get("config", {}), **config}})

    api = admin.client("auth-api")
    mappers = [
        # Второй фактор из входа сотрудников → заметка сессии mfa_at (плагин учитывает её в mfa_at проекта; значения claim — регулярное выражение «любое число»).
        {"name": "mfa_at", "identityProviderMapper": "oidc-user-session-note-idp-mapper",
         "config": {"claims": json.dumps([{"key": "mfa_at", "value": "[0-9]+"}]), "are.claim.values.regex": "true", "syncMode": "FORCE"}},
        # Отметка «у рабочего аккаунта есть второй фактор» → заметка сессии second_factor (плагин принимает её только во входе через staff).
        {"name": "second-factor", "identityProviderMapper": "oidc-user-session-note-idp-mapper",
         "config": {"claims": json.dumps([{"key": "second_factor", "value": "true"}]), "are.claim.values.regex": "false", "syncMode": "FORCE"}},
        # Главный админ → роль admin проекта; снята отметка — при следующем входе роли нет. Маппер плагина, а не стандартный «Claim to Role»: стандартный при FORCE снимает роль
        # у каждого, у кого claim не совпал, то есть у любого обычного админа проекта, вошедшего через staff. Этот отбирает только роль, выданную им самим (ревью 19.9).
        {"name": "main-admin", "identityProviderMapper": "platform-main-admin-role",
         "config": {"role": "auth-api.admin", "syncMode": "FORCE"}},
        # Подтверждённые адрес и номер рабочего аккаунта → атрибуты аккаунта проекта (обновляются при каждом входе). Приглашение коллеги принимается по ним (19.6);
        # правит их только вход сотрудников: из админки и самим человеком атрибуты не меняются (политика неуправляемых атрибутов ADMIN_EDIT).
        # Метка главного админа в аккаунте проекта: админы проекта не ограничивают главного (защита как у владельца, ADR 0039); снята отметка в staff — при входе снимается и здесь.
        {"name": "main-admin-mark", "identityProviderMapper": "oidc-user-attribute-idp-mapper",
         "config": {"claim": "main_admin", "user.attribute": "main_admin", "syncMode": "FORCE"}},
        {"name": "staff-email", "identityProviderMapper": "oidc-user-attribute-idp-mapper",
         "config": {"claim": "email", "user.attribute": "staff_email", "syncMode": "FORCE"}},
        {"name": "staff-email-verified", "identityProviderMapper": "oidc-user-attribute-idp-mapper",
         "config": {"claim": "email_verified", "user.attribute": "staff_email_verified", "syncMode": "FORCE"}},
        {"name": "staff-phone", "identityProviderMapper": "oidc-user-attribute-idp-mapper",
         "config": {"claim": "phone", "user.attribute": "staff_phone", "syncMode": "FORCE"}},
    ]
    have = {m["name"]: m for m in (admin.call("GET", f"/identity-provider/instances/{ALIAS}/mappers") or [])}
    for mapper in mappers:
        body = {**mapper, "identityProviderAlias": ALIAS}
        if mapper["name"] in have and have[mapper["name"]].get("identityProviderMapper") != mapper["identityProviderMapper"]:
            # Был другой тип маппера (стандартный Claim to Role до 19.9): заменяем, а не правим на месте.
            admin.call("DELETE", f"/identity-provider/instances/{ALIAS}/mappers/{have[mapper['name']]['id']}")
            del have[mapper["name"]]
        if mapper["name"] in have:
            admin.call("PUT", f"/identity-provider/instances/{ALIAS}/mappers/{have[mapper['name']]['id']}", {**body, "id": have[mapper["name"]]["id"]})
        else:
            admin.call("POST", f"/identity-provider/instances/{ALIAS}/mappers", body)
    return api is not None


def require_staff_for_management(project):
    """19.5: права управления в токене получают только аккаунты, привязанные к провайдеру staff (плагин, StaffOnlyRules). Включает режим для всего realm проекта."""
    realm = project.call("GET", "")
    attributes = dict(realm.get("attributes") or {})
    attributes["platform.staff-only-admin"] = "true"
    project.call("PUT", "", {"attributes": attributes})


def main():
    parser = argparse.ArgumentParser(description="Связь проекта со входом сотрудников")
    parser.add_argument("project", help="realm проекта")
    parser.add_argument("--staff-realm", default="staff")
    parser.add_argument("--public", required=True, help="адрес Keycloak для браузера, например https://keycloak.company.com")
    parser.add_argument("--internal", help="адрес Keycloak для запросов между realm (по умолчанию --public)")
    parser.add_argument("--no-enforce", action="store_true",
                        help="не включать режим «права управления — только через вход сотрудников»: для действующей установки с админами, пока у них нет рабочих аккаунтов (adopt-staff.py)")
    args = parser.parse_args()
    public = args.public.rstrip("/")
    internal = (args.internal or args.public).rstrip("/")

    staff, project = Admin(args.staff_realm), Admin(args.project)
    for admin in (staff, project):
        if not admin.client("auth-api"):
            raise SystemExit(f"Realm {admin.realm} не из шаблона проекта (нет клиента auth-api)")
    client, secret = staff_client(staff, args.project, public, internal)
    project_provider(project, args.staff_realm, public, internal, client["clientId"], secret)
    if not args.no_enforce:
        require_staff_for_management(project)
    print(f"Проект {args.project} связан со входом сотрудников {args.staff_realm}: клиент {client['clientId']}, провайдер {ALIAS}")


if __name__ == "__main__":
    main()
