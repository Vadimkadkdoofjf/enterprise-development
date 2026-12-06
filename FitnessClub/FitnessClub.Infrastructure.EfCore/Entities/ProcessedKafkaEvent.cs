namespace FitnessClub.Infrastructure.EfCore.Entities;

/// <summary>
/// Информация об обработанном сообщении Kafka.
/// </summary>
public sealed class ProcessedKafkaEvent
{
    /// <summary>
    /// Уникальный идентификатор события.
    /// </summary>
    public Guid EventId { get; set; }

    /// <summary>
    /// Дата и время обработки события в UTC.
    /// </summary>
    public DateTime ProcessedAtUtc { get; set; }
}
