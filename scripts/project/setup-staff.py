#!/usr/bin/env python3
"""
Realm входа для сотрудников (19.2, ADR 0039): рабочие аккаунты тех, кто работает в админках проектов. Realm создаётся тем же скриптом, что и проект
(scripts/project/create-project.sh staff "Сотрудники" <адрес сервиса входа сотрудников>), а этот скрипт делает из него вход сотрудников:
  - регистрации нет: рабочий аккаунт создаётся только по приглашению коллеги (registrationAllowed=false; повторно проверяется на каждом запуске);
  - аккаунт по коду не создаётся (platform.sign-up-by-code=false): вход по коду нужен приглашённому (докажет, что адрес его), а незнакомый адрес рабочий аккаунт не получает;
  - сотрудник сам не удаляет второй фактор и не правит почту и профиль (действия delete_credential, UPDATE_EMAIL, UPDATE_PROFILE выключены, почту правит только админ);
  - второй фактор обязателен: «Настроить приложение-аутентификатор» — действие по умолчанию, оно назначается каждому новому аккаунту и не даёт войти без фактора.
Ролей и прав в проектах в staff нет. Идемпотентен.
  scripts/project/setup-staff.py [staff]
"""
import argparse

from keycloak_admin import Admin

TOTP = "CONFIGURE_TOTP"
LOCKED_ACTIONS = ("delete_credential", "UPDATE_EMAIL", "UPDATE_PROFILE")
SIGN_UP_BY_CODE = "platform.sign-up-by-code"


def apply(admin):
    """Приводит realm к виду «вход сотрудников». Возвращает список сделанного."""
    done = []
    realm = admin.call("GET", "")
    if realm.get("registrationAllowed"):
        admin.call("PUT", "", {"registrationAllowed": False})
        done.append("регистрация выключена")
    attributes = dict(realm.get("attributes") or {})
    if attributes.get(SIGN_UP_BY_CODE) != "false":
        # Вход по коду нужен приглашённому (докажет адрес), но незнакомый адрес аккаунта не получает (плагин, ProjectSignInRealm.signUpByCode).
        admin.call("PUT", "", {"attributes": {**attributes, SIGN_UP_BY_CODE: "false"}})
        done.append("аккаунт по коду не создаётся")
    action = admin.call("GET", f"/authentication/required-actions/{TOTP}")
    if not action.get("enabled") or not action.get("defaultAction"):
        admin.call("PUT", f"/authentication/required-actions/{TOTP}", {**action, "enabled": True, "defaultAction": True})
        done.append("второй фактор обязателен для новых аккаунтов")
    # Сотрудник сам не удаляет свой второй фактор и не правит почту и профиль (ревью 19.9): сброс фактора и смена адреса — действие главного админа. Иначе рабочий аккаунт без
    # фактора входил бы в проекты, а чужой адрес в почте путал бы приглашения коллег.
    for alias in LOCKED_ACTIONS:
        action = admin.call("GET", f"/authentication/required-actions/{alias}", ok=(404,))
        if action and action.get("enabled"):
            admin.call("PUT", f"/authentication/required-actions/{alias}", {**action, "enabled": False, "defaultAction": False})
            done.append(f"действие «{alias}» выключено")
    profile = admin.call("GET", "/users/profile")
    for attribute in profile.get("attributes", []):
        if attribute.get("name") == "email" and (attribute.get("permissions") or {}).get("edit") != ["admin"]:
            attribute["permissions"] = {**(attribute.get("permissions") or {}), "edit": ["admin"]}
            admin.call("PUT", "/users/profile", profile)
            done.append("почту правит только админ")
            break
    return done


def main():
    parser = argparse.ArgumentParser(description="Realm входа сотрудников")
    parser.add_argument("realm", nargs="?", default="staff")
    args = parser.parse_args()
    admin = Admin(args.realm)
    if not admin.client("auth-api"):
        raise SystemExit(f"Realm {args.realm} не из шаблона проекта: сначала scripts/project/create-project.sh {args.realm} …")
    done = apply(admin)
    print(f"Вход сотрудников {args.realm}: " + (", ".join(done) if done else "уже настроен"))


if __name__ == "__main__":
    main()
