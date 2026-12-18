#!/usr/bin/env python3
"""
Смена адреса проекта (20.9, ADR 0039): меняет домен проекта везде, где он записан, и проверяет, что старого не осталось.
  scripts/project/change-domain.py shop shop.new-company.com            # план: что и где изменится (ничего не пишет)
  scripts/project/change-domain.py shop shop.new-company.com --apply    # изменить
  scripts/project/change-domain.py shop shop.new-company.com --verify-only --old shop.company.com   # только проверка «старого домена не осталось»
Что меняется:
  - реестр проектов (projects/registry.json) и всё, что из него получается (projects.py render): compose.yaml экземпляра (AllowedHosts, ReturnUrls__AllowedOrigins,
    Notifications__PublicBaseUrl), nginx.conf и Caddyfile, список проектов для переключателя (Installation__Projects__*__Url) у остальных экземпляров, installation-projects.env;
  - .env установки — для действующего проекта (add-project.py --existing), чей сервис работает по основному compose.yaml: строки со старым доменом (AUTH_ALLOWED_HOSTS,
    AUTH_RETURN_ORIGIN, AUTH_PUBLIC_BASE_URL…). Перед записью — копия .env.bak-domain;
  - Keycloak (если не --no-keycloak): во всех клиентах всех realm строки со старым доменом — redirectUris, webOrigins, rootUrl, baseUrl, adminUrl и атрибуты (в том числе
    post.logout.redirect.uris: без него выход из проекта падает invalid_redirect_uri, сессии остаются), в атрибутах realm.
Меняется только домен целиком (shop.company.com → shop.new.com); поддомен чужого хоста (api.shop.company.com) не трогается.
Проверка: после --apply (и по --verify-only) просматриваются файлы установки и клиенты всех realm — остатки старого домена печатаются, код возврата 1.
Руками остаётся то, что скрипт не видит: DNS нового домена, сертификат (certbot certonly --nginx -d <новый домен>; Caddy берёт сам), серверный блок прокси на хосте
(projects/<код>/nginx.conf или Caddyfile), перезапуск (scripts/project/compose-all.sh up -d), приложения проекта на старом домене (add-app.py). Список выводится в конце.
Keycloak — KC (по умолчанию http://localhost:$AUTH_KEYCLOAK_PORT), мастер-админка — как у остальных скриптов. Каталог установки — AUTH_DIR.
"""
import argparse
import json
import os
import re
import shutil
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import projects  # noqa: E402

SKIP_DIRS = {".git", "node_modules"}
# Поля клиента Keycloak с адресами; clientId, name, секрет и описание не трогаются (у части клиентов clientId — адрес, но это идентичность клиента).
CLIENT_ADDRESS_FIELDS = ("redirectUris", "webOrigins", "rootUrl", "baseUrl", "adminUrl", "attributes")


def pattern(domain):
    """Домен целиком: не продолжение чужого хоста (api.<домен>, <домен>-x) и не часть более длинного адреса (<домен>.evil.com)."""
    return re.compile(r"(?<![A-Za-z0-9.-])" + re.escape(domain) + r"(?![A-Za-z0-9-]|\.[A-Za-z0-9])", re.IGNORECASE)


def replace_domain(text, old, new):
    return pattern(old).sub(new, text)


def replace_in(value, old, new):
    """Рекурсивно: меняет домен в строках JSON-значения. Возвращает (новое значение, сколько замен)."""
    if isinstance(value, str):
        count = len(pattern(old).findall(value))
        return (pattern(old).sub(new, value), count) if count else (value, 0)
    if isinstance(value, list):
        total = 0
        out = []
        for item in value:
            changed, count = replace_in(item, old, new)
            out.append(changed)
            total += count
        return out, total
    if isinstance(value, dict):
        total = 0
        out = {}
        for key, item in value.items():
            changed, count = replace_in(item, old, new)
            out[key] = changed
            total += count
        return out, total
    return value, 0


def env_files(directory):
    """Файлы установки, где может быть домен: текстовые, без копий (*.bak*) и служебных каталогов."""
    for path in sorted(directory.rglob("*")):
        if path.is_file() and not any(part in SKIP_DIRS for part in path.parts) and ".bak" not in path.name:
            yield path


def file_leftovers(directory, old):
    """[(путь, номер строки)] — без самих строк: в env-файлах бывают секреты."""
    found = []
    regex = pattern(old)
    for path in env_files(directory):
        try:
            if path.stat().st_size > 1_000_000:
                continue  # данные, а не настройки
            text = path.read_text(encoding="utf-8")
        except (UnicodeDecodeError, OSError):
            continue
        for number, line in enumerate(text.splitlines(), 1):
            if regex.search(line):
                found.append((str(path.relative_to(directory)), number))
    return found


def update_env(directory, old, new, apply):
    """.env установки: значения строк со старым доменом (кроме комментариев). Возвращает номера изменённых строк."""
    path = directory / ".env"
    if not path.exists():
        return []
    lines = path.read_text(encoding="utf-8").splitlines()
    changed = []
    for index, line in enumerate(lines):
        if line.lstrip().startswith("#") or "=" not in line:
            continue
        updated = replace_domain(line, old, new)
        if updated != line:
            changed.append(index + 1)
            lines[index] = updated
    if changed and apply:
        backup = directory / ".env.bak-domain"
        shutil.copy(path, backup)
        os.chmod(backup, 0o600)  # в .env секреты
        path.write_text("\n".join(lines) + "\n", encoding="utf-8")
    return changed


def keycloak_realms():
    from keycloak_admin import Admin, master_token, realms  # noqa: E402

    token = master_token()
    return [(realm, Admin(realm, token)) for realm in realms(token)]


def keycloak_update(old, new, apply):
    """Клиенты и атрибуты realm всех realm: замены. Возвращает [(realm, что, сколько)]."""
    done = []
    for realm, admin in keycloak_realms():
        for client in admin.call("GET", "/clients?max=1000") or []:
            changed = dict(client)
            count = 0
            for field in CLIENT_ADDRESS_FIELDS:
                if field in client:
                    changed[field], found = replace_in(client[field], old, new)
                    count += found
            if count:
                done.append((realm, f"клиент {client['clientId']}", count))
                if apply:
                    admin.call("PUT", f"/clients/{client['id']}", changed)
        representation = admin.call("GET", "")
        attributes, count = replace_in(representation.get("attributes") or {}, old, new)
        if count:
            done.append((realm, "атрибуты realm", count))
            if apply:
                admin.call("PUT", "", {"attributes": attributes})
    return done


def keycloak_leftovers(old):
    found = []
    regex = pattern(old)
    for realm, admin in keycloak_realms():
        for client in admin.call("GET", "/clients?max=1000") or []:
            if regex.search(json.dumps(client, ensure_ascii=False)):
                found.append((realm, f"клиент {client['clientId']}"))
        representation = admin.call("GET", "") or {}
        if regex.search(json.dumps(representation.get("attributes") or {}, ensure_ascii=False)):
            found.append((realm, "атрибуты realm"))
        # Остальные поля realm (адрес отправителя почты, webAuthnPolicyRpId…): сами не меняются — только сообщаются.
        rest = {key: value for key, value in representation.items() if key not in ("attributes", "clients")}
        if regex.search(json.dumps(rest, ensure_ascii=False)):
            found.append((realm, "другие поля realm (почта, webAuthnPolicyRpId…) — править вручную"))
    return found


def main():
    parser = argparse.ArgumentParser(description="Смена домена проекта")
    parser.add_argument("code", help="код проекта (realm)")
    parser.add_argument("domain", help="новый домен (shop.company.com)")
    parser.add_argument("--apply", action="store_true", help="изменить (без флага — только план)")
    parser.add_argument("--no-keycloak", action="store_true", help="не трогать Keycloak (реестр, файлы и .env)")
    parser.add_argument("--verify-only", action="store_true", help="только проверить, что старого домена не осталось")
    parser.add_argument("--old", help="старый домен (по умолчанию — из реестра; для --verify-only после смены)")
    args = parser.parse_args()

    entries = projects.load()
    entry = projects.find(entries, args.code)
    if entry is None:
        raise SystemExit(f"Проекта {args.code} нет в реестре ({projects.registry_path()})")
    old = (args.old or entry["domain"]).lower()
    new = args.domain.lower()
    if not args.verify_only:
        if new == old:
            raise SystemExit(f"Домен проекта уже {new}")
        if not projects.DOMAIN.fullmatch(new):
            raise SystemExit(f"«{new}» — не домен (shop.company.com): адрес проекта — домен или поддомен, пути на общем домене не поддерживаются")
        if any(other["domain"] == new for other in entries if other["code"] != args.code):
            raise SystemExit(f"Домен {new} уже занят другим проектом")
    directory = projects.install_dir()

    if not args.verify_only:
        mode = "Меняем" if args.apply else "План (без --apply ничего не пишется)"
        print(f"{mode}: проект {args.code}, {old} → {new}")
        print(f"  реестр: {projects.registry_path()} и файлы экземпляров (projects.py render)")
        if entry.get("external"):
            lines = update_env(directory, old, new, args.apply)
            print(f"  .env установки: {'строки ' + ', '.join(map(str, lines)) if lines else 'строк со старым доменом нет'}")
        if not args.no_keycloak:
            try:
                for realm, what, count in keycloak_update(old, new, args.apply):
                    print(f"  Keycloak {realm}: {what} — замен {count}")
            except SystemExit:
                print("Keycloak ответил ошибкой: состояние частичное (часть клиентов могла измениться). Реестр ещё со старым доменом — повторите ту же команду, замены идемпотентны.", file=sys.stderr)
                raise
        if args.apply:
            entry["domain"] = new
            projects.save(entries)
            projects.render(entries)

    leftovers = file_leftovers(directory, old) if (args.apply or args.verify_only) else []
    keycloak_left = [] if args.no_keycloak or not (args.apply or args.verify_only) else keycloak_leftovers(old)
    if args.apply or args.verify_only:
        for path, number in leftovers:
            print(f"  осталось: {path}:{number}")
        for realm, what in keycloak_left:
            print(f"  осталось: Keycloak {realm}: {what}")
        print("Старый домен " + ("остался (см. выше)" if leftovers or keycloak_left else "нигде не найден"))
    if args.apply:
        print(f"""Дальше вручную:
  1. DNS: запись для {new}.
  2. Сертификат: certbot certonly --nginx -d {new} (Caddy берёт сам).
  3. Прокси на хосте: projects/{args.code}/nginx.conf (или Caddyfile) — новый серверный блок вместо старого; nginx -t && systemctl reload nginx.
  4. Перезапуск: scripts/project/compose-all.sh up -d.
  5. Приложения проекта на старом домене: их адреса в Keycloak команда заменила, но сами приложения и их настройки перенастройте (add-app.py для новых адресов).
  6. Ключи доступа (passkeys): webAuthnPolicyRpId realm привязан к домену — если он равен старому, ключи перестанут работать; проверьте поле realm и решите, оставить ли общий домен.
  7. Helm: deploy/helm/.../values.yaml (publicUrls, projects[].url, returnOrigins, allowedHosts) — вручную.
  8. Проверка: scripts/project/change-domain.py {args.code} {new} --verify-only --old {old}""")
    return 1 if (leftovers or keycloak_left) else 0


if __name__ == "__main__":
    sys.exit(main())
