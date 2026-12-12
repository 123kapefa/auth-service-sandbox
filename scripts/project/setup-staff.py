#!/usr/bin/env python3
"""
Realm входа для сотрудников (19.2, ADR 0039): рабочие аккаунты тех, кто работает в админках проектов. Realm создаётся тем же скриптом, что и проект
(scripts/project/create-project.sh staff "Сотрудники" <адрес сервиса входа сотрудников>), а этот скрипт делает из него вход сотрудников:
  - регистрации нет: рабочий аккаунт создаётся только по приглашению коллеги (registrationAllowed=false; повторно проверяется на каждом запуске);
  - второй фактор обязателен: «Настроить приложение-аутентификатор» — действие по умолчанию, оно назначается каждому новому аккаунту и не даёт войти без фактора.
Ролей и прав в проектах в staff нет. Идемпотентен.
  scripts/project/setup-staff.py [staff]
"""
import argparse

from keycloak_admin import Admin

TOTP = "CONFIGURE_TOTP"


def apply(admin):
    """Приводит realm к виду «вход сотрудников». Возвращает список сделанного."""
    done = []
    realm = admin.call("GET", "")
    if realm.get("registrationAllowed"):
        admin.call("PUT", "", {"registrationAllowed": False})
        done.append("регистрация выключена")
    action = admin.call("GET", f"/authentication/required-actions/{TOTP}")
    if not action.get("enabled") or not action.get("defaultAction"):
        admin.call("PUT", f"/authentication/required-actions/{TOTP}", {**action, "enabled": True, "defaultAction": True})
        done.append("второй фактор обязателен для новых аккаунтов")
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
