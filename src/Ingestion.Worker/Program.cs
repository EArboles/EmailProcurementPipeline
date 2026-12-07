using MassTransit;
using Serilog;
using Ingestion.Worker;
using Procurement.Shared.Configuration;
using Procurement.Shared.Interfaces;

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

// --- РЕГИСТРАЦИЯ АБСТРАКЦИЙ ПОЧТОВОГО ИСТОЧНИКА (ТЗ §3.1.1) ---
// MVP: используется эмулятор. Для реального Exchange/Outlook достаточно подменить реализации.
builder.Services.AddSingleton<IMailSource, EmulatorMailSource>();
builder.Services.AddSingleton<IMailRouter, EmulatorMailRouter>();

builder.Services.AddHostedService<Worker>();

IHost host = builder.Build();
host.Run();