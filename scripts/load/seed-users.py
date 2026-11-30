#!/usr/bin/env python3
"""Пользователи для нагрузочного прогона: N покупателей 79980000001…, пароль Test1234! (ТОЛЬКО стенд). Повторный запуск безопасен.
  scripts/load/seed-users.py 200 [--realm sandbox]
Сценарий входа берёт по человеку на виртуального пользователя: один человек на все входы упёрся бы в блокировку строки пользователя в Keycloak
(одновременные входы одного человека — не нагрузка, которую стоит мерить). Номера — те же, что строит scripts/load/k6/common.js."""
import argparse
import os
import sys
import urllib.parse

sys.path.insert(0, os.path.join(os.path.dirname(__file__), "..", "project"))
from keycloak_admin import KC, Admin, master_token  # noqa: E402


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("count", type=int)
    parser.add_argument("--realm", default="sandbox")
    parser.add_argument("--password", default="Test1234!")
    parser.add_argument("--client", default="sandbox-api", help="клиент с ролями проекта (в песочнице — sandbox-api, в обычном проекте — auth-api)")
    args = parser.parse_args()

    # Скрипт создаёт людей с известным паролем и снимает блокировки от перебора у ВСЕХ пользователей realm: только стенд. Имя хоста — точное
    # (подстрока пропустила бы localhost.example.com), и только песочница; всё остальное — осознанным флагом.
    host = urllib.parse.urlparse(KC).hostname
    if host not in ("localhost", "127.0.0.1", "host.docker.internal") and not os.environ.get("LOAD_ALLOW_REMOTE"):
        raise SystemExit(f"{KC}: не локальный Keycloak. Скрипт только для стенда; LOAD_ALLOW_REMOTE=1 — если это действительно тестовая среда.")
    if args.realm != "sandbox" and not os.environ.get("LOAD_ALLOW_REALM"):
        raise SystemExit(f"realm {args.realm}: скрипт создаёт людей с известным паролем только в песочнице (sandbox); LOAD_ALLOW_REALM=1 — для другого тестового проекта.")
    admin = Admin(args.realm)

    def call(*call_args, **call_kwargs):
        # Токен мастер-админки живёт около минуты, а создание сотен людей — дольше: при 401 берём новый и повторяем.
        try:
            return admin.call(*call_args, **call_kwargs)
        except SystemExit as error:
            if " 401 " not in str(error):
                raise
            admin.token = master_token()
            return admin.call(*call_args, **call_kwargs)

    api = admin.client(args.client)
    role = admin.role(api["id"], "customer")
    created = 0
    for i in range(1, args.count + 1):
        phone = f"7998{i:07d}"
        user = {"username": phone, "enabled": True,
                "attributes": {"phone": [f"+{phone}"], "active_mode": ["customer"]},
                "credentials": [{"type": "password", "value": args.password, "temporary": False}]}
        call("POST", "/users", user, ok=(409,))
        found = call("GET", f"/users?username={phone}&exact=true")
        if found:
            call("POST", f"/users/{found[0]['id']}/role-mappings/clients/{api['id']}", [role])
            created += 1
    # Блокировки от перебора пароля (user_temporarily_disabled) после прошлых прогонов снимаются: они не должны портить замер.
    call("DELETE", "/attack-detection/brute-force/users")
    print(f"Пользователей для нагрузки (созданы или уже были): {created} (79980000001…{created:07d}), пароль {args.password}")


if __name__ == "__main__":
    main()
