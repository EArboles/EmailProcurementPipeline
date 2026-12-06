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
        logger.LogInformation("Ingestion.Worker запущен. Отправка тестовых писем...");

        // Настройка лицензии QuestPDF (один раз за время жизни приложения)
        QuestPDF.Settings.License = LicenseType.Community;

        // 1. Генерируем объявление закупки (от домашнего домена)
        byte[] announcementPdf = CreatePdf(
            "Объявление закупки",
            "№ закупки: ЗК-2024-00123",
            "Ответственный: Иванов И.И.",
            "Срок подачи: 01.12.2026");

        var announcementMessage = new EmailReceived
        {
            MessageId = Guid.NewGuid(),
            From = "ivanov@home-domain.local",
            Subject = "Объявление закупки ЗК-2024-00123",
            ReceivedAt = DateTime.UtcNow,
            Attachments =
            [
                new EmailAttachment
                {
                    Name = "documentation.pdf",
                    ContentType = "application/pdf",
                    SizeBytes = announcementPdf.Length,
                    Content = announcementPdf
                }
            ]
        };

        // 2. Генерируем отклик контрагента
        byte[] proposalPdf = CreatePdf(
            "Коммерческое предложение",
            "От: ООО Ромашка",
            "Мы готовы выполнить работы.");

        var proposalMessage = new EmailReceived
        {
            MessageId = Guid.NewGuid(),
            From = "manager@romashka.ru",
            Subject = "Предложение по закупке ЗК-2024-00123",
            ReceivedAt = DateTime.UtcNow,
            Attachments =
            [
                new EmailAttachment
                {
                    Name = "proposal.pdf",
                    ContentType = "application/pdf",
                    SizeBytes = proposalPdf.Length,
                    Content = proposalPdf
                }
            ]
        };

        // 3. Отправляем объявление
        await bus.Publish(announcementMessage, stoppingToken);
        logger.LogInformation("Отправлено объявление закупки (MessageId: {MessageId})", announcementMessage.MessageId);

        // Ждем 2 секунды, чтобы объявление успело обработаться до отклика
        await Task.Delay(2000, stoppingToken);

        // 4. Отправляем отклик
        await bus.Publish(proposalMessage, stoppingToken);
        logger.LogInformation("Отправлен отклик контрагента (MessageId: {MessageId})", proposalMessage.MessageId);

        // Больше ничего не делаем, просто ждем
        await Task.Delay(Timeout.Infinite, stoppingToken);
    }

     /// <summary>
    /// Генерирует простейший валидный PDF-документ с текстом в памяти.
    /// </summary>
    private static byte[] CreatePdf(params string[] lines)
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