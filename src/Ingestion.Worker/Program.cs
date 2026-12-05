using MassTransit;
using Serilog;
using Ingestion.Worker;
using Procurement.Shared.Configuration;

HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

builder.Services.AddSerilog(lc => lc
    .MinimumLevel.Information()
    .WriteTo.Console()
);

// Читаем настройки из appsettings.json
RabbitMqSettings rabbitSettings = builder.Configuration
    .GetSection("RabbitMq")
    .Get<RabbitMqSettings>() ?? throw new InvalidOperationException("Секция 'RabbitMq' не найдена в конфигурации.");

// --- НАСТРОЙКА MASSTRANSIT ---
builder.Services.AddMassTransit(x =>
{
    x.UsingRabbitMq((context, cfg) =>
    {
        cfg.Host(rabbitSettings.Host, "/", h =>
        {
            h.Username(rabbitSettings.Username);
            h.Password(rabbitSettings.Password);
        });
    });
});

builder.Services.AddHostedService<Worker>();

IHost host = builder.Build();
host.Run();