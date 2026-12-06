using System.Text.RegularExpressions;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Procurement.Shared.Messages;
using Procurement.Shared.Models;
using Storage.Worker.Data;
using Storage.Worker.Data.Entities;
using Storage.Worker.Services;

namespace Storage.Worker.Consumers;

/// <summary>
/// Обработчик (консьюмер) события <see cref="EmailReceived"/>.
/// Выполняет идемпотентное сохранение метаданных письма в базу данных
/// и сохраняет вложения письма на диск через <see cref="IFileStorageService"/>.
/// </summary>
/// <param name="logger">Логгер.</param>
/// <param name="dbContext">Контекст базы данных.</param>
/// <param name="fileStorageService">Сервис сохранения вложений в файловое хранилище.</param>
public partial class EmailReceivedConsumer(
    ILogger<EmailReceivedConsumer> logger,
    StorageDbContext dbContext,
    IFileStorageService fileStorageService) : IConsumer<EmailReceived>
{
    /// <summary>
    /// Ключевое слово, по наличию которого в теме письма определяется переторжка (ТЗ §3.2.3, §7.1).
    /// </summary>
    private const string RebookingKeyword = "Переторжка";

    /// <summary>
    /// Значение номера закупки по умолчанию, если номер не удалось извлечь из темы письма.
    /// </summary>
    private const string DefaultProcurementNumber = "Без-номера";

    /// <summary>
    /// Статус письма, успешно обработанного (номер закупки найден).
    /// </summary>
    private const string StatusProcessed = "Processed";

    /// <summary>
    /// Статус письма, требующего внимания (например, не найден номер закупки).
    /// </summary>
    private const string StatusError = "Error";

    /// <inheritdoc />
    /// <remarks>
    /// Порядок операций важен для отказоустойчивости: сначала проверяется идемпотентность,
    /// затем извлекается номер закупки, затем вложения сохраняются на диск и только после этого
    /// выполняется запись в БД. Ошибки сохранения файлов НЕ перехватываются — они всплывают наверх,
    /// чтобы MassTransit выполнил retry, а при исчерпании попыток сообщение ушло в DLQ (ТЗ §4.2).
    /// </remarks>
    public async Task Consume(ConsumeContext<EmailReceived> context)
    {
        var message = context.Message;

        logger.LogInformation("Получено сообщение {MessageId}. Проверка на дубликат...", message.MessageId);

        // 1. Проверка идемпотентности: ищем письмо по MessageId (ТЗ §4.1, §7.4).
        //    Проверка выполняется ДО сохранения файлов и записи в БД, а не после.
        bool alreadyExists = await dbContext.Emails.AnyAsync(e => e.MessageId == message.MessageId, context.CancellationToken);

        if (alreadyExists)
        {
            logger.LogWarning("Письмо {MessageId} уже было обработано ранее. Пропускаем.", message.MessageId);
            return; // Выходим, чтобы не создавать дубликат
        }

        // 2. Извлекаем номер закупки из темы письма (ТЗ §6). От него зависит итоговый
        //    статус письма и путь сохранения вложений (ТЗ §3.2.2).
        string procurementNumber = ExtractProcurementNumber(message.Subject);
        bool hasProcurementNumber = procurementNumber != DefaultProcurementNumber;

        // Временно определяем переторжку по наличию слова "Переторжка" в теме письма (ТЗ §3.2.3).
        bool isRebooking = message.Subject.Contains(RebookingKeyword, StringComparison.OrdinalIgnoreCase);

        // 3. Если номер закупки не найден — сохраняем письмо в БД со статусом Error и выходим.
        //    Вложения без номера закупки на диск НЕ сохраняются (некуда их положить).
        //    В будущем здесь будет отправка автоответа отправителю.
        if (!hasProcurementNumber)
        {
            dbContext.Emails.Add(CreateEmailEntity(message, StatusError));
            await dbContext.SaveChangesAsync(context.CancellationToken);

            logger.LogWarning(
                "В письме {MessageId} не найден номер закупки. Письмо сохранено со статусом {Status}, вложения не сохраняются. Требуется автоответ отправителю.",
                message.MessageId, StatusError);

            return;
        }

        // 4. Сначала сохраняем вложения на диск. Если здесь произойдёт ошибка (нет прав,
        //    заблокирован каталог, диск недоступен), исключение не перехватывается —
        //    оно всплывает наверх, и MassTransit выполнит повторную попытку (Retry → DLQ).
        if (message.Attachments.Count == 0)
        {
            // Письмо без вложений — не ошибка и на диск не сохраняется (ТЗ §7.3).
            logger.LogInformation("Письмо {MessageId} не содержит вложений. Сохранение файлов пропущено.", message.MessageId);
        }
        else
        {
            // Контрагентом считаем доменное имя отправителя (часть после '@').
            string contractorName = ExtractContractorDomain(message.From);

            logger.LogInformation(
                "Сохранение {AttachmentCount} вложений для письма {MessageId} (Закупка: {ProcurementNumber}, Контрагент: {Contractor}, Переторжка: {IsRebooking}).",
                message.Attachments.Count, message.MessageId, procurementNumber, contractorName, isRebooking);

            foreach (EmailAttachment attachment in message.Attachments)
            {
                await SaveAttachmentAsync(procurementNumber, contractorName, isRebooking, attachment, context.CancellationToken);
            }
        }

        // 5. Только после успешного сохранения всех вложений фиксируем письмо в БД.
        //    Так при сбое на шаге 4 в БД не остаётся записи, а сообщение будет повторно обработано.
        var emailEntity = CreateEmailEntity(message, StatusProcessed);
        dbContext.Emails.Add(emailEntity);
        await dbContext.SaveChangesAsync(context.CancellationToken);

        logger.LogInformation(
            "Письмо {MessageId} сохранено в базу данных со статусом {Status}.",
            message.MessageId, emailEntity.Status);
    }

    /// <summary>
    /// Создаёт сущность письма для записи в БД с заданным статусом обработки.
    /// </summary>
    /// <param name="message">Событие с данными письма.</param>
    /// <param name="status">Статус обработки письма (например, <see cref="StatusProcessed"/> или <see cref="StatusError"/>).</param>
    /// <returns>Готовая к сохранению сущность письма.</returns>
    private static EmailEntity CreateEmailEntity(EmailReceived message, string status) => new()
    {
        MessageId = message.MessageId,
        FromAddress = message.From,
        Subject = message.Subject,
        ReceivedAt = message.ReceivedAt,
        Status = status,
        ProcessedAt = DateTime.UtcNow
    };

    /// <summary>
    /// Сохраняет одно вложение письма в файловое хранилище.
    /// </summary>
    /// <param name="procurementNumber">Номер закупки, извлечённый из темы письма.</param>
    /// <param name="contractorName">Доменное имя контрагента-отправителя.</param>
    /// <param name="isRebooking">Признак переторжки.</param>
    /// <param name="attachment">Вложение письма.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    private async Task SaveAttachmentAsync(
        string procurementNumber,
        string contractorName,
        bool isRebooking,
        EmailAttachment attachment,
        CancellationToken cancellationToken)
    {
        // Содержимое вложения приходит как byte[] (в JSON — base64), поэтому оборачиваем его в поток.
        using var stream = new MemoryStream(attachment.Content ?? []);

        string savedPath = await fileStorageService.SaveAttachmentAsync(
            procurementNumber,
            contractorName,
            isRebooking,
            stream,
            attachment.Name,
            cancellationToken);

        logger.LogInformation(
            "Вложение {FileName} письма сохранено по пути {SavedPath}.",
            attachment.Name, savedPath);
    }

    /// <summary>
    /// Извлекает номер закупки из темы письма по регулярному выражению из ТЗ (§6, <c>Procurement.NumberRegex</c>).
    /// Если номер не найден, возвращает значение по умолчанию <see cref="DefaultProcurementNumber"/>.
    /// </summary>
    /// <param name="subject">Тема письма.</param>
    /// <returns>Номер закупки или значение по умолчанию.</returns>
    private static string ExtractProcurementNumber(string subject)
    {
        if (string.IsNullOrWhiteSpace(subject))
        {
            return DefaultProcurementNumber;
        }

        Match match = ProcurementNumberRegex().Match(subject);
        return match.Success ? match.Value : DefaultProcurementNumber;
    }

    /// <summary>
    /// Извлекает доменное имя контрагента из адреса отправителя (часть после символа '@').
    /// Например, из <c>ivanov@romashka.ru</c> возвращает <c>romashka.ru</c>.
    /// Если символ '@' отсутствует, возвращает исходную строку без изменений.
    /// </summary>
    /// <param name="emailAddress">Адрес отправителя.</param>
    /// <returns>Доменное имя контрагента или исходный адрес, если домен извлечь не удалось.</returns>
    private static string ExtractContractorDomain(string emailAddress)
    {
        if (string.IsNullOrWhiteSpace(emailAddress))
        {
            return emailAddress;
        }

        int atIndex = emailAddress.LastIndexOf('@');
        return atIndex >= 0 && atIndex < emailAddress.Length - 1
            ? emailAddress[(atIndex + 1)..].Trim()
            : emailAddress.Trim();
    }

    /// <summary>
    /// Регулярное выражение для извлечения номера закупки из темы письма (аналог <c>Procurement.NumberRegex</c> из ТЗ §6).
    /// </summary>
    [GeneratedRegex(@"\b[А-ЯA-Z]{2,4}-\d{4}-\d{3,6}\b", RegexOptions.IgnoreCase)]
    private static partial Regex ProcurementNumberRegex();
}