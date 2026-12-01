using AuthService.Domain.AccountDeletion;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AuthService.Infrastructure.Postgres.AccountDeletion;

public sealed class AccountDeletionRequestConfiguration : IEntityTypeConfiguration<AccountDeletionRequest>
{
    public void Configure(EntityTypeBuilder<AccountDeletionRequest> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable("account_deletion_requests");
        builder.HasKey(request => request.Id);
        builder.Property(request => request.Id).ValueGeneratedNever();
        builder.Property(request => request.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(request => request.BlockedApps).HasColumnType("text[]").IsRequired();

        // У человека не больше одного ожидающего запроса: повторный запрос не плодит записи (и два одновременных — один).
        builder.HasIndex(request => request.UserId).IsUnique().HasFilter("status = 'Pending'");

        // Выборка «пора удалять»: ожидающие по сроку.
        builder.HasIndex(request => request.ScheduledAt).HasFilter("status = 'Pending'");

        // Последний запрос человека (состояние в кабинете).
        builder.HasIndex(request => new { request.UserId, request.RequestedAt });
    }
}
