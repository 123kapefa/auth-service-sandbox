using AuthService.Domain.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AuthService.Infrastructure.Postgres.Outbox;

public sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    // Не доставлено и не «мертво»: именно такие строки ищет и считает доставка; доставленных потом много, индекс по ним не нужен.
    private const string OPEN = "delivered_at IS NULL AND dead_at IS NULL";

    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable("outbox_messages");
        builder.HasKey(message => message.Id);
        builder.Property(message => message.Id).ValueGeneratedNever(); // GUID v7 — из домена: один и тот же при повторной доставке
        builder.Property(message => message.Sequence).ValueGeneratedOnAdd().UseIdentityAlwaysColumn();
        builder.Property(message => message.Type).HasMaxLength(OutboxMessage.MAX_TYPE_LENGTH).IsRequired();
        builder.Property(message => message.Key).HasMaxLength(OutboxMessage.MAX_KEY_LENGTH).IsRequired();
        builder.Property(message => message.Payload).HasColumnType("jsonb").IsRequired();
        builder.Property(message => message.LastError).HasMaxLength(OutboxMessage.MAX_ERROR_LENGTH);

        // Порядок по ключу и поиск того, что пора доставлять.
        // ORDER BY sequence LIMIT идёт по открытым строкам, а не по всей таблице вместе с доставленным за неделю.
        builder.HasIndex(message => message.Sequence).HasFilter(OPEN);
        builder.HasIndex(message => new { message.Key, message.Sequence }).HasFilter(OPEN);
        builder.HasIndex(message => message.NextAttemptAt).HasFilter(OPEN);
        builder.HasIndex(message => message.DeliveredAt); // очистка доставленного по сроку
    }
}
