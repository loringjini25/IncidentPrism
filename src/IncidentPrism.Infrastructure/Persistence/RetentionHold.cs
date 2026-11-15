using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using IncidentPrism.Infrastructure.Persistence.Incidents;

namespace IncidentPrism.Infrastructure.Persistence;

internal sealed class RetentionHold
{
    public long IncidentId { get; init; }
    public DateTimeOffset HeldUtc { get; init; }
}

internal sealed class RetentionHoldConfiguration : IEntityTypeConfiguration<RetentionHold>
{
    public void Configure(EntityTypeBuilder<RetentionHold> builder)
    {
        builder.ToTable("RetentionHolds");
        builder.HasKey(item => item.IncidentId);
        builder.Property(item => item.IncidentId).ValueGeneratedNever();
        builder.HasOne<Incident>().WithOne().HasForeignKey<RetentionHold>(item => item.IncidentId).OnDelete(DeleteBehavior.NoAction);
    }
}
