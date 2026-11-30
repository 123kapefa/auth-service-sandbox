using AuthService.Infrastructure.Keycloak;
using StackExchange.Redis;

namespace AuthService.Api.Configuration;

/// <summary>
/// Сообщения реплик друг другу об изменении каталога приложения (13.7): pub/sub Redis, канал <c>auth:catalog:changed</c>, в сообщении — только client_id
/// приложения. Работает через тот же Redis, что и отзыв токенов; пользователю Redis сервиса нужны права <c>publish</c> и <c>subscribe</c> на этот канал
/// (deploy/redis/redis.conf.example). Нет связи или прав — реплики не сообщают друг другу, и каталог на других репликах обновляется через срок кэша
/// (<c>Keycloak:CatalogCacheSeconds</c>); запись роли и вход от этого не страдают.
/// </summary>
internal sealed class RedisCatalogChanges(IConnectionMultiplexer redis, ILogger<RedisCatalogChanges> logger) : ICatalogChanges
{
    public const string CHANNEL = "auth:catalog:changed";

    public void Publish(string clientId) =>
        redis.GetSubscriber().Publish(RedisChannel.Literal(CHANNEL), clientId, CommandFlags.FireAndForget);

    public void Subscribe(Action<string> onChanged)
    {
        ArgumentNullException.ThrowIfNull(onChanged);
        try
        {
            // Клиент сам подписывается заново после обрыва соединения.
            redis.GetSubscriber().Subscribe(RedisChannel.Literal(CHANNEL), (_, message) =>
            {
                if (message.HasValue)
                {
                    onChanged(message.ToString());
                }
            });
        }
        catch (RedisException exception)
        {
            LogSubscribeFailed(logger, CHANNEL, exception);
        }
    }

    private static readonly Action<ILogger, string, Exception?> LogSubscribeFailed =
        LoggerMessage.Define<string>(LogLevel.Warning, new EventId(1, "CatalogChangesSubscribeFailed"),
            "Не удалось подписаться на канал {Channel}: изменения каталога других реплик будут видны через срок кэша (проверьте права пользователя Redis).");
}
