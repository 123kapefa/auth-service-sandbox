"""
Проверка паролей по базам утечек (17.3): политика паролей realm platformPwned (плагин code-login) — пароль из известных утечек нельзя
установить или сменить на него (страницы Keycloak, «Забыли пароль», Admin API); вход по уже существующему паролю не меняется. Миграция
добавляет политику в политику паролей проекта, если её там ещё нет, остальные правила не трогает. Админ проекта может выключить её
в админке («Вход и коды»): миграция применяется один раз и выключенное обратно не включает. Идемпотентна: политика уже есть — ничего
не меняется. Образ Keycloak — этапа 17.
"""
POLICY = "platformPwned"


def apply(admin):
    current = admin.call("GET", "").get("passwordPolicy") or ""
    entries = [entry.strip() for entry in current.split(" and ") if entry.strip()]
    if any(entry == POLICY or entry.startswith(POLICY + "(") for entry in entries):
        return f"политика {POLICY} уже есть: {current}"
    policy = " and ".join(entries + [f"{POLICY}(on)"])
    admin.call("PUT", "", {"passwordPolicy": policy})
    return f"политика паролей: {policy}"
