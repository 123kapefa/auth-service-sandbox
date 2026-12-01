using AuthService.Domain.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AuthService.Infrastructure.Postgres.Events;

public sealed class EventSubscriptionConfiguration : IEntityTypeConfiguration<EventSubscription>
{
    public void Configure(EntityTypeBuilder<EventSubscription> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable("event_subscriptions");
        builder.HasKey(subscription => subscription.Id);
        builder.Property(subscription => subscription.Id).ValueGeneratedNever(); // GUID v7 — из домена
        builder.Property(subscription => subscription.Name).HasMaxLength(EventSubscription.MAX_NAME_LENGTH).IsRequired();
        builder.Property(subscription => subscription.Url).HasMaxLength(EventSubscription.MAX_URL_LENGTH).IsRequired();
        builder.Property(subscription => subscription.EventTypes).HasColumnType("text[]").IsRequired();
        builder.Property(subscription => subscription.App).HasMaxLength(EventSubscription.MAX_APP_LENGTH);
        builder.Property(subscription => subscription.ProtectedSecret).IsRequired();
        builder.Property(subscription => subscription.LastError).HasMaxLength(EventSubscription.MAX_ERROR_LENGTH);
    }
}

public sealed class ProcessedExternalEventConfiguration : IEntityTypeConfiguration<ProcessedExternalEvent>
{
    public void Configure(EntityTypeBuilder<ProcessedExternalEvent> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable("processed_external_events");
        builder.HasKey(processed => processed.Fingerprint);
        builder.Property(processed => processed.Fingerprint).HasMaxLength(ProcessedExternalEvent.MAX_FINGERPRINT_LENGTH).ValueGeneratedNever();
        builder.HasIndex(processed => processed.OccurredAt); // очистка по сроку
    }
}

public sealed class ExternalEventCursorConfiguration : IEntityTypeConfiguration<ExternalEventCursor>
{
    public void Configure(EntityTypeBuilder<ExternalEventCursor> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable("external_event_cursors");
        builder.HasKey(cursor => cursor.Source);
        builder.Property(cursor => cursor.Source).HasMaxLength(50).ValueGeneratedNever();
    }
}
