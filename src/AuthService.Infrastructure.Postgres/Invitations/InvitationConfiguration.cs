using AuthService.Domain.Invitations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AuthService.Infrastructure.Postgres.Invitations;

public sealed class InvitationConfiguration : IEntityTypeConfiguration<Invitation>
{
    public void Configure(EntityTypeBuilder<Invitation> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable("invitations");
        builder.HasKey(invitation => invitation.Id);
        builder.Property(invitation => invitation.Id).ValueGeneratedNever();
        builder.Property(invitation => invitation.ClientId).HasMaxLength(Invitation.MAX_CLIENT_ID_LENGTH).IsRequired();
        builder.Property(invitation => invitation.Roles).HasColumnType("text[]").IsRequired();
        builder.Property(invitation => invitation.Channel).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(invitation => invitation.Address).HasMaxLength(Invitation.MAX_ADDRESS_LENGTH).IsRequired();
        builder.Property(invitation => invitation.TokenHash).HasMaxLength(Invitation.TOKEN_HASH_LENGTH).IsFixedLength().IsRequired();
        builder.Property(invitation => invitation.InvitedByName).HasMaxLength(Invitation.MAX_NAME_LENGTH);
        builder.Property(invitation => invitation.Status).HasConversion<string>().HasMaxLength(16).IsRequired();

        // По хешу токена открывают ссылку; хеш уникален.
        builder.HasIndex(invitation => invitation.TokenHash).IsUnique();

        // Список приложения — новые сверху.
        builder.HasIndex(invitation => new { invitation.ClientId, invitation.CreatedAt });

        // На один адрес в приложении — не больше одного ожидающего приглашения: повторное создание не плодит ссылки (повторная отправка обновляет ту же).
        builder.HasIndex(invitation => new { invitation.ClientId, invitation.Channel, invitation.Address })
            .IsUnique()
            .HasFilter("status = 'Pending'");
    }
}
