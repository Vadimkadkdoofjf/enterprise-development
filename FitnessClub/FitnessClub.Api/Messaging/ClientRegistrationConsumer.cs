using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Confluent.Kafka;
using FitnessClub.Contracts.Dtos;
using FitnessClub.Contracts.Messaging;
using FitnessClub.Contracts.Services;
using FitnessClub.Infrastructure.EfCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace FitnessClub.Api.Messaging;

/// <summary>
/// Получает сообщения о клиентах и записях на занятия из Kafka и сохраняет их в PostgreSQL с защитой от повторной обработки.
/// </summary>
public sealed class ClientRegistrationConsumer(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<ClientRegistrationConsumer> logger)
    : BackgroundService
{
    private const string ClientTopic = "fitnessclub-clients";
    private const string TrainingTopic = "fitnessclub-trainings";

    protected override async Task ExecuteAsync(
        CancellationToken stoppingToken)
    {
        var bootstrapServers =
            configuration["ConnectionStrings:kafka"];

        if (string.IsNullOrWhiteSpace(bootstrapServers))
        {
            throw new InvalidOperationException(
                "Kafka connection string is not configured.");
        }

        var consumerConfig = new ConsumerConfig
        {
            BootstrapServers = bootstrapServers,
            GroupId = "fitnessclub-api",
            AutoOffsetReset = AutoOffsetReset.Earliest,
            EnableAutoCommit = false,
            EnableAutoOffsetStore = false
        };

        while (!stoppingToken.IsCancellationRequested)
        {
            using var consumer = new ConsumerBuilder<string, string>(consumerConfig).Build();
            consumer.Subscribe([ClientTopic, TrainingTopic]);

            try
            {
                while (!stoppingToken.IsCancellationRequested)
                {
                    var result = consumer.Consume(stoppingToken);
                    try
                    {
                        await ProcessMessageAsync(result, stoppingToken);
                    }
                    catch (Exception exception) when (exception is JsonException or ValidationException
                        or ArgumentException { ParamName: "dto" }
                        || exception is DbUpdateException { InnerException: PostgresException
                            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_Clients_PassportNumber" } })
                    {
                        logger.LogWarning(exception, "Отклонено сообщение {Position}.", result.TopicPartitionOffset);
                    }

                    consumer.Commit(result);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Ошибка обработки Kafka. Чтение продолжится с подтверждённого смещения.");
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            }
            finally
            {
                consumer.Close();
            }
        }
    }

    private async Task ProcessMessageAsync(ConsumeResult<string, string> result, CancellationToken cancellationToken)
    {
        var json = result.Message.Value ?? throw new ValidationException("Пустое сообщение.");
        Guid eventId;
        Func<IServiceProvider, Task> save;
        if (result.Topic == ClientTopic)
        {
            var message = JsonSerializer.Deserialize<ClientRegistrationMessage>(json)
                ?? throw new ValidationException("Отсутствуют данные клиента.");
            if (!TryCreateDto(message, out var dto, out var errors))
            {
                throw new ValidationException(string.Join(" ", errors));
            }

            eventId = message.EventId;
            save = services => services.GetRequiredService<IClientService>().CreateAsync(dto!);
        }
        else
        {
            var message = JsonSerializer.Deserialize<TrainingRegistrationMessage>(json);
            if (message?.Training is null)
            {
                throw new ValidationException("Отсутствуют данные занятия.");
            }

            Validator.ValidateObject(message.Training, new ValidationContext(message.Training), true);
            eventId = message.EventId;
            save = services => services.GetRequiredService<ITrainingService>().CreateAsync(message.Training);
        }

        if (eventId == Guid.Empty)
        {
            throw new ValidationException("Отсутствует идентификатор события.");
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        var strategy = scope.ServiceProvider.GetRequiredService<FitnessClubDbContext>().Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async token =>
        {
            await using var attempt = scopeFactory.CreateAsyncScope();
            var context = attempt.ServiceProvider.GetRequiredService<FitnessClubDbContext>();
            await using var transaction = await context.Database.BeginTransactionAsync(token);
            var inserted = await context.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "ProcessedKafkaEvents" ("EventId", "ProcessedAtUtc")
                VALUES ({eventId}, {DateTime.UtcNow}) ON CONFLICT ("EventId") DO NOTHING
                """, token);
            if (inserted > 0)
            {
                await save(attempt.ServiceProvider);
            }

            await transaction.CommitAsync(token);
        }, cancellationToken);

        logger.LogInformation("Обработано событие {EventId} из топика {Topic}.", eventId, result.Topic);
    }

    private static bool TryCreateDto(
        ClientRegistrationMessage message,
        out CreateClientDto? dto,
        out List<string> errors)
    {
        dto = null;
        errors = [];

        if (!Enum.TryParse<GenderDto>(
                message.Gender,
                true,
                out var gender)
            || !Enum.IsDefined(gender))
        {
            errors.Add("Некорректное значение пола.");
            return false;
        }

        dto = new CreateClientDto
        {
            PassportNumber = message.PassportNumber,
            FullName = message.FullName,
            Gender = gender,
            BirthDate = message.BirthDate,
            Phone = message.Phone,
            SubscriptionStartDate = message.SubscriptionStartDate,
            SubscriptionEndDate = message.SubscriptionEndDate
        };

        var validationResults = new List<ValidationResult>();

        var isValid = Validator.TryValidateObject(
            dto,
            new ValidationContext(dto),
            validationResults,
            validateAllProperties: true);

        if (!isValid)
        {
            errors.AddRange(
                validationResults.Select(
                    result => result.ErrorMessage
                        ?? "Ошибка валидации."));
        }

        return isValid;
    }
}
