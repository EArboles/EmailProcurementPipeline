using Ingestion.Worker;
using MassTransit;
using Procurement.Shared.Configuration;
using Procurement.Shared.Interfaces;
using Serilog;

HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

builder.Services.AddSerilog(lc => lc
    .MinimumLevel.Information()
    // Обогащение из LogContext: CorrelationId, помещённый через LogContext.PushProperty,
    // автоматически попадает в каждую строку лога (сквозная трассировка, ТЗ §4.4).
    .Enrich.FromLogContext()
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {CorrelationId} {Message:lj}{NewLine}{Exception}")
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

// Поставщик текущего времени (UTC): используется эмулятором почты для меток ReceivedAt/OccurredAt.
// В тестах подменяется FakeTimeProvider (Microsoft.Extensions.TimeProvider.Testing).
builder.Services.AddSingleton(TimeProvider.System);

// --- РЕГИСТРАЦИЯ АБСТРАКЦИЙ ПОЧТОВОГО ИСТОЧНИКА (ТЗ §3.1.1) ---
// MVP: используется эмулятор. Для реального Exchange/Outlook достаточно подменить реализации.
// TimeProvider внедряется в конструктор EmulatorMailSource через DI; задержка между письмами — по умолчанию.
builder.Services.AddSingleton<IMailSource, EmulatorMailSource>();
builder.Services.AddSingleton<IMailRouter, EmulatorMailRouter>();

builder.Services.AddHostedService<Worker>();

IHost host = builder.Build();
host.Run();
