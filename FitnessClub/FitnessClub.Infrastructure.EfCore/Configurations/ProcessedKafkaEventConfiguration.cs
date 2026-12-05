
using FitnessClub.Infrastructure.EfCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FitnessClub.Infrastructure.EfCore.Configurations;

/// <summary>
/// Конфигурация таблицы обработанных сообщений Kafka.
/// </summary>
public sealed class ProcessedKafkaEventConfiguration
    : IEntityTypeConfiguration<ProcessedKafkaEvent>
{
    public void Configure(EntityTypeBuilder<ProcessedKafkaEvent> builder)
    {
        builder.ToTable("ProcessedKafkaEvents");

        builder.HasKey(entity => entity.EventId);

        builder.Property(entity => entity.EventId)
            .ValueGeneratedNever();

        builder.Property(entity => entity.ProcessedAtUtc)
            .HasColumnType("timestamp with time zone")
            .IsRequired();
    }
}
