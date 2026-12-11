using MassTransit;
using Microsoft.EntityFrameworkCore;
using Procurement.Data;
using Procurement.Shared.Configuration;
using Quartz;
using QuestPDF.Infrastructure;
using Reporting.Worker;
using Reporting.Worker.Configuration;
using Reporting.Worker.Consumers;
using Reporting.Worker.Jobs;
using Reporting.Worker.Services;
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

builder.Services.AddDbContext<ProcurementDbContext>(options =>
    options.UseNpgsql(connectionString));

// Настройки Reporting.Worker: корневой путь хранилища и интервал опроса закупок планировщиком.
builder.Services.Configure<ReportingSettings>(builder.Configuration.GetSection("Reporting"));

// Поставщик текущего времени: используется планировщиком отчётов и сервисом дайджеста.
// В тестах подменяется FakeTimeProvider (Microsoft.Extensions.TimeProvider.Testing).
builder.Services.AddSingleton(TimeProvider.System);

// Сервис ежедневного дайджеста (ТЗ §3.3.2): вызывается из DigestJob и из консьюмера команды API.
builder.Services.AddScoped<IDigestService, DigestService>();

ReportingSettings reportingSettings = builder.Configuration
    .GetSection("Reporting")
    .Get<ReportingSettings>() ?? new ReportingSettings();

// Планировщик Quartz.NET: отчёты формируются не по событию объявления закупки,
// а по расписанию — после истечения срока подачи заявок (ТЗ §3.3.1).
builder.Services.AddQuartz(quartz =>
{
    // Microsoft DI — поведение по умолчанию в Quartz 3.3.2+;
    // ProcurementReportJob получает зависимости через конструктор.
    JobKey reportJobKey = new(nameof(ProcurementReportJob));

    quartz.AddJob<ProcurementReportJob>(options => options.WithIdentity(reportJobKey))
        .AddTrigger(trigger => trigger
            .ForJob(reportJobKey)
            .WithIdentity($"{nameof(ProcurementReportJob)}-trigger")
            .StartNow()
            // Для тестового режима — раз в минуту (настраивается через 'Reporting:CheckIntervalMinutes').
            .WithSimpleSchedule(schedule => schedule
                .WithIntervalInMinutes(reportingSettings.CheckIntervalMinutes > 0
                    ? reportingSettings.CheckIntervalMinutes
                    : 1)
                .RepeatForever()));

    // Ежедневный дайджест (ТЗ §3.3.2): расписание из 'Reporting:Digest:Schedule', по умолчанию 18:30.
    JobKey digestJobKey = new(nameof(DigestJob));

    quartz.AddJob<DigestJob>(options => options.WithIdentity(digestJobKey))
        .AddTrigger(trigger => trigger
            .ForJob(digestJobKey)
            .WithIdentity($"{nameof(DigestJob)}-trigger")
            .WithCronSchedule(reportingSettings.Digest.Schedule));
});

builder.Services.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

// Шина сообщений сохраняется для будущих сценариев Reporting.Worker (публикация ReportReady, ТЗ §5.2).
// Обработчик ProcurementAnnounced удалён: отчёт больше не формируется в момент объявления закупки.
builder.Services.AddMassTransit(x =>
{
    // Ручной запуск дайджеста из API (ТЗ §10) и эмулятор рассылки сводного письма (ТЗ §3.3.3).
    x.AddConsumer<DigestTriggerRequestedConsumer>();
    x.AddConsumer<EmulatorMailSender>();

    x.UsingRabbitMq((context, cfg) =>
    {
        cfg.Host(rabbitSettings.Host, "/", h =>
        {
            h.Username(rabbitSettings.Username);
            h.Password(rabbitSettings.Password);
        });

        // Политика Retry (ТЗ §4.2, §9): 3 повторные попытки с экспоненциальным backoff.
        cfg.UseMessageRetry(r => r.Exponential(3, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(5)));

        cfg.ConfigureEndpoints(context); // Автоматически создаст очереди для зарегистрированных обработчиков
    });
});

builder.Services.AddHostedService<Worker>();

IHost host = builder.Build();
host.Run();
