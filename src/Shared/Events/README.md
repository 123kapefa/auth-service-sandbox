# Platform.AuthService.Events

Приём событий сервиса входа (вебхуков) в сервисе .NET: проверка подписи и свежести, защита от повторов, обработчики по типам событий. Ошибки — в едином формате сервиса (`ApiError`).

## Подключение

```csharp
builder.Services.AddAuthServiceEvents(builder.Configuration, events => events
    .On(AuthEventTypes.USER_BLOCKED, async (authEvent, cancellationToken) => { /* authEvent.UserId, authEvent.Data */ })
    .On<MyRolesHandler>(AuthEventTypes.USER_ROLES_CHANGED)); // класс: IAuthServiceEventHandler, зависимости из контейнера

var app = builder.Build();
app.MapAuthServiceEvents(); // POST AuthServiceEvents:Path (по умолчанию /auth/events), без токена — вход по подписи
```

Настройки, секция `AuthServiceEvents`:

| Параметр | По умолчанию | Смысл |
| --- | --- | --- |
| `SigningSecret` | обязателен | ключ подписки (`whsec_…`), показывается один раз при создании подписки |
| `PreviousSigningSecret` | нет | прежний ключ на время перевыпуска: принимаются оба |
| `Path` | `/auth/events` | адрес приёма; его же указывают в подписке |
| `ToleranceSeconds` | 300 | допустимое расхождение времени в подписи |
| `DeduplicationMinutes` | 1440 | сколько помнить обработанные id событий |
| `MaxBodyBytes` | 65536 | предел размера тела |

## Что проверяется

1. Размер тела.
2. `X-Auth-Signature: v1=hex(HMAC-SHA256(ключ, "{X-Auth-Timestamp}.{тело}"))` (сравнение за постоянное время) и свежесть `X-Auth-Timestamp`.
3. Повтор по `id` события: уже обработанное подтверждается `204` без вызова обработчика.
4. Тип без обработчика подтверждается `204` и пропускается (иначе сервис повторял бы доставку).

Обработчик упал — `500 events.handler_failed` (`behavior: Transient`), id освобождается, сервис повторит доставку. Обработчик должен быть безопасен к повторам: доставка «хотя бы раз».

Коды ошибок: `events.signature_missing`, `events.signature_invalid`, `events.timestamp_expired` (все 401), `events.body_invalid` (400), `request.too_large` (413), `events.handler_failed` (500).

## Несколько экземпляров

Память процесса, в которой хранятся id, у каждого экземпляра своя. Для общего хранилища (Redis и т. п.) реализуйте `IEventDeduplicator` (`TryBeginAsync` / `CompleteAsync` / `ReleaseAsync`) и зарегистрируйте до `AddAuthServiceEvents`.
