#!/usr/bin/env python3
"""
Откат проверки паролей по базам утечек (17.3): убирает platformPwned(...) из политики паролей проекта, остальные правила не трогает.
Нужен перед откатом образа Keycloak до версии без плагина: политика, которую не знает ни один плагин, ломает установку и смену
паролей (Keycloak отвечает ошибкой «Invalid config for PasswordPolicy»). Идемпотентен: политики уже нет — ничего не меняется.
Вернуть проверку: включить её в админке проекта («Вход и коды», проверка паролей по утечкам; нужен образ с плагином) — PUT /auth/admin/pwned-password-settings.
  scripts/project/remove-pwned-policy.py sandbox      # один проект
  scripts/project/remove-pwned-policy.py --all        # все проекты Keycloak (кроме master)
"""
import argparse

from keycloak_admin import Admin, master_token, realms

POLICY = "platformPwned"
SEPARATOR = " and "


def without_pwned(policy):
    """(новая политика, убрана ли проверка): правила кроме platformPwned остаются как были и в том же порядке."""
    entries = [entry.strip() for entry in (policy or "").split(SEPARATOR) if entry.strip()]
    kept = [entry for entry in entries if entry != POLICY and not entry.startswith(POLICY + "(")]
    return SEPARATOR.join(kept), len(kept) != len(entries)


def remove(admin):
    current = admin.call("GET", "").get("passwordPolicy") or ""
    policy, changed = without_pwned(current)
    if not changed:
        return f"{admin.realm}: политики {POLICY} нет, ничего не менялось ({current or 'политика паролей пуста'})"
    admin.call("PUT", "", {"passwordPolicy": policy})
    return f"{admin.realm}: политика паролей была «{current}», стала «{policy}»"


def main():
    parser = argparse.ArgumentParser(description="Убрать проверку паролей по утечкам (platformPwned) из политики паролей проекта")
    parser.add_argument("realm", nargs="?", help="проект (realm)")
    parser.add_argument("--all", action="store_true", help="все проекты Keycloak")
    args = parser.parse_args()
    if bool(args.realm) == args.all:
        parser.error("укажите realm или --all (но не оба сразу)")
    token = master_token()
    for realm in realms(token) if args.all else [args.realm]:
        print(remove(Admin(realm, token)))


if __name__ == "__main__":
    main()
