using System.Runtime.CompilerServices;
using Procurement.Shared.Interfaces;
using Procurement.Shared.Messages;
using Procurement.Shared.Models;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Ingestion.Worker;

/// <summary>
/// Эмулятор почтового источника (MVP, ТЗ §3.1.1).
/// Генерирует фиксированный набор писем (объявление, два отклика и автоответ-робот)
/// и возвращает их как поток <see cref="IAsyncEnumerable{T}"/> вместо немедленной публикации в шину.
/// </summary>
public class EmulatorMailSource : IMailSource
{
    /// <summary>
    /// Задержка между письмами, чтобы эмулировать реальное поступление почты.
    /// </summary>
    private static readonly TimeSpan DelayBetweenEmails = TimeSpan.FromSeconds(1);

    /// <inheritdoc />
    public async IAsyncEnumerable<EmailReceived> ReadAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // Письма генерируются лениво — по одному между задержками, как при реальном поступлении почты.
        foreach (EmailReceived message in BuildMessages())
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(DelayBetweenEmails, cancellationToken);
            yield return message;
        }
    }

    /// <summary>
    /// Формирует набор тестовых писем: объявление закупки, два отклика контрагентов и письмо-робот.
    /// </summary>
    /// <returns>Последовательность писем <see cref="EmailReceived"/>.</returns>
    private static IEnumerable<EmailReceived> BuildMessages()
    {
        // Настройка лицензии QuestPDF (один раз за время жизни приложения).
        QuestPDF.Settings.License = LicenseType.Community;

        // 1. Объявление закупки (от домашнего домена).
        byte[] announcementPdf = CreatePdf(
            "Объявление закупки",
            "№ закупки: ЗК-2026-00123",
            "Ответственный: Иванов И.И.",
            "Срок подачи: 12.12.2026");

        yield return new EmailReceived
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

        // 2. Первый отклик контрагента (ООО Ромашка).
        byte[] firstProposalPdf = CreatePdf(
            "Коммерческое предложение",
            "От: ООО Ромашка",
            "Мы готовы выполнить работы.");

        yield return new EmailReceived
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

        // 3. Второй отклик контрагента (ПАО Лука).
        byte[] secondProposalPdf = CreatePdf(
            "Коммерческое предложение",
            "От: ПАО Лука",
            "Мы готовы выполнить работы.");

        yield return new EmailReceived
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

        // 4. Письмо-робот (автоответ). Должно быть проигнорировано Storage.Worker (ТЗ §3.1.3).
        yield return new EmailReceived
        {
            MessageId = Guid.NewGuid(),
            From = "noreply@romashka.ru",
            To = ["procurement@home-domain.local"],
            Subject = "Автоответ: Re: Предложение по закупке ЗК-2026-00123",
            Body = "Это автоматическое сообщение. Пожалуйста, не отвечайте на него.",
            ReceivedAt = DateTime.UtcNow,
            Headers = new() { { "Auto-Submitted", "auto-replied" } }
        };
    }

    /// <summary>
    /// Генерирует простейший валидный PDF-документ с текстом в памяти.
    /// </summary>
    /// <param name="lines">Строки текста, размещаемые в документе последовательно.</param>
    /// <returns>Содержимое PDF-файла в виде массива байтов.</returns>
    private static byte[] CreatePdf(params string[] lines)
    {
        return Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(40);
                page.Content().Column(column =>
                {
                    foreach (string line in lines)
                    {
                        column.Item().Text(line);
                    }
                });
            });
        }).GeneratePdf();
    }
}
