using AuthService.Domain.AccountDeletion;
using AuthService.Domain.AuditLog;
using AuthService.Domain.Events;
using AuthService.Domain.FirstSetup;
using AuthService.Domain.Invitations;
using AuthService.Domain.Outbox;
using AuthService.Domain.ServiceKeys;
using AuthService.Domain.Sessions;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;

namespace AuthService.Infrastructure.Postgres;

public sealed class AuthDbContext(DbContextOptions<AuthDbContext> options) : DbContext(options), IDataProtectionKeyContext
{
    public const string SCHEMA = "auth";

    /// <summary>Таблица истории миграций — одна и та же во время работы и в дизайн-тайме (иначе snapshot разъедется).</summary>
    public const string MIGRATIONS_HISTORY_TABLE = "__ef_migrations_history";

    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    /// <summary>Очередь доставки событий (outbox, 14.1): пишется вместе с журналом, доставляется фоном с повторами.</summary>
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    /// <summary>Подписки сервисов проекта на события пользователя и доступа (14.2).</summary>
    public DbSet<EventSubscription> EventSubscriptions => Set<EventSubscription>();

    /// <summary>Какие события Keycloak уже взяты (отпечатки) и до какого времени прочитан его журнал (14.2).</summary>
    public DbSet<ProcessedExternalEvent> ProcessedExternalEvents => Set<ProcessedExternalEvent>();

    public DbSet<ExternalEventCursor> ExternalEventCursors => Set<ExternalEventCursor>();
    /// <summary>Приглашения сотрудников (14.7): хеш токена ссылки, роли приложения, адрес, срок и состояние.</summary>
    public DbSet<Invitation> Invitations => Set<Invitation>();

    /// <summary>Запросы людей на удаление своего аккаунта (15.3): без телефона и почты, только id и даты.</summary>
    public DbSet<AccountDeletionRequest> AccountDeletionRequests => Set<AccountDeletionRequest>();

    public DbSet<ServiceKey> ServiceKeys => Set<ServiceKey>();

    /// <summary>С какого устройства начата сессия сервера входа (раздел «Устройства» кабинета).</summary>
    public DbSet<LoginDevice> LoginDevices => Set<LoginDevice>();

    /// <summary>Первичная настройка: хеш одноразового кода, срок, попытки (одна строка, ADR 0035).</summary>
    public DbSet<FirstSetupState> FirstSetup => Set<FirstSetupState>();

    /// <summary>
    /// Ключи DataProtection (шифрование state входа, токенов управления ключами сервисов): в базе, а не в памяти —
    /// иначе после рестарта или на втором экземпляре зашифрованное не прочитать.
    /// </summary>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    /// <summary>Общие настройки Npgsql: схема истории миграций и сборка с миграциями.</summary>
    public static void ConfigureNpgsql(NpgsqlDbContextOptionsBuilder npgsql)
    {
        ArgumentNullException.ThrowIfNull(npgsql);
        npgsql.MigrationsHistoryTable(MIGRATIONS_HISTORY_TABLE, SCHEMA);
        npgsql.MigrationsAssembly(typeof(AuthDbContext).Assembly.GetName().Name);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(SCHEMA);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AuthDbContext).Assembly);
        base.OnModelCreating(modelBuilder);
    }
}
