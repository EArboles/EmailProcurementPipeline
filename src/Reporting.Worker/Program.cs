using MassTransit;
using Microsoft.EntityFrameworkCore;
using Procurement.Shared.Configuration;
using QuestPDF.Infrastructure;
using Reporting.Worker;
using Reporting.Worker.Configuration;
using Reporting.Worker.Consumers;
using Reporting.Worker.Data;
using Serilog;

HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

builder.Services.AddSerilog(lc => lc
    .MinimumLevel.Information()
    // Обогащение из LogContext: CorrelationId, помещённый через LogContext.PushProperty,
    // автоматически попадает в каждую строку лога (сквозная трассировка, ТЗ §4.4).
    .Enrich.FromLogContext()
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {CorrelationId} {Message:lj}{NewLine}{Exception}")
);

// Лицензия QuestPDF (Community) — требуется для генерации PDF.
QuestPDF.Settings.License = LicenseType.Community;

// Читаем настройки из appsettings.json (аналогично Storage.Worker).
RabbitMqSettings rabbitSettings = builder.Configuration
    .GetSection("RabbitMq")
    .Get<RabbitMqSettings>() ?? throw new InvalidOperationException("Секция 'RabbitMq' не найдена в конфигурации.");

string connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Секция 'ConnectionStrings' не найдена в конфигурации.");

builder.Services.AddDbContext<ReportingDbContext>(options =>
    options.UseNpgsql(connectionString));

// Настройки файлового хранилища закупок (корневой путь).
builder.Services.Configure<ReportingSettings>(builder.Configuration.GetSection("Reporting"));

builder.Services.AddMassTransit(x =>
{
    x.AddConsumer<ProcurementAnnouncedConsumer>(); // Формирование итогового PDF-отчёта (ТЗ §3.3.1)

    x.UsingRabbitMq((context, cfg) =>
    {
        cfg.Host(rabbitSettings.Host, "/", h =>
        {
            h.Username(rabbitSettings.Username);
            h.Password(rabbitSettings.Password);
        });

        // Политика Retry (ТЗ §4.2, §9): 3 повторные попытки с экспоненциальным backoff.
        cfg.UseMessageRetry(r => r.Exponential(3, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(5)));

        cfg.ConfigureEndpoints(context); // Автоматически создаст очереди
    });
});

builder.Services.AddHostedService<Worker>();

IHost host = builder.Build();
host.Run();
