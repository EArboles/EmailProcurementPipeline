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
            "№ закупки: ЗК-2026-00123",
            "Ответственный: Иванов И.И.",
            "Срок подачи: 12.12.2026");

        var announcementMessage = new EmailReceived
        {
            MessageId = Guid.NewGuid(),
            From = "ivanov@home-domain.local",
            To = ["contractor1@romashka.ru", "contractor2@luka.ru"],
            Cc = ["procurement@home-domain.local"],
            Subject = "Объявление закупки ЗК-2026-00123",
            Body = "Направляем документацию по закупке ЗК-2026-00123.",
            ReceivedAt = DateTime.UtcNow,
            Headers = new() { { "Auto-Submitted", "no" } },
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
        byte[] firstProposalPdf = CreatePdf(
            "Коммерческое предложение",
            "От: ООО Ромашка",
            "Мы готовы выполнить работы.");

        var firstProposalMessage = new EmailReceived
        {
            MessageId = Guid.NewGuid(),
            From = "manager@romashka.ru",
            To = ["procurement@home-domain.local"],
            Subject = "Re: Предложение по закупке ЗК-2026-00123",
            Body = "Направляем коммерческое предложение по закупке.",
            ReceivedAt = DateTime.UtcNow,
            Headers = new() { { "Auto-Submitted", "no" } },
            Attachments =
            [
                new EmailAttachment
                {
                    Name = "proposal.pdf",
                    ContentType = "application/pdf",
                    SizeBytes = firstProposalPdf.Length,
                    Content = firstProposalPdf
                }
            ]
        };

          // 2. Генерируем отклик контрагента
        byte[] secondProposalPdf = CreatePdf(
            "Коммерческое предложение",
            "От: ПАО Лука",
            "Мы готовы выполнить работы.");

        var secondProposalMessage = new EmailReceived
        {
            MessageId = Guid.NewGuid(),
            From = "manager@luka.ru",
            To = ["procurement@home-domain.local"],
            Subject = "Re: Предложение по закупке ЗК-2026-00123",
            Body = "Направляем коммерческое предложение по закупке.",
            ReceivedAt = DateTime.UtcNow,
            Headers = new() { { "Auto-Submitted", "no" } },
            Attachments =
            [
                new EmailAttachment
                {
                    Name = "proposal.pdf",
                    ContentType = "application/pdf",
                    SizeBytes = secondProposalPdf.Length,
                    Content = secondProposalPdf
                }
            ]
        };

        // 3. Генерируем письмо-робот (автоответ). Оно должно быть проигнорировано Storage.Worker (ТЗ §3.1.3).
        var autoReplyMessage = new EmailReceived
        {
            MessageId = Guid.NewGuid(),
            From = "noreply@romashka.ru",
            To = ["procurement@home-domain.local"],
            Subject = "Автоответ: Re: Предложение по закупке ЗК-2026-00123",
            Body = "Это автоматическое сообщение. Пожалуйста, не отвечайте на него.",
            ReceivedAt = DateTime.UtcNow,
            Headers = new() { { "Auto-Submitted", "auto-replied" } }
        };

        // 5. Отправляем объявление
        await bus.Publish(announcementMessage, stoppingToken);
        logger.LogInformation("Отправлено объявление закупки (MessageId: {MessageId})", announcementMessage.MessageId);

        // Ждем 2 секунды, чтобы объявление успело обработаться до отклика
        await Task.Delay(2000, stoppingToken);

        // 6. Отправляем первый отклик
        await bus.Publish(firstProposalMessage, stoppingToken);
        logger.LogInformation("Отправлен отклик контрагента (MessageId: {MessageId})", firstProposalMessage.MessageId);

        // Ждем 2 секунды, чтобы отклик успел обработаться
        await Task.Delay(2000, stoppingToken);

        // 7. Отправляем второй отклик
        await bus.Publish(secondProposalMessage, stoppingToken);
        logger.LogInformation("Отправлен отклик контрагента (MessageId: {MessageId})", secondProposalMessage.MessageId);

        // 8. Отправляем письмо-робот — оно должно быть проигнорировано обработчиком (ТЗ §3.1.3)
        await bus.Publish(autoReplyMessage, stoppingToken);
        logger.LogInformation("Отправлено письмо-робот (MessageId: {MessageId})", autoReplyMessage.MessageId);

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