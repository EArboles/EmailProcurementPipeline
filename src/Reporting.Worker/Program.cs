using MassTransit;
using Microsoft.EntityFrameworkCore;
using Procurement.Data;
using Procurement.Shared.Configuration;
using Quartz;
using QuestPDF.Drawing;
using QuestPDF.Infrastructure;
using Reporting.Worker;
using Reporting.Worker.Configuration;
using Reporting.Worker.Jobs;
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

// Начиная с версии 2026.9 QuestPDF по умолчанию не использует системные шрифты, а отчёт требует
// Arial (поддерживает кириллицу). Включаем обнаружение системных шрифтов и дополнительно регистрируем
// файлы Arial из каталога шрифтов Windows, чтобы шрифт был доступен при любых настройках библиотеки.
QuestPDF.Settings.UseSystemFonts = true;

string systemFontsDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);

foreach (string arialFontFileName in new[] { "arial.ttf", "arialbd.ttf" })
{
    string arialFontPath = Path.Combine(systemFontsDirectory, arialFontFileName);

    if (!File.Exists(arialFontPath))
    {
        continue;
    }

    using FileStream arialFontStream = File.OpenRead(arialFontPath);
    FontManager.RegisterFontFromStream(arialFontStream);
}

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

ReportingSettings reportingSettings = builder.Configuration
    .GetSection("Reporting")
    .Get<ReportingSettings>() ?? new ReportingSettings();

// Планировщик Quartz.NET: отчёты формируются не по событию объявления закупки,
// а по расписанию — после истечения срока подачи заявок (ТЗ §3.3.1).
builder.Services.AddQuartz(quartz =>
{
    // Создание экземпляров Job через контейнер DI: конструктор ProcurementReportJob получает зависимости
    // (IServiceScopeFactory, IOptions, ILogger), поэтому фабрика Quartz по умолчанию не подходит.
    quartz.UseMicrosoftDependencyInjectionJobFactory();

    var reportJobKey = new JobKey(nameof(ProcurementReportJob));

    quartz
        .AddJob<ProcurementReportJob>(options => options.WithIdentity(reportJobKey))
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
});

builder.Services.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

// Шина сообщений сохраняется для будущих сценариев Reporting.Worker (публикация ReportReady, ТЗ §5.2).
// Обработчик ProcurementAnnounced удалён: отчёт больше не формируется в момент объявления закупки.
builder.Services.AddMassTransit(x =>
{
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
