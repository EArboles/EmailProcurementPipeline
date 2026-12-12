using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Procurement.Data;
using Procurement.Shared.Configuration;
using Procurement.Shared.Interfaces;
using Serilog;
using Storage.Worker;
using Storage.Worker.Configuration;
using Storage.Worker.Consumers;
using Storage.Worker.Services;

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

string connectionString = builder.Configuration.GetConnectionString("DefaultConnection") ?? throw new InvalidOperationException("Секция 'ConnectionStrings' не найдена в конфигурации.");

// Единый контекст БД из проекта Procurement.Data: письма, закупки, вложения и отчёты в одной БД (ТЗ §8).
builder.Services.AddDbContext<ProcurementDbContext>(options =>
    options.UseNpgsql(connectionString));

// Поставщик текущего времени (UTC): используется консьюмером писем и файловым хранилищем.
// В тестах подменяется FakeTimeProvider (Microsoft.Extensions.TimeProvider.Testing).
builder.Services.AddSingleton(TimeProvider.System);

// Настройки файлового хранилища через Options Pattern и сервис сохранения вложений.
builder.Services.Configure<StorageSettings>(builder.Configuration.GetSection("Storage"));
builder.Services.AddScoped<IFileStorageService, FileStorageService>();

// Настройки почты: домен домашней почты используется для классификации писем (ТЗ §3.2.1, §3.2.2),
// а имена целевых папок — для маршрутизации оригиналов (ТЗ §3.3.4).
// Имена папок задаются только в конфигурации: отсутствие любого из них — ошибка конфигурации,
// поэтому валидация выполняется при старте приложения (ValidateOnStart) с понятным сообщением.
builder.Services
    .AddOptions<MailSettings>()
    .Bind(builder.Configuration.GetSection("Mail"))
    .Validate(
        options => !string.IsNullOrWhiteSpace(options.ProcessedHomeDomainFolder),
        "Не задано имя папки 'Mail:ProcessedHomeDomainFolder' в конфигурации.")
    .Validate(
        options => !string.IsNullOrWhiteSpace(options.ProcessedContractorsFolder),
        "Не задано имя папки 'Mail:ProcessedContractorsFolder' в конфигурации.")
    .Validate(
        options => !string.IsNullOrWhiteSpace(options.OtherFolder),
        "Не задано имя папки 'Mail:OtherFolder' в конфигурации.")
    .Validate(
        options => !string.IsNullOrWhiteSpace(options.ErrorsHomeDomainFolder),
        "Не задано имя папки 'Mail:ErrorsHomeDomainFolder' в конфигурации.")
    .Validate(
        options => !string.IsNullOrWhiteSpace(options.ErrorsContractorsFolder),
        "Не задано имя папки 'Mail:ErrorsContractorsFolder' в конфигурации.")
    .ValidateOnStart();

// Настройки и сервис парсинга PDF-документации (ТЗ §3.2.1, §6).
builder.Services.Configure<PdfParsingSettings>(builder.Configuration.GetSection("PdfParsing"));
builder.Services.AddScoped<IPdfParserService, PdfParserService>();

// Настройки обработки закупок: regex номера и ключевое слово переторжки (ТЗ §6, §7.2).
builder.Services.Configure<ProcurementSettings>(builder.Configuration.GetSection("Procurement"));

// Инструкции по маршрутизации писем (ТЗ §3.2.4): список правил «условие → действие» из секции
// "RoutingInstructions". Секция задаёт массив, поэтому он вручную загружается в RoutingSettings.Instructions.
builder.Services.Configure<RoutingSettings>(options =>
{
    options.Instructions = builder.Configuration
        .GetSection("RoutingInstructions")
        .Get<List<RoutingInstruction>>() ?? [];
});

// Заглушка маршрутизатора писем (MVP): перемещение лишь логируется (ТЗ §3.2.4).
builder.Services.AddScoped<IMailRouter, EmulatorMailRouter>();

builder.Services.AddMassTransit(x =>
{
    x.AddConsumer<EmailReceivedConsumer>(); // Регистрируем нашего "слушателя"
    x.AddConsumer<EmailReceivedConsumerFault>(); // Обработчик ошибок (Fault Consumer) для DLQ
    x.AddConsumer<AutoReplyConsumer>(); // Обработчик события автоответа (ТЗ §3.2.2)

    x.UsingRabbitMq((context, cfg) =>
    {
        cfg.Host(rabbitSettings.Host, "/", h =>
        {
            h.Username(rabbitSettings.Username);
            h.Password(rabbitSettings.Password);
        });

        // Политика Retry (ТЗ §4.2, §9): 3 повторные попытки с экспоненциальным backoff.
        // Интервал: 5 с -> 10 с -> 20 с (ограничение сверху 30 с), шаг экспоненты 5 с.
        // После исчерпания попыток сообщение уходит в DLQ (_error), а Fault Consumer логирует причину.
        cfg.UseMessageRetry(r => r.Exponential(3, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(5)));

        cfg.ConfigureEndpoints(context); // Автоматически создаст очереди
    });
});

builder.Services.AddHostedService<Worker>();

IHost host = builder.Build();

// Применяем миграции EF Core до запуска хоста: без схемы консьюмеры не смогут сохранять письма.
// Scope создаётся из построенного контейнера (builder.Build()), но до host.Run(),
// поэтому миграции гарантированно выполняются раньше старта обработки очередей.
// Reporting.Worker и Procurement.Api миграции не применяют — это ответственность Storage.Worker.
Microsoft.Extensions.Logging.ILogger migrationLogger = host.Services
    .GetRequiredService<ILoggerFactory>()
    .CreateLogger("Storage.Worker.Migrations");

await ApplyMigrationsAsync(host, migrationLogger);

host.Run();

/// <summary>
/// Применяет миграции базы данных с повторными попытками.
/// Повторы нужны, пока контейнер PostgreSQL поднимается (healthcheck compose не гарантирует
/// полную готовность принимать подключения в момент старта воркера).
/// </summary>
/// <param name="host">Построенный хост приложения (источник DI-контейнера).</param>
/// <param name="logger">Логгер для записи результата.</param>
static async Task ApplyMigrationsAsync(IHost host, Microsoft.Extensions.Logging.ILogger logger)
{
    const int maxAttempts = 3;
    TimeSpan delay = TimeSpan.FromSeconds(5);

    for (int attempt = 1; attempt <= maxAttempts; attempt++)
    {
        try
        {
            using IServiceScope scope = host.Services.CreateScope();
            ProcurementDbContext dbContext = scope.ServiceProvider.GetRequiredService<ProcurementDbContext>();

            await dbContext.Database.MigrateAsync();

            logger.LogInformation(
                "Миграции базы данных применены успешно (попытка {Attempt} из {MaxAttempts}).",
                attempt,
                maxAttempts);

            return;
        }
        catch (Exception exception) when (attempt < maxAttempts)
        {
            logger.LogWarning(
                exception,
                "Не удалось применить миграции базы данных (попытка {Attempt} из {MaxAttempts}). Повтор через {DelaySeconds} с.",
                attempt,
                maxAttempts,
                delay.TotalSeconds);

            await Task.Delay(delay);
        }
        catch (Exception exception)
        {
            logger.LogError(
                exception,
                "Не удалось применить миграции базы данных после {MaxAttempts} попыток. Приложение останавливается.",
                maxAttempts);

            throw;
        }
    }
}
