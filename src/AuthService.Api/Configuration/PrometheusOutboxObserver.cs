using AuthService.Core.Abstractions;
using Prometheus;

namespace AuthService.Api.Configuration;

/// <summary>
/// Состояние очереди доставки как метрики (14.1): <c>auth_outbox_pending</c> — сколько сообщений ждёт, <c>auth_outbox_oldest_pending_age_seconds</c> —
/// сколько ждёт самое старое (растёт — получатель не принимает или Keycloak недоступен), <c>auth_outbox_dead</c> — сколько признано недоставляемыми.
/// Счётчики исходов (<c>auth_outbox_messages_total{result}</c>) идут через общий мост метрик.
/// </summary>
public sealed class PrometheusOutboxObserver : IOutboxObserver
{
    private readonly Gauge _pending = Metrics.CreateGauge("auth_outbox_pending", "Сколько сообщений очереди доставки ждёт отправки.");

    private readonly Gauge _oldest = Metrics.CreateGauge(
        "auth_outbox_oldest_pending_age_seconds", "Сколько секунд ждёт самое старое недоставленное сообщение (0 — очередь пуста).");

    private readonly Gauge _dead = Metrics.CreateGauge("auth_outbox_dead", "Сколько сообщений признано недоставляемыми и ждёт разбора.");

    public void Updated(OutboxState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        _pending.Set(state.Pending);
        _oldest.Set(state.OldestPendingAgeSeconds);
        _dead.Set(state.Dead);
    }
}
