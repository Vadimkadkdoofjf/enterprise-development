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
/// Получает сообщения о регистрации клиентов из Kafka
/// и сохраняет их в PostgreSQL с защитой от повторной обработки.
/// </summary>
public sealed class ClientRegistrationConsumer(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<ClientRegistrationConsumer> logger)
    : BackgroundService
{
    private const string Topic = "fitnessclub-clients";
    private const int MaxSaveAttempts = 5;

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
            "Kafka Consumer подписан на топик {Topic}.",
            Topic);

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
                    message =
                        JsonSerializer.Deserialize<ClientRegistrationMessage>(
                            result.Message.Value);
                }
                catch (JsonException exception)
                {
                    logger.LogWarning(
                        exception,
                        "Некорректное JSON-сообщение. Offset: {Offset}",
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

                if (message.EventId == Guid.Empty)
                {
                    logger.LogWarning(
                        "Получено сообщение без EventId. Offset: {Offset}",
                        result.Offset);

                    consumer.Commit(result);
                    continue;
                }

                if (!TryCreateDto(
                        message,
                        out var dto,
                        out var errors))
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
        for (var attempt = 1; attempt <= MaxSaveAttempts; attempt++)
        {
            await using var scope = scopeFactory.CreateAsyncScope();

            var context = scope.ServiceProvider
                .GetRequiredService<FitnessClubDbContext>();

            var clientService = scope.ServiceProvider
                .GetRequiredService<IClientService>();

            await using var transaction =
                await context.Database.BeginTransactionAsync(
                    cancellationToken);

            try
            {
                var affectedRows =
                    await context.Database.ExecuteSqlInterpolatedAsync(
                        $"""
                        INSERT INTO "ProcessedKafkaEvents"
                            ("EventId", "ProcessedAtUtc")
                        VALUES
                            ({message.EventId}, {DateTime.UtcNow})
                        ON CONFLICT ("EventId") DO NOTHING
                        """,
                        cancellationToken);

                if (affectedRows == 0)
                {
                    await transaction.CommitAsync(cancellationToken);

                    logger.LogInformation(
                        "Событие {EventId} уже обработано. " +
                        "Повторная обработка пропущена.",
                        message.EventId);

                    consumer.Commit(result);
                    return;
                }

                var client = await clientService.CreateAsync(dto);

                await transaction.CommitAsync(cancellationToken);

                logger.LogInformation(
                    "Клиент {ClientId} сохранён. EventId: {EventId}",
                    client.Id,
                    message.EventId);

                consumer.Commit(result);
                return;
            }
            catch (ArgumentException exception)
            {
                await TryRollbackAsync(transaction);

                logger.LogWarning(
                    exception,
                    "Данные клиента {EventId} отклонены.",
                    message.EventId);

                consumer.Commit(result);
                return;
            }
            catch (DbUpdateException exception)
                when (IsUniqueConstraintViolation(exception))
            {
                await TryRollbackAsync(transaction);

                logger.LogWarning(
                    exception,
                    "Клиент {EventId} не сохранён: " +
                    "номер паспорта уже существует.",
                    message.EventId);

                consumer.Commit(result);
                return;
            }
            catch (DbUpdateException exception)
            {
                await TryRollbackAsync(transaction);

                logger.LogError(
                    exception,
                    "Ошибка БД при обработке {EventId}. " +
                    "Попытка {Attempt}/{MaxAttempts}.",
                    message.EventId,
                    attempt,
                    MaxSaveAttempts);

                if (attempt == MaxSaveAttempts)
                {
                    logger.LogCritical(
                        "Не удалось сохранить сообщение {EventId} " +
                        "после {MaxAttempts} попыток. " +
                        "Сообщение не подтверждено.",
                        message.EventId,
                        MaxSaveAttempts);

                    throw;
                }

                await Task.Delay(
                    TimeSpan.FromSeconds(Math.Min(attempt * 2, 10)),
                    cancellationToken);
            }
            catch
            {
                await TryRollbackAsync(transaction);
                throw;
            }
        }
    }

    private async Task TryRollbackAsync(
        IDbContextTransaction transaction)
    {
        try
        {
            await transaction.RollbackAsync(
                CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning(
                exception,
                "Не удалось выполнить откат транзакции PostgreSQL.");
        }
    }

    private static bool IsUniqueConstraintViolation(
        DbUpdateException exception)
    {
        var currentException = exception.InnerException;

        while (currentException is not null)
        {
            if (currentException is PostgresException postgresException
                && postgresException.SqlState == "23505")
            {
                return true;
            }

            currentException = currentException.InnerException;
        }

        return false;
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
