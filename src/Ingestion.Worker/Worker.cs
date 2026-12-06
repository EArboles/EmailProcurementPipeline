using System.Text;
using MassTransit;
using Procurement.Shared.Messages;
using Procurement.Shared.Models;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Ingestion.Worker;

/// <summary>
/// Фоновый сервис, который имитирует получение писем и отправляет их в RabbitMQ.
/// </summary>
/// <param name="logger">Логгер для записи событий.</param>
/// <param name="bus">Шина для публикации сообщений.</param>
public class Worker(ILogger<Worker> logger, IBus bus) : BackgroundService
{
    private readonly ILogger<Worker> _logger = logger;
    private readonly IBus _bus = bus;

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Ingestion.Worker запущен. Формируем тестовое письмо с PDF...");

        // 1. Генерируем минимальный PDF с нужным текстом
        byte[] pdfBytes = CreateTestPdf(
            "Объявление закупки",
            "№ закупки: ЗК-2024-00123",
            "Ответственный: Иванов И.И.",
            "Срок подачи: 01.12.2024");

        // 2. Создаем сообщение
        var testMessage = new EmailReceived
        {
            MessageId = Guid.NewGuid(),
            From = "ivanov@romashka.ru",
            Subject = "Предложение по закупке ЗК-2024-00123",
            ReceivedAt = DateTime.UtcNow,
            Attachments =
            [
                new EmailAttachment
                {
                    Name = "documentation.pdf",
                    ContentType = "application/pdf",
                    SizeBytes = pdfBytes.Length,
                    Content = pdfBytes
                }
            ]
        };

        // 3. Отправляем
        await bus.Publish(testMessage, stoppingToken);
        logger.LogInformation("Сообщение {MessageId} с PDF-вложением отправлено!", testMessage.MessageId);

        await Task.Delay(Timeout.Infinite, stoppingToken);
    }

     /// <summary>
    /// Генерирует простейший валидный PDF-документ с текстом (только ASCII/кириллица через WinAnsi).
    /// </summary>
    private static byte[] CreateTestPdf(params string[] lines)
    {
        // Настройка лицензии (один раз при старте)
        QuestPDF.Settings.License = LicenseType.Community;

        return Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(40);
                page.Content().Column(column =>
                {
                    foreach (var line in lines)
                    {
                        column.Item().Text(line);
                    }
                });
            });
        }).GeneratePdf();
    }
}