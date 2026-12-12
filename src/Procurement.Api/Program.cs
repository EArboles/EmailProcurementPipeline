using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi.Models;
using Procurement.Api.Configuration;
using Procurement.Api.Services;
using Procurement.Data;
using Procurement.Shared.Configuration;
using Serilog;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

// Структурированное логирование (ТЗ §4.4): CorrelationId из LogContext попадает в каждую строку.
builder.Services.AddSerilog(lc => lc
    .MinimumLevel.Information()
    .Enrich.FromLogContext()
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {CorrelationId} {Message:lj}{NewLine}{Exception}")
);

// MVC-контроллеры: эндпоинты сгруппированы по ресурсам (закупки, контрагенты, отчёты, дайджест, DLQ).
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();

// Swagger/OpenAPI (ТЗ §2, §10): XML-комментарии на русском включаются в описание,
// аннотации [Tags]/[SwaggerOperation] — в группировку и описание операций.
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Procurement API",
        Version = "v1",
        Description = "API системы автоматической обработки почты отдела закупок."
    });

    options.EnableAnnotations();

    string xmlPath = Path.Combine(AppContext.BaseDirectory, $"{typeof(Program).Assembly.GetName().Name}.xml");

    if (File.Exists(xmlPath))
        options.IncludeXmlComments(xmlPath, includeControllerXmlComments: true);
});

// Контекст БД (ТЗ §8): используется эндпоинтами просмотра и health-check.
string connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Секция 'ConnectionStrings' не найдена в конфигурации.");

builder.Services.AddDbContext<ProcurementDbContext>(options => options.UseNpgsql(connectionString));

// Поставщик текущего времени (UTC): используется контроллером дайджеста и DLQ-клиентом.
// В тестах подменяется FakeTimeProvider (Microsoft.Extensions.TimeProvider.Testing).
builder.Services.AddSingleton(TimeProvider.System);

// Health-check: проверка доступности БД (AddDbContextCheck вызывает CanConnectAsync).
builder.Services.AddHealthChecks().AddDbContextCheck<ProcurementDbContext>("database");

// Просмотр DLQ и возврат сообщений в обработку (ТЗ §4.2, §10): доступ к RabbitMQ Management API.
// Клиент вынесен за интерфейс IDlqClient, чтобы интеграционные тесты могли подменить его без брокера.
builder.Services.Configure<DlqSettings>(builder.Configuration.GetSection("Dlq"));
builder.Services.AddHttpClient();
builder.Services.AddScoped<IDlqClient, RabbitMqManagementClient>();

// Шина сообщений (ТЗ §10): публикация DigestTriggerRequested для Reporting.Worker.
// In-memory транспорт включается только когда RabbitMq:Host пуст (интеграционные тесты API);
// иначе используется RabbitMQ. Учётные данные брокера задаются через User Secrets:
//   dotnet user-secrets set "RabbitMq:Username" "<логин>" --project src/Procurement.Api
//   dotnet user-secrets set "RabbitMq:Password" "<пароль>" --project src/Procurement.Api
RabbitMqSettings rabbitSettings = builder.Configuration
    .GetSection("RabbitMq")
    .Get<RabbitMqSettings>() ?? new RabbitMqSettings();

builder.Services.AddMassTransit(x =>
{
    if (string.IsNullOrWhiteSpace(rabbitSettings.Host))
    {
        x.UsingInMemory((context, cfg) => cfg.ConfigureEndpoints(context));
        return;
    }

    x.UsingRabbitMq((context, cfg) =>
    {
        cfg.Host(rabbitSettings.Host, "/", host =>
        {
            host.Username(rabbitSettings.Username);
            host.Password(rabbitSettings.Password);
        });

        // Политика Retry (ТЗ §4.2): 3 попытки с экспоненциальным backoff.
        cfg.UseMessageRetry(retry =>
            retry.Exponential(3, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(5)));

        cfg.ConfigureEndpoints(context);
    });
});

WebApplication app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// Health-check (ТЗ §10).
app.MapHealthChecks("/health");

// Все эндпоинты API описаны MVC-контроллерами (см. папку Controllers).
app.MapControllers();

app.Run();

/// <summary>
/// Точка входа Procurement.Api. Объявлена partial для интеграционных тестов
/// (<c>WebApplicationFactory&lt;Program&gt;</c>).
/// </summary>
public partial class Program;

