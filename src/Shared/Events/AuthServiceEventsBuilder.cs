using Microsoft.Extensions.DependencyInjection;

namespace AuthService.Events;

/// <summary>Обработчик событий; создаётся на каждый запрос, поэтому может брать зависимости из контейнера (в том числе scoped).</summary>
public interface IAuthServiceEventHandler
{
    Task HandleAsync(AuthServiceEvent authEvent, CancellationToken cancellationToken);
}

/// <summary>Регистрация обработчиков по типам событий.</summary>
public sealed class AuthServiceEventsBuilder
{
    private readonly List<Registration> _handlers = [];

    internal IReadOnlyList<Registration> Handlers => _handlers;

    /// <summary>Обработчик-функция для типа (например, <see cref="AuthEventTypes.USER_BLOCKED"/>). На один тип можно несколько обработчиков: они вызываются по порядку.</summary>
    public AuthServiceEventsBuilder On(string type, Func<AuthServiceEvent, CancellationToken, Task> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentNullException.ThrowIfNull(handler);
        _handlers.Add(new Registration(type, (_, authEvent, cancellationToken) => handler(authEvent, cancellationToken)));
        return this;
    }

    /// <summary>Обработчик — класс, который берётся из контейнера (или создаётся по конструктору) на каждое событие.</summary>
    public AuthServiceEventsBuilder On<THandler>(string type)
        where THandler : IAuthServiceEventHandler
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        _handlers.Add(new Registration(type, (provider, authEvent, cancellationToken) =>
            ActivatorUtilities.GetServiceOrCreateInstance<THandler>(provider).HandleAsync(authEvent, cancellationToken)));
        return this;
    }

    internal sealed record Registration(string Type, Func<IServiceProvider, AuthServiceEvent, CancellationToken, Task> Handle);
}

/// <summary>Реестр: тип → обработчики. Тип без обработчиков — не ошибка, событие подтверждается и пропускается.</summary>
internal sealed class AuthServiceEventHandlers(AuthServiceEventsBuilder builder)
{
    public bool IsHandled(string type) => builder.Handlers.Any(handler => string.Equals(handler.Type, type, StringComparison.Ordinal));

    public async Task DispatchAsync(IServiceProvider provider, AuthServiceEvent authEvent, CancellationToken cancellationToken)
    {
        foreach (AuthServiceEventsBuilder.Registration handler in builder.Handlers)
        {
            if (string.Equals(handler.Type, authEvent.Type, StringComparison.Ordinal))
            {
                await handler.Handle(provider, authEvent, cancellationToken);
            }
        }
    }
}
