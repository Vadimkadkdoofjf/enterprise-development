var builder = DistributedApplication.CreateBuilder(args);

var database = builder.AddPostgres("postgres")
    .WithImageTag("17-alpine")
    .WithDataVolume()
    .AddDatabase("fitnessclub");

var kafka = builder.AddKafka("kafka")
    .WithDataVolume();

var api = builder.AddProject<Projects.FitnessClub_Api>(
        "fitnessclub-api",
        launchProfileName: "https")
    .WithReference(database)
    .WithReference(kafka)
    .WaitFor(database)
    .WaitFor(kafka)
    .WithHttpHealthCheck("/health", endpointName: "https");

builder.AddProject<Projects.FitnessClub_Generator>("fitnessclub-generator")
    .WithReference(kafka)
    .WaitFor(api)
    .WaitFor(kafka);

builder.Build().Run();
