using FitnessClub.Contracts.Dtos;

namespace FitnessClub.Contracts.Messaging;

/// <summary>Сообщение о записи клиента на персональное занятие.</summary>
public sealed class TrainingRegistrationMessage
{
    /// <summary>Уникальный идентификатор сообщения.</summary>
    public required Guid EventId { get; set; }

    /// <summary>Данные новой записи на занятие.</summary>
    public required CreateTrainingDto Training { get; set; }
}
