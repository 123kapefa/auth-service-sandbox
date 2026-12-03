"""
Привязка внешнего входа подтверждением кодом (17.4). В сценарии «platform link existing» (Госуслуги или Яндекс ID нашли
существующую учётную запись) шаг «пароль от неё» platform-link-password заменяется шагом platform-link-confirm: у кого есть
пароль, которым можно войти, — тот же пароль, как раньше; у кого пароля нет — код на подтверждённую почту или номер
этой учётной записи. Образ Keycloak — этапа 17 (плагин с шагом). Новые проекты получают сценарий из шаблона realm.
Идемпотентна: по реальному состоянию сценария, а не по метке — оборванный прогон при повторе достраивается.
Откат образа до версии без шага: вернуть platform-link-password (удалить platform-link-confirm и добавить его обратно:
в админке Keycloak «Authentication» → «platform link existing»), иначе привязка внешнего входа перестанет работать.
"""
from urllib.parse import quote

FLOW = "platform link existing"
OLD = "platform-link-password"
NEW = "platform-link-confirm"


def executions(admin):
    return admin.call("GET", f"/authentication/flows/{quote(FLOW)}/executions")


def apply(admin):
    # Сценарий вложенный (не верхнего уровня): в списке /authentication/flows его нет — спрашиваем шаги напрямую.
    items = admin.call("GET", f"/authentication/flows/{quote(FLOW)}/executions", ok=(404,))
    if items is None:
        # Сценарий внешнего входа не настроен в этом проекте — привязки нет, менять нечего.
        return f"сценария «{FLOW}» нет — пропущено"
    if not any(e.get("providerId") == NEW for e in items):
        admin.call("POST", f"/authentication/flows/{quote(FLOW)}/executions/execution", {"provider": NEW})
    for old in [e for e in executions(admin) if e.get("providerId") == OLD]:
        admin.call("DELETE", f"/authentication/executions/{old['id']}")

    new = next(e for e in executions(admin) if e.get("providerId") == NEW)
    if new.get("requirement") != "REQUIRED":
        new["requirement"] = "REQUIRED"
        admin.call("PUT", f"/authentication/flows/{quote(FLOW)}/executions", new)
    return f"в сценарии «{FLOW}» шаг {OLD} заменён на {NEW}"
