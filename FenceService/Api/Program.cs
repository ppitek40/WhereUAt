using Api.Services;
using Application;
using Infrastructure;

var builder = WebApplication.CreateBuilder(args);

builder.Services
    .Configure<MongoDbSettings>(builder.Configuration
        .GetSection(MongoDbSettings.SectionName));

builder.Services
    .Configure<KafkaSettings>(builder.Configuration
        .GetSection(KafkaSettings.SectionName));

builder.Services
    .AddInfrastructure()
    .AddApplication();

builder.Services.AddHostedService<LocationUpdatedConsumerService>();
builder.Services.AddGrpc(options => options.EnableDetailedErrors = builder.Environment.IsDevelopment());

var app = builder.Build();
app.MapGrpcService<FencesGrpcService>();

app.Run();