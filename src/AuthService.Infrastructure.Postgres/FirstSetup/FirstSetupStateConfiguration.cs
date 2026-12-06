using AuthService.Domain.FirstSetup;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AuthService.Infrastructure.Postgres.FirstSetup;

public sealed class FirstSetupStateConfiguration : IEntityTypeConfiguration<FirstSetupState>
{
    public void Configure(EntityTypeBuilder<FirstSetupState> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable("first_setup", table => table.HasCheckConstraint("ck_first_setup_single_row", "id = 1"));
        builder.HasKey(state => state.Id);
        builder.Property(state => state.Id).ValueGeneratedNever();
        builder.Property(state => state.CodeHash).HasMaxLength(FirstSetupState.HASH_LENGTH).IsFixedLength().IsRequired();
    }
}
