"""
Персональные данные в логах (15.4): штатный слушатель Keycloak jboss-logging пишет в лог сервера события входа вместе с
username (у нас это телефон или почта) и IP — в обычный WARN-лог попадают номера людей. Заменяем его слушателем плагина
platform-event-log: тот же журнал (тип, ошибка, приложение, id пользователя, идентификатор трассы), но без логина и IP. Сами
события остаются в базе Keycloak (срок — eventsExpiration), их читает журнал входов админки. Слушатели, настроенные
вручную (email и др.), не трогаем. Идемпотентна. Образ Keycloak — этапа 15.
"""
LISTENER = "jboss-logging"
REPLACEMENT = "platform-event-log"


def apply(admin):
    realm = admin.call("GET", "")
    listeners = list(realm.get("eventsListeners") or [])
    if LISTENER not in listeners:
        return "слушателя jboss-logging нет — без изменений"
    listeners = [name for name in listeners if name != LISTENER]
    if REPLACEMENT not in listeners:
        listeners.append(REPLACEMENT)
    admin.call("PUT", "", {"eventsListeners": listeners})
    return "слушатель jboss-logging заменён на platform-event-log (логин и IP не пишутся в лог)"
