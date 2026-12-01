using AuthService.Client;
using AuthService.Events;

namespace Notifications;

/// <summary>
/// Реакция на событие сервиса входа <c>user.blocked</c> (пакет Platform.AuthService.Events): покупателя заблокировали — «Уведомления» сами сообщают ему об этом,
/// никто не вызывает их API. Подпись и повторы пакет уже проверил: обработчик вызывается один раз на событие (при сбое — снова, поэтому уведомление не должно
/// уходить дважды: ошибка выбрасывается только до отправки).
/// </summary>
internal sealed class BlockedUserNotifier(IAuthServiceClient authService, Delivery delivery, NotificationLog log) : IAuthServiceEventHandler
{
    public async Task HandleAsync(AuthServiceEvent authEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(authEvent);

        // Кому и куда писать — по-прежнему у сервиса входа (ключ «Уведомлений», service.users.read).
        var user = await authService.GetUserAsync(authEvent.UserId, cancellationToken);
        if (user.IsFailure)
        {
            throw new InvalidOperationException("Не удалось получить пользователя для уведомления о блокировке.");
        }

        string text = authEvent.Data.ValueKind == System.Text.Json.JsonValueKind.Object
            && authEvent.Data.TryGetProperty("reason", out System.Text.Json.JsonElement reason)
            && reason.ValueKind == System.Text.Json.JsonValueKind.String
            && !string.IsNullOrWhiteSpace(reason.GetString())
                ? $"Ваш аккаунт заблокирован. Причина: {Clean(reason.GetString()!)}"
                : "Ваш аккаунт заблокирован. Если это ошибка, обратитесь в поддержку магазина.";

        log.Add(await delivery.SendAsync(user.Value, text, "auth-service:" + authEvent.Type, cancellationToken));
    }

    // Причина вводится человеком: переводы строк и управляющие символы ломают тему письма и строки журнала.
    private static string Clean(string value) =>
        new([.. value.Select(symbol => char.IsControl(symbol) ? ' ' : symbol).Take(200)]);
}
