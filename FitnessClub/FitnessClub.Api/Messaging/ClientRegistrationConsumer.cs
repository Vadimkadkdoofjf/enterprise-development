using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Confluent.Kafka;
using FitnessClub.Contracts.Dtos;
using FitnessClub.Contracts.Messaging;
using FitnessClub.Contracts.Services;
using Microsoft.EntityFrameworkCore;

namespace FitnessClub.Api.Messaging;

/// <summary>
/// Получает сообщения о регистрации клиентов из Kafka
/// и сохраняет их в базе данных.
/// </summary>
public sealed class ClientRegistrationConsumer(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<ClientRegistrationConsumer> logger)
    : BackgroundService
{
    private const string Topic = "fitnessclub-clients";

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

        using var consumer = new ConsumerBuilder<string, string>(
            consumerConfig).Build();

        consumer.Subscribe(Topic);

        logger.LogInformation(
            "Kafka Consumer подписан на топик {Topic}.", Topic);

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                ConsumeResult<string, string>? result;

                try
                {
                    result = consumer.Consume(stoppingToken);
                }
                catch (ConsumeException exception)
                {
                    logger.LogError(
                        exception,
                        "Ошибка получения сообщения из Kafka.");

                    await Task.Delay(
                        TimeSpan.FromSeconds(2),
                        stoppingToken);

                    continue;
                }

                if (result?.Message?.Value is null)
                {
                    continue;
                }

                ClientRegistrationMessage? message;

                try
                {
                    message = JsonSerializer.Deserialize<ClientRegistrationMessage>(
                        result.Message.Value);
                }
                catch (JsonException exception)
                {
                    logger.LogWarning(
                        exception,
                        "Получено некорректное JSON-сообщение. Offset: {Offset}",
                        result.Offset);

                    consumer.Commit(result);
                    continue;
                }

                if (message is null)
                {
                    logger.LogWarning(
                        "Получено пустое сообщение. Offset: {Offset}",
                        result.Offset);

                    consumer.Commit(result);
                    continue;
                }

                if (!TryCreateDto(message, out var dto, out var errors))
                {
                    logger.LogWarning(
                        "Сообщение {EventId} отклонено: {Errors}",
                        message.EventId,
                        string.Join(" ", errors));

                    consumer.Commit(result);
                    continue;
                }

                await SaveClientWithRetryAsync(
                    consumer,
                    result,
                    message,
                    dto!,
                    stoppingToken);
            }
        }
        catch (OperationCanceledException)
            when (stoppingToken.IsCancellationRequested)
        {
            logger.LogInformation(
                "Kafka Consumer завершает работу.");
        }
        finally
        {
            consumer.Close();
        }
    }

    private async Task SaveClientWithRetryAsync(
        IConsumer<string, string> consumer,
        ConsumeResult<string, string> result,
        ClientRegistrationMessage message,
        CreateClientDto dto,
        CancellationToken cancellationToken)
    {
        var attempt = 0;

        while (!cancellationToken.IsCancellationRequested)
        {
            attempt++;

            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();

                var clientService = scope.ServiceProvider
                    .GetRequiredService<IClientService>();

                var client = await clientService.CreateAsync(dto);

                consumer.Commit(result);

                logger.LogInformation(
                    "Клиент {ClientId} сохранён. EventId: {EventId}",
                    client.Id,
                    message.EventId);

                return;
            }
            catch (ArgumentException exception)
            {
                logger.LogWarning(
                    exception,
                    "Данные клиента {EventId} отклонены.",
                    message.EventId);

                consumer.Commit(result);
                return;
            }
            catch (DbUpdateException exception)
            {
                logger.LogError(
                    exception,
                    "Ошибка БД при обработке {EventId}. " +
                    "Повторная попытка: {Attempt}",
                    message.EventId,
                    attempt);

                await Task.Delay(
                    TimeSpan.FromSeconds(Math.Min(attempt * 2, 30)),
                    cancellationToken);
            }
        }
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
                validationResults
                    .Select(result => result.ErrorMessage ?? "Ошибка валидации."));
        }

        return isValid;
    }
}
