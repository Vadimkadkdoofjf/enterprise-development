using System.Text.Json;
using Bogus;
using Bogus.DataSets;
using Confluent.Kafka;
using FitnessClub.Contracts.Dtos;
using FitnessClub.Contracts.Messaging;

const string clientTopic = "fitnessclub-clients";
const string trainingTopic = "fitnessclub-trainings";
const int clientCount = 10;
const int maxAttempts = 10;

var bootstrapServers =
    Environment.GetEnvironmentVariable("ConnectionStrings__kafka")
    ?? throw new InvalidOperationException(
        "Kafka connection string is not configured.");

var producerConfig = new ProducerConfig
{
    BootstrapServers = bootstrapServers,
    Acks = Acks.All,
    EnableIdempotence = true,
    MessageSendMaxRetries = 5
};

using var producer = new ProducerBuilder<string, string>(producerConfig)
    .Build();

var faker = new Faker("ru");
var today = DateTime.UtcNow.Date;

for (var i = 0; i < clientCount; i++)
{
    var gender = faker.PickRandom<Name.Gender>();

    var message = new ClientRegistrationMessage
    {
        EventId = Guid.NewGuid(),
        PassportNumber = $"{faker.Random.Int(1000, 9999)} {faker.Random.Int(100000, 999999)}",
        FullName = faker.Name.FullName(gender),
        Gender = gender == Name.Gender.Male ? "Male" : "Female",
        BirthDate = faker.Date.Past(40, today.AddYears(-18)),
        Phone = faker.Phone.PhoneNumber("+7##########"),
        SubscriptionStartDate = today,
        SubscriptionEndDate = today.AddMonths(1)
    };

    var json = JsonSerializer.Serialize(message);

    await PublishWithRetryAsync(
        producer,
        clientTopic,
        message.PassportNumber,
        json,
        maxAttempts);

    // В начальных данных клиенты, тренеры и залы имеют ID от 1 до 10.
    var trainingMessage = new TrainingRegistrationMessage
    {
        EventId = Guid.NewGuid(),
        Training = new CreateTrainingDto
        {
            ClientId = faker.Random.Int(1, 10),
            TrainerId = faker.Random.Int(1, 10),
            HallId = faker.Random.Int(1, 10),
            StartTime = today.AddDays(faker.Random.Int(1, 14)).AddHours(faker.Random.Int(9, 20)),
            DurationMinutes = faker.PickRandom(30, 45, 60),
            IsTrial = faker.Random.Bool()
        }
    };

    await PublishWithRetryAsync(
        producer,
        trainingTopic,
        trainingMessage.Training.ClientId.ToString(),
        JsonSerializer.Serialize(trainingMessage),
        maxAttempts);
}

var remainingMessages = producer.Flush(TimeSpan.FromSeconds(10));

if (remainingMessages > 0)
{
    throw new InvalidOperationException(
        $"Не удалось отправить сообщения: {remainingMessages}.");
}

Console.WriteLine(
    $"Генерация завершена. Клиентов: {clientCount}, записей на занятия: {clientCount}.");

return;

static async Task PublishWithRetryAsync(
    IProducer<string, string> producer,
    string topic,
    string key,
    string value,
    int maxAttempts)
{
    for (var attempt = 1; attempt <= maxAttempts; attempt++)
    {
        try
        {
            var result = await producer.ProduceAsync(
                topic,
                new Message<string, string>
                {
                    Key = key,
                    Value = value
                });

            Console.WriteLine(
                $"Сообщение отправлено. " +
                $"Topic: {result.Topic}, " +
                $"Partition: {result.Partition}, " +
                $"Offset: {result.Offset}");

            return;
        }
        catch (ProduceException<string, string> exception)
        {
            Console.WriteLine(
                $"Ошибка отправки: {exception.Error.Reason}. " +
                $"Попытка {attempt}/{maxAttempts}.");

            if (attempt == maxAttempts)
            {
                throw;
            }

            await Task.Delay(TimeSpan.FromSeconds(
                Math.Min(attempt * 2, 10)));
        }
        catch (KafkaException exception)
        {
            Console.WriteLine(
                $"Ошибка Kafka: {exception.Error.Reason}. " +
                $"Попытка {attempt}/{maxAttempts}.");

            if (attempt == maxAttempts)
            {
                throw;
            }

            await Task.Delay(TimeSpan.FromSeconds(
                Math.Min(attempt * 2, 10)));
        }
    }
}
