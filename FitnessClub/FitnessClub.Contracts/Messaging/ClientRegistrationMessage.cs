
namespace FitnessClub.Contracts.Messaging;

/// <summary>
/// Сообщение о регистрации нового клиента фитнес-клуба.
/// Используется для передачи данных через Apache Kafka.
/// </summary>
public sealed class ClientRegistrationMessage
{
    /// <summary>
    /// Уникальный идентификатор сообщения.
    /// </summary>
    public Guid EventId { get; set; } = Guid.NewGuid();

    /// <summary>
    /// Номер паспорта клиента.
    /// </summary>
    public required string PassportNumber { get; set; }

    /// <summary>
    /// ФИО клиента.
    /// </summary>
    public required string FullName { get; set; }

    /// <summary>
    /// Пол клиента.
    /// </summary>
    public required string Gender { get; set; }

    /// <summary>
    /// Дата рождения клиента.
    /// </summary>
    public DateTime BirthDate { get; set; }

    /// <summary>
    /// Номер телефона клиента.
    /// </summary>
    public required string Phone { get; set; }

    /// <summary>
    /// Дата начала действия абонемента.
    /// </summary>
    public DateTime SubscriptionStartDate { get; set; }

    /// <summary>
    /// Дата окончания действия абонемента.
    /// </summary>
    public DateTime SubscriptionEndDate { get; set; }
}
