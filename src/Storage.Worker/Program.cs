using MassTransit;
using Storage.Worker.Consumers;
using Serilog;
using Storage.Worker;
using Procurement.Shared.Configuration;
using Microsoft.EntityFrameworkCore;
using Storage.Worker.Data;

HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

builder.Services.AddSerilog(lc => lc
    .MinimumLevel.Information()
    .WriteTo.Console()
);

// Читаем настройки из appsettings.json
RabbitMqSettings rabbitSettings = builder.Configuration
    .GetSection("RabbitMq")
    .Get<RabbitMqSettings>() ?? throw new InvalidOperationException("Секция 'RabbitMq' не найдена в конфигурации.");

string connectionString = builder.Configuration.GetConnectionString("DefaultConnection") ?? throw new InvalidOperationException("Секция 'ConnectionStrings' не найдена в конфигурации.");
builder.Services.AddDbContext<StorageDbContext>(options =>
    options.UseNpgsql(connectionString));

builder.Services.AddMassTransit(x =>
{
    x.AddConsumer<EmailReceivedConsumer>(); // Регистрируем нашего "слушателя"

    x.UsingRabbitMq((context, cfg) =>
    {
        cfg.Host(rabbitSettings.Host, "/", h =>
        {
            h.Username(rabbitSettings.Username);
            h.Password(rabbitSettings.Password);
        });

        cfg.ConfigureEndpoints(context); // Автоматически создаст очереди
    });
});

builder.Services.AddHostedService<Worker>();

IHost host = builder.Build();
host.Run();