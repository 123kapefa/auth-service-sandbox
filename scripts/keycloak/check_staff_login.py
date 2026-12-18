#!/usr/bin/env python3
"""
Проверка входа сотрудников (19.2, ADR 0039): два временных realm — staff-check (вход сотрудников) и staff-check-shop (проект), собранные теми же скриптами, что и в бою
(new-project.py, setup-staff.py, link-staff.py). Проверяет: обязательные настройки связи, вход через staff, второй фактор в токене проекта (mfa_at), главный админ → роль admin,
«войти заново», блокировку (сессия и refresh проекта умирают сразу), отказ поддельному logout_token. Запускает check-staff-login.sh; нужен Keycloak с плагинами этапа 19.2.
Окружение: KC (адрес Keycloak для браузера), KC_INTERNAL (он же изнутри Keycloak; по умолчанию = KC), токен мастер-админки — как у остальных скриптов.
"""
import base64, hashlib, hmac, http.cookiejar, json, os, struct, subprocess, sys, tempfile, time, urllib.error, urllib.parse, urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "scripts/project"))
sys.path.insert(0, str(ROOT / "scripts/keycloak"))
import kc_context  # noqa: E402
import keycloak_admin  # noqa: E402
from keycloak_admin import Admin, KC  # noqa: E402

KC_INTERNAL = os.environ.get("KC_INTERNAL", KC)
STAFF, SHOP = "staff-check", "staff-check-shop"
OTP_SECRET = "abcdefghij1234567890"
CB = "http://localhost:9/cb"
PASS = FAIL = 0
LAST_PAGE = None  # последняя страница входа, на которой остановился browser_login


def check(name, got, want=True):
    global PASS, FAIL
    if got == want:
        PASS += 1
        print(f"  \033[32m✓\033[0m {name}")
    else:
        FAIL += 1
        print(f"  \033[31m✗\033[0m {name} (ожидали {want!r}, получили {got!r})")


def call(method, url, data=None, headers=None, form=False):
    body = None
    headers = dict(headers or {})
    if data is not None:
        body = urllib.parse.urlencode(data).encode() if form else json.dumps(data).encode()
        headers["Content-Type"] = "application/x-www-form-urlencoded" if form else "application/json"
    try:
        with urllib.request.urlopen(urllib.request.Request(url, data=body, headers=headers, method=method)) as r:
            raw = r.read().decode()
            return r.status, (json.loads(raw) if raw.startswith(("{", "[")) else raw)
    except urllib.error.HTTPError as e:
        raw = e.read().decode()
        return e.code, (json.loads(raw) if raw.startswith(("{", "[")) else raw)


def totp(shift=0):
    counter = int(time.time() // 30) + shift
    h = hmac.new(OTP_SECRET.encode(), struct.pack(">Q", counter), hashlib.sha1).digest()
    o = h[-1] & 15
    return f"{(struct.unpack('>I', h[o:o + 4])[0] & 0x7fffffff) % 10**6:06d}"


def claims(token):
    p = token.split(".")[1]
    return json.loads(base64.urlsafe_b64decode(p + "=" * (-len(p) % 4)))


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *a, **k):
        return None


def kc_page(html):
    """kcContext страницы Keycloak (тема рисуется в браузере — форм в HTML нет): (имя страницы, адрес формы) или (None, None)."""
    with tempfile.NamedTemporaryFile("w", suffix=".html", delete=False, encoding="utf-8") as f:
        f.write(html)
    try:
        c = kc_context.load(f.name)
    finally:
        os.unlink(f.name)
    return (c["templateName"], c["url"]["loginAction"]) if c else (None, None)


def browser_login(user, jar=None, extra=None, otp_shift=0):
    """Вход в клиент проекта через staff как браузер: (jar, параметры возврата или None)."""
    jar = jar if jar is not None else http.cookiejar.CookieJar(http.cookiejar.DefaultCookiePolicy(secure_protocols=("http", "https")))
    opener = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(jar), NoRedirect)
    params = {"client_id": "check-web", "response_type": "code", "scope": "openid", "redirect_uri": CB, "state": "x", "kc_idp_hint": "staff", **(extra or {})}
    url = f"{KC}/realms/{SHOP}/protocol/openid-connect/auth?" + urllib.parse.urlencode(params)
    page = None
    for _ in range(25):
        try:
            if page is None:
                html = opener.open(url).read().decode()
            else:
                html, page = page, None
        except urllib.error.HTTPError as e:
            location = e.headers.get("Location")
            if e.code in (301, 302, 303, 307) and location:
                if location.startswith(CB):
                    return jar, urllib.parse.parse_qs(urllib.parse.urlparse(location).query)
                url = urllib.parse.urljoin(url, location)
                continue
            return jar, None
        name, action = kc_page(html)
        if name == "login.ftl":
            data = {"username": user, "password": "Pw-12345-check"}
        elif name == "login-otp.ftl":
            data = {"otp": totp(otp_shift)}
        elif name and "passkey-offer" in name:
            data = {"skip": "true"}
        else:
            global LAST_PAGE
            LAST_PAGE = name
            return jar, None
        action = urllib.parse.urljoin(url, action)
        try:
            page = opener.open(urllib.request.Request(action, data=urllib.parse.urlencode(data).encode())).read().decode()
            url = action
        except urllib.error.HTTPError as e:
            location = e.headers.get("Location")
            if e.code in (301, 302, 303, 307) and location:
                if location.startswith(CB):
                    return jar, urllib.parse.parse_qs(urllib.parse.urlparse(location).query)
                url = urllib.parse.urljoin(action, location)
                page = None
            else:
                return jar, None
    return jar, None


def logout_in_browser(jar, id_token):
    """Выход проекта как браузер: end_session с id_token_hint; идём по переходам (проект → staff → проект) до адреса возврата. True — дошли до него."""
    opener = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(jar), NoRedirect)
    url = f"{KC}/realms/{SHOP}/protocol/openid-connect/logout?" + urllib.parse.urlencode({"id_token_hint": id_token, "post_logout_redirect_uri": CB})
    for _ in range(10):
        try:
            opener.open(url)
            return False
        except urllib.error.HTTPError as e:
            location = e.headers.get("Location")
            if e.code not in (301, 302, 303, 307) or not location:
                return False
            if location.startswith(CB):
                return True
            url = urllib.parse.urljoin(url, location)
    return False


def login_any_shift(user, **kw):
    """Вход с кодом, который Keycloak ещё не видел: код зависит от 30-секундного окна, и при смене окна посреди прогона сдвиг, свободный минуту назад, уже занят."""
    for shift in (-1, 0, 1):
        jar, q = browser_login(user, otp_shift=shift, **kw)
        if q:
            return jar, q
    return jar, None


def tokens(params):
    status, t = call("POST", f"{KC}/realms/{SHOP}/protocol/openid-connect/token",
                     {"grant_type": "authorization_code", "client_id": "check-web", "code": params["code"][0], "redirect_uri": CB}, form=True)
    return t if status == 200 else None


def delete_realms(master):
    for realm in (STAFF, SHOP):
        call("DELETE", f"{KC}/admin/realms/{realm}", headers={"Authorization": f"Bearer {master}"})


def create_realm(master, realm, name, port):
    out = subprocess.run([str(ROOT / "scripts/project/new-project.py"), "--realm", realm, "--name", name, "--service-url", f"http://localhost:{port}", "--dev"],
                         capture_output=True, text=True, check=True).stdout
    status, _ = call("POST", f"{KC}/admin/realms", json.loads(out), {"Authorization": f"Bearer {master}"})
    assert status == 201, f"realm {realm}: {status}"


def add_staff_user(staff, name, otp=True, main_admin=False, email_verified=True, phone=None):
    user = {"username": name, "enabled": True, "email": f"{name}@staff-check.test", "emailVerified": email_verified, "firstName": name, "lastName": "Check",
            "credentials": [{"type": "password", "value": "Pw-12345-check", "temporary": False}], "requiredActions": []}
    if main_admin:
        user["attributes"] = {"main_admin": ["true"]}
    if phone:
        user["attributes"] = {**user.get("attributes", {}), "phone": [phone]}
    if otp:
        user["credentials"].append({"type": "otp", "secretData": json.dumps({"value": OTP_SECRET}), "credentialData": json.dumps(
            {"subType": "totp", "digits": 6, "period": 30, "algorithm": "HmacSHA1", "counter": 0})})
    staff.call("POST", "/users", user)
    found = staff.call("GET", f"/users?username={name}&exact=true")[0]
    if otp:
        # Действие «настроить фактор» по умолчанию (19.2) назначается новому аккаунту; у тех, у кого фактор уже есть (как у приглашённого после настройки), его снимаем.
        staff.call("PUT", f"/users/{found['id']}", {**found, "requiredActions": []})
    return found["id"]


def main():
    master = keycloak_admin.master_token()
    delete_realms(master)
    try:
        run(master)
    finally:
        delete_realms(master)
    print(f"\nПройдено: {PASS}, не пройдено: {FAIL}")
    sys.exit(1 if FAIL else 0)


def run(master):
    print("0. Realm из шаблона теми же скриптами, что и в бою")
    create_realm(master, STAFF, "Сотрудники (проверка)", 8081)
    create_realm(master, SHOP, "Магазин (проверка)", 8082)
    subprocess.run([str(ROOT / "scripts/project/setup-staff.py"), STAFF], check=True, capture_output=True)
    link = [str(ROOT / "scripts/project/link-staff.py"), SHOP, "--staff-realm", STAFF, "--public", KC, "--internal", KC_INTERNAL]
    subprocess.run(link, check=True, capture_output=True)
    check("повторная связь — без ошибок (правка на месте)", subprocess.run(link, capture_output=True).returncode, 0)
    staff, shop = Admin(STAFF, master), Admin(SHOP, master)

    def shop_user_of(staff_user_id):
        for u in shop.call("GET", "/users?max=200"):
            if any(link.get("userId") == staff_user_id for link in shop.call("GET", f"/users/{u['id']}/federated-identity") or []):
                return shop.call("GET", f"/users/{u['id']}")
        return None

    print("1. Обязательные настройки связи и realm сотрудников")
    idp = shop.call("GET", "/identity-provider/instances/staff")
    cfg = idp["config"]
    check("passMaxAge включён", cfg.get("passMaxAge"), "true")
    check("подпись токенов входа сотрудников проверяется по JWKS", (cfg.get("validateSignature"), cfg.get("useJwksUrl")), ("true", "true"))
    check("синхронизация FORCE", cfg.get("syncMode"), "FORCE")
    check("кнопки на публичной странице входа проекта нет", idp.get("hideOnLogin") or cfg.get("hideOnLogin") == "true", True)
    check("подтверждённость почты берётся из токена staff (trustEmail)", idp.get("trustEmail"), True)
    client = staff.client(f"{SHOP}-broker")
    check("back-channel logout клиента проекта → плагин проекта", client["attributes"].get("backchannel.logout.url"),
          f"{KC_INTERNAL}/realms/{SHOP}/platform-staff-logout")
    check("выход из проекта вернётся из staff по адресу провайдера (19.4)", client["attributes"].get("post.logout.redirect.uris"),
          f"{KC}/realms/{SHOP}/broker/staff/endpoint/logout_response")
    check("права управления — только рабочим аккаунтам (режим realm включён)", shop.call("GET", "").get("attributes", {}).get("platform.staff-only-admin"), "true")
    check("realm staff помечен как вход сотрудников (знакомому аккаунту без пароля — «Как войти?», 20.5)", staff.call("GET", "").get("attributes", {}).get("platform.staff-realm"), "true")
    check("аккаунт по коду в staff не создаётся (приглашённому заводит его проект узким ключом)", staff.call("GET", "").get("attributes", {}).get("platform.sign-up-by-code"), "false")
    locked = {a: (staff.call("GET", f"/authentication/required-actions/{a}", ok=(404,)) or {}).get("enabled") for a in ("delete_credential", "UPDATE_EMAIL", "UPDATE_PROFILE")}
    check("сотрудник сам не удаляет второй фактор и не правит почту и профиль (действия выключены)", locked, {"delete_credential": False, "UPDATE_EMAIL": False, "UPDATE_PROFILE": False})
    email_attribute = next(a for a in staff.call("GET", "/users/profile")["attributes"] if a["name"] == "email")
    check("почту в рабочем аккаунте правит только админ", email_attribute["permissions"]["edit"], ["admin"])
    check("регистрации в staff нет", staff.call("GET", "").get("registrationAllowed"), False)
    totp_action = staff.call("GET", "/authentication/required-actions/CONFIGURE_TOTP")
    check("второй фактор обязателен новым аккаунтам", (totp_action["enabled"], totp_action["defaultAction"]), (True, True))
    mappers = {m["name"] for m in shop.call("GET", "/identity-provider/instances/staff/mappers")}
    check("маппера: второй фактор и главный админ", {"mfa_at", "main-admin"} <= mappers, True)
    # Отметка «у рабочего аккаунта есть второй фактор» (20.1): claim second_factor из staff → заметка сессии проекта; её принимает требование второго фактора админов проекта.
    check("маппер отметки «второй фактор есть»", "second-factor" in mappers, True)
    broker = staff.client(f"{SHOP}-broker")
    broker_mappers = staff.call("GET", f"/clients/{broker['id']}/protocol-mappers/models") if broker else []
    check("клиент проекта в staff кладёт отметку second_factor", any((m.get("config") or {}).get("second.factor.claim") == "true" for m in broker_mappers), True)

    print("2. Вход через staff")
    # Клиент проекта для проверки: токен с claim mfa_at и ролями — теми же маппером плагина, что у приложений проекта.
    shop.call("POST", "/clients", {"clientId": "check-web", "publicClient": True, "standardFlowEnabled": True, "redirectUris": [CB], "directAccessGrantsEnabled": True, "attributes": {"post.logout.redirect.uris": "+"}, "protocolMappers": [
        {"name": "roles", "protocol": "openid-connect", "protocolMapper": "platform-app-roles",
         "config": {"roles.client": "auth-api", "access.token.claim": "true", "userinfo.token.claim": "true"}},
        # Заметка сессии second_factor (её ставит маппер провайдера staff) — в токен, чтобы проверить сквозной путь «staff → проект».
        {"name": "second-factor-note", "protocol": "openid-connect", "protocolMapper": "oidc-usersessionmodel-note-mapper",
         "config": {"user.session.note": "second_factor", "claim.name": "second_factor", "jsonType.label": "String", "access.token.claim": "true"}}]})
    alice = add_staff_user(staff, "alice")
    add_staff_user(staff, "bob", otp=False)
    _, q = browser_login("bob")
    check("сотрудник без второго фактора не входит: его ведут на настройку фактора", (q, LAST_PAGE), (None, "login-config-totp.ftl"))
    carol = add_staff_user(staff, "carol", main_admin=True)

    jar, q = browser_login("alice")
    t = tokens(q) if q else None
    check("alice вошла через вход сотрудников (пароль и код)", t is not None, True)
    at = claims(t["access_token"]) if t else {}
    check("mfa_at проекта = время второго фактора во входе сотрудников", at.get("mfa_at") is not None and abs(at["mfa_at"] - at["auth_time"]) <= 5, True)
    check("в сессии проекта отметка «у рабочего аккаунта есть второй фактор»", at.get("second_factor"), "true")
    check("обычному сотруднику роль admin не выдана", "admin" in (at.get("role") or []), False)

    jar2, q = browser_login("carol")
    at = claims(tokens(q)["access_token"]) if q else {}
    check("главный админ получает роль admin проекта", "admin" in (at.get("role") or []), True)
    check("аккаунт главного админа в проекте помечен (админы проекта его не ограничивают, 19.7)", ((shop_user_of(carol) or {}).get("attributes") or {}).get("main_admin"), ["true"])

    print("3. «Войти заново» (prompt=login) спрашивает пароль и фактор, auth_time и mfa_at обновляются вместе")
    before = at.get("auth_time", 0)
    time.sleep(2)
    _, q = browser_login("carol", jar=jar2, extra={"prompt": "login"}, otp_shift=1)
    again = claims(tokens(q)["access_token"]) if q else {}
    check("auth_time обновлён", again.get("auth_time", 0) > before, True)
    check("mfa_at обновлён вместе с auth_time", again.get("mfa_at") is not None and abs(again["mfa_at"] - again["auth_time"]) <= 5, True)

    print("4. Сняли отметку главного админа — при следующем входе роли нет")
    dave = add_staff_user(staff, "dave", main_admin=True)
    _, q = browser_login("dave")
    check("пока отметка есть — роль admin есть", "admin" in (claims(tokens(q)["access_token"]).get("role") or []), True)
    user = staff.call("GET", f"/users/{dave}")
    user["attributes"] = {}
    staff.call("PUT", f"/users/{dave}", user)
    for s_ in staff.call("GET", f"/users/{dave}/sessions") or []:
        staff.call("DELETE", f"/sessions/{s_['id']}")
    for u in shop.call("GET", "/users?username=dave&exact=true") or []:
        shop.call("POST", f"/users/{u['id']}/logout")
    _, q = browser_login("dave", otp_shift=1)
    check("отметку сняли — роль admin снята", "admin" in (claims(tokens(q)["access_token"]).get("role") or []), False)
    check("и метка главного админа в аккаунте проекта снята вместе с ней (19.7)", "main_admin" in ((shop_user_of(dave) or {}).get("attributes") or {}), False)

    # Обычный админ проекта (роль admin выдана ему в проекте, он не главный) при входе через staff роль не теряет: раньше стандартный маппер роли при каждом входе снимал её (ревью 19.9).
    erik = add_staff_user(staff, "erik")
    api_client = shop.client("auth-api")
    shop.call("POST", "/users", {"username": "erik-project", "enabled": True, "requiredActions": []})
    erik_shop = shop.call("GET", "/users?username=erik-project&exact=true")[0]["id"]
    shop.call("POST", f"/users/{erik_shop}/federated-identity/staff", {"identityProvider": "staff", "userId": erik, "userName": "erik"})
    shop.call("POST", f"/users/{erik_shop}/role-mappings/clients/{api_client['id']}", [shop.role(api_client["id"], "admin")])
    roles_of_erik = lambda: sorted(r["name"] for r in shop.call("GET", f"/users/{erik_shop}/role-mappings/clients/{api_client['id']}") or [])
    jar_erik, q = browser_login("erik")
    check("обычный админ вошёл через staff в свой аккаунт, роль admin осталась", (q is not None, roles_of_erik()), (True, ["admin"]))
    for shift in (1, -1):
        _, q = browser_login("erik", otp_shift=shift)
        if q:
            break
    check("и после повторного входа роль на месте (раньше маппер снимал её при каждом входе)", (q is not None, roles_of_erik()), (True, ["admin"]))

    print("5. Блокировка рабочего аккаунта: сессия и refresh проекта умирают сразу")
    jar3, q = browser_login("alice", otp_shift=1)
    t = tokens(q)
    userinfo = lambda: call("GET", f"{KC}/realms/{SHOP}/protocol/openid-connect/userinfo", headers={"Authorization": f"Bearer {t['access_token']}"})[0]
    refresh = lambda: call("POST", f"{KC}/realms/{SHOP}/protocol/openid-connect/token",
                           {"grant_type": "refresh_token", "client_id": "check-web", "refresh_token": t["refresh_token"]}, form=True)[0]
    check("до блокировки токен действует", userinfo(), 200)
    # Подделка: чужой токен не завершает сессии.
    forged = ".".join(base64.urlsafe_b64encode(json.dumps(x).encode()).decode().rstrip("=") for x in ({"alg": "RS256"}, {"iss": "x"}, "sig"))
    check("поддельный logout_token отклонён", call("POST", f"{KC}/realms/{SHOP}/platform-staff-logout", {"logout_token": forged}, form=True)[0], 400)
    check("после подделки сессия жива", userinfo(), 200)
    user = staff.call("GET", f"/users/{alice}")
    user["enabled"] = False
    staff.call("PUT", f"/users/{alice}", user)
    staff.call("POST", f"/users/{alice}/logout")
    for _ in range(40):
        if userinfo() != 200:
            break
        time.sleep(0.25)
    check("сессия проекта завершена", userinfo(), 401)
    check("refresh проекта не работает", refresh(), 400)
    check("заблокированную не пускает заново", browser_login("alice", otp_shift=-1)[1], None)

    print("6. «Выйти» в проекте завершает и вход сотрудников (19.4)")
    erin = add_staff_user(staff, "erin")
    jar, q = browser_login("erin")
    t = tokens(q)
    check("до выхода: сессия в staff и в проекте есть", (len(staff.call("GET", f"/users/{erin}/sessions") or []) > 0, bool(t.get("id_token"))), (True, True))
    check("выход браузером с id_token_hint возвращает на адрес возврата", logout_in_browser(jar, t["id_token"]), True)
    check("сессия входа сотрудников завершена", len(staff.call("GET", f"/users/{erin}/sessions") or []), 0)
    check("токен проекта больше не действует", call("GET", f"{KC}/realms/{SHOP}/protocol/openid-connect/userinfo", headers={"Authorization": f"Bearer {t['access_token']}"})[0], 401)
    # Живая сессия пропустила бы любого без формы; после выхода форма обязательна, и с несуществующим логином вход не проходит.
    _, q = browser_login("nobody-here", jar=jar)
    check("после выхода тихого входа нет: прежнему браузеру снова показывают форму", q is None, True)

    # ID-токен живёт столько же, сколько access-токен. По просроченному Keycloak сессию не находит: браузер вернётся на сайт, а вход сотрудников останется живым.
    # Поэтому сервис перед выходом обновляет токены по refresh-токену и выходит со свежим ID-токеном.
    shop.call("PUT", "", {"accessTokenLifespan": 3})
    frank = add_staff_user(staff, "frank")  # отдельный человек: у erin от прежних проверок остались открытые сессии
    jar, q = browser_login("frank")
    t = tokens(q)
    time.sleep(5)
    fresh = call("POST", f"{KC}/realms/{SHOP}/protocol/openid-connect/token",
                 {"grant_type": "refresh_token", "client_id": "check-web", "refresh_token": t["refresh_token"]}, form=True)[1]
    check("обновление по refresh-токену отдаёт свежий id_token", bool(fresh.get("id_token")) if isinstance(fresh, dict) else False, True)
    if isinstance(fresh, dict) and fresh.get("id_token"):
        check("выход со свежим id_token завершает вход сотрудников", (logout_in_browser(jar, fresh["id_token"]), len(staff.call("GET", f"/users/{frank}/sessions") or [])), (True, 0))

    print("7. Права управления — только у рабочих аккаунтов (19.5)")
    api = shop.client("auth-api")
    shop.call("POST", "/users", {"username": "oscar", "enabled": True, "email": "oscar@staff-check.test", "emailVerified": True, "requiredActions": [],
                                 "credentials": [{"type": "password", "value": "Pw-12345-check", "temporary": False}]})
    oscar = shop.call("GET", "/users?username=oscar&exact=true")[0]["id"]
    shop.call("POST", f"/users/{oscar}/role-mappings/clients/{api['id']}", [shop.role(api["id"], "admin")])
    privileged = {"users.roles.manage", "roles.manage", "users.credentials.manage", "sign-in.manage", "services.manage"}

    def permissions_of_oscar():
        status, t = call("POST", f"{KC}/realms/{SHOP}/protocol/openid-connect/token",
                         {"grant_type": "password", "client_id": "check-web", "username": "oscar", "password": "Pw-12345-check", "scope": "openid"}, form=True)
        return set(claims(t["access_token"]).get("permissions") or []) if status == 200 else None

    # Права в токене — активного режима: оба в режиме admin (у главного админа он выбирается при первом входе в админку).
    shop_carol = None
    jar, q = browser_login("carol", jar=jar2)  # живая сессия staff из раздела 3: тихий вход без нового кода (коды TOTP зависят от окна и не годятся для повтора); привязанный аккаунт в проекте появляется при первом входе через staff (логин — служебный, ищем по привязке)
    for u in shop.call("GET", "/users?max=200"):
        if any(link.get("userId") == carol for link in shop.call("GET", f"/users/{u['id']}/federated-identity") or []):
            shop_carol = u
    for found in (shop.call("GET", f"/users/{oscar}"), shop_carol):
        shop.call("PUT", f"/users/{found['id']}", {**found, "attributes": {**(found.get("attributes") or {}), "active_mode": ["admin"]}})
    jar, q = browser_login("carol", jar=jar)  # живая сессия staff в этом браузере: тихий вход, новый код не нужен
    carol_permissions = set(claims(tokens(q)["access_token"]).get("permissions") or []) if q else set()
    check("рабочий аккаунт с ролью admin получает права управления", bool(carol_permissions & privileged), True)
    ordinary = permissions_of_oscar()
    check("обычный аккаунт проекта с той же ролью admin прав управления не получает", (ordinary is not None, ordinary is not None and not (ordinary & privileged)), (True, True))
    check("остальные права обычного аккаунта на месте", ordinary is not None and bool(ordinary & carol_permissions), True)
    # Рабочий аккаунт, вошедший в проект своим паролем на публичной странице (подбор пароля), прав управления не получает: права — только в сессии, начатой через staff (19.9).
    shop.call("PUT", f"/users/{shop_carol['id']}/reset-password", {"type": "password", "value": "Pw-12345-check", "temporary": False}, ok=(200, 204))
    status, t = call("POST", f"{KC}/realms/{SHOP}/protocol/openid-connect/token",
                     {"grant_type": "password", "client_id": "check-web", "username": shop_carol["username"], "password": "Pw-12345-check", "scope": "openid"}, form=True)
    own_password = set(claims(t["access_token"]).get("permissions") or []) if status == 200 else None
    check("привязанный рабочий аккаунт, вошедший в проект паролем, прав управления не получает", (own_password is not None, own_password is not None and not (own_password & privileged)), (True, True))
    check("а в сессии через staff те же права есть (см. выше)", bool(carol_permissions & privileged), True)
    realm = shop.call("GET", "")
    shop.call("PUT", "", {"attributes": {**realm["attributes"], "platform.staff-only-admin": "false"}})
    check("режим выключен — те же права возвращаются (значит, режет именно он)", bool((permissions_of_oscar() or set()) & privileged), True)

    print("8. Подтверждённые адрес и номер из токена staff попадают в аккаунт проекта (19.6)")
    gina = add_staff_user(staff, "gina", phone="+79990000123")
    _, q = browser_login("gina")
    mine = shop_user_of(gina)
    attributes = (mine or {}).get("attributes") or {}
    check("адрес, его подтверждение и номер рабочего аккаунта записаны в аккаунт проекта",
          (attributes.get("staff_email"), attributes.get("staff_email_verified"), attributes.get("staff_phone")),
          (["gina@staff-check.test"], ["true"], ["+79990000123"]))
    check("почта аккаунта проекта подтверждена, как в staff (trustEmail, 20.4)", (mine or {}).get("emailVerified"), True)
    hank = add_staff_user(staff, "hank", email_verified=False)
    _, q = browser_login("hank")
    attributes = (shop_user_of(hank) or {}).get("attributes") or {}
    check("неподтверждённая почта staff передаётся как неподтверждённая", attributes.get("staff_email_verified"), ["false"])
    check("неподтверждённая почта staff не становится подтверждённой в проекте (20.4)", (shop_user_of(hank) or {}).get("emailVerified"), False)
    check("номера нет — атрибута нет", "staff_phone" in attributes, False)
    # Атрибуты ставит только вход сотрудников: человек не может их выставить сам (политика неуправляемых атрибутов).
    check("политика неуправляемых атрибутов проекта — только админ", shop.call("GET", "/users/profile").get("unmanagedAttributePolicy"), "ADMIN_EDIT")

if __name__ == "__main__":
    main()
