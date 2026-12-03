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
    # Сценарий вложенный (не верхнего уровня): в списке /authentication/flows его нет — спрашиваем шаги напрямую. Любой
    # неуспех (в том числе 404) — ошибка с понятным текстом: сценария нет — привязка внешнего входа в этом проекте не настроена,
    # тихо пропускать нельзя (проект остался бы на версии без шага, а мигратор показал бы успех).
    try:
        items = executions(admin)
    except SystemExit as error:
        raise SystemExit(f"Сценарий «{FLOW}» не прочитан ({error}): миграция 0011 не может заменить шаг привязки внешнего входа. "
                         f"Проверьте, что сценарий есть в проекте (шаблон realm), и запустите мигратор снова.")

    # Порядок важен для безопасности: привязка не должна ни на миг остаться без подтверждения. Сначала новый шаг, СРАЗУ
    # REQUIRED (POST создаёт его выключенным), и только потом удаляется старый — короткое время в сценарии два шага
    # (и пароль, и подтверждение), но не ноль.
    if not any(e.get("providerId") == NEW for e in items):
        admin.call("POST", f"/authentication/flows/{quote(FLOW)}/executions/execution", {"provider": NEW})
    new = next((e for e in executions(admin) if e.get("providerId") == NEW), None)
    if new is None:
        raise SystemExit(f"Шаг {NEW} не появился в сценарии «{FLOW}» после создания: образ Keycloak без плагина этапа 17?")
    if new.get("requirement") != "REQUIRED":
        new["requirement"] = "REQUIRED"
        admin.call("PUT", f"/authentication/flows/{quote(FLOW)}/executions", new)
    for old in [e for e in executions(admin) if e.get("providerId") == OLD]:
        admin.call("DELETE", f"/authentication/executions/{old['id']}")
    return f"в сценарии «{FLOW}» шаг {OLD} заменён на {NEW}"
