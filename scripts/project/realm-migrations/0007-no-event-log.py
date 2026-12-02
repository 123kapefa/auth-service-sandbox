"""
Персональные данные в логах (15.4): штатный слушатель Keycloak jboss-logging пишет в лог сервера события входа вместе с
username (у нас это телефон или почта) и IP — в обычный WARN-лог попадают номера людей. Слушатель убираем из realm:
сами события остаются в базе Keycloak (срок — eventsExpiration), их читает журнал входов админки, а метрики и оповещения
сервиса от лога Keycloak не зависят. Идемпотентна: слушателя нет — ничего не меняется. Образ Keycloak — этапа 15.
"""
LISTENER = "jboss-logging"


def apply(admin):
    realm = admin.call("GET", "")
    listeners = realm.get("eventsListeners") or []
    if LISTENER not in listeners:
        return "слушателя jboss-logging нет — без изменений"
    admin.call("PUT", "", {"eventsListeners": [name for name in listeners if name != LISTENER]})
    return "слушатель событий jboss-logging убран (номера и почты не пишутся в лог)"
