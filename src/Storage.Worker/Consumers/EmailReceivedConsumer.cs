using System.Text.RegularExpressions;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Procurement.Data;
using Procurement.Data.Entities;
using Procurement.Shared.Interfaces;
using Procurement.Shared.Messages;
using Procurement.Shared.Models;
using Storage.Worker.Configuration;
using Storage.Worker.Models;
using Storage.Worker.Services;

namespace Storage.Worker.Consumers;

/// <summary>
/// Обработчик (консьюмер) события <see cref="EmailReceived"/>.
/// Классифицирует письмо по домену отправителя (ТЗ §3.2.1, §3.2.2):
/// <list type="bullet">
/// <item>письмо с домашнего домена — объявление закупки: извлекает данные из PDF, ведёт запись
/// в таблице <c>procurements</c> и сохраняет вложения в корень папки закупки;</item>
/// <item>письмо контрагента — отклик: проверяет существование закупки и срок подачи заявок,
/// при нарушении публикует <see cref="AutoReplyRequired"/> и файлы не сохраняет.</item>
/// </list>
/// </summary>
/// <param name="logger">Логгер.</param>
/// <param name="dbContext">Контекст базы данных.</param>
/// <param name="fileStorageService">Сервис сохранения вложений в файловое хранилище.</param>
/// <param name="pdfParser">Сервис извлечения данных о закупке из PDF-документации.</param>
/// <param name="mailOptions">Настройки почты (домен домашней почты).</param>
/// <param name="procurementOptions">
/// Настройки обработки закупок: регулярное выражение номера и ключевое слово переторжки (ТЗ §6, §7.2).
/// </param>
/// <param name="publishEndpoint">Публикация событий (например, <see cref="AutoReplyRequired"/>).</param>
/// <param name="routingOptions">
/// Инструкции по маршрутизации писем (ТЗ §3.2.4): список правил «условие → действие».
/// Если письмо совпадает с инструкцией, оно игнорируется и перемещается в указанную папку.
/// </param>
/// <param name="mailRouter">Маршрутизатор писем (<see cref="IMailRouter"/>), перемещающий письма в папки.</param>
/// <param name="timeProvider">
/// Поставщик текущего времени (UTC). В приложении — <see cref="TimeProvider.System"/>,
/// в тестах — <c>FakeTimeProvider</c> для симуляции обработки в течение нескольких дней.
/// </param>
public class EmailReceivedConsumer(
    ILogger<EmailReceivedConsumer> logger,
    ProcurementDbContext dbContext,
    IFileStorageService fileStorageService,
    IPdfParserService pdfParser,
    IOptions<MailSettings> mailOptions,
    IOptions<ProcurementSettings> procurementOptions,
    IPublishEndpoint publishEndpoint,
    IOptions<RoutingSettings> routingOptions,
    IMailRouter mailRouter,
    TimeProvider timeProvider) : IConsumer<EmailReceived>
{
    /// <summary>
    /// Шаблон регулярного выражения по умолчанию для извлечения номера закупки (ТЗ §6),
    /// используется, если <see cref="ProcurementSettings.NumberRegex"/> в конфигурации не задан.
    /// </summary>
    private const string DefaultProcurementNumberRegex = @"\b[А-ЯA-Z]{2,4}-\d{4}-\d{3,6}\b";

    /// <summary>
    /// Значение номера закупки по умолчанию, если номер не удалось извлечь из темы письма.
    /// </summary>
    private const string DefaultProcurementNumber = "Без-номера";

    /// <summary>
    /// Скомпилированное регулярное выражение для извлечения номера закупки,
    /// построенное из <see cref="ProcurementSettings.NumberRegex"/> (ТЗ §6).
    /// </summary>
    private readonly Regex _procurementNumberRegex = new(
        string.IsNullOrWhiteSpace(procurementOptions.Value.NumberRegex)
            ? DefaultProcurementNumberRegex
            : procurementOptions.Value.NumberRegex,
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Начальное состояние новой закупки (ТЗ §8).
    /// </summary>
    private const string ProcurementStateOpen = "Open";

    /// <summary>
    /// Значение источника номера закупки «тема письма» в <see cref="ProcurementSettings.NumberSources"/> (ТЗ §6).
    /// </summary>
    private const string SubjectNumberSource = "subject";

    /// <summary>
    /// Значение источника номера закупки «PDF-документация» в <see cref="ProcurementSettings.NumberSources"/> (ТЗ §6).
    /// </summary>
    private const string PdfNumberSource = "pdf";

    /// <summary>
    /// Источники номера закупки, применяемые, если <see cref="ProcurementSettings.NumberSources"/> пуст
    /// (защита от некорректной конфигурации: без источников объявление всегда попадало бы в ошибки).
    /// </summary>
    private static readonly string[] DefaultNumberSources = ["Subject", "Pdf"];

    /// <summary>
    /// MIME-тип PDF-документа.
    /// </summary>
    private const string PdfContentType = "application/pdf";

    /// <summary>
    /// Расширение PDF-документа.
    /// </summary>
    private const string PdfExtension = ".pdf";

    /// <summary>
    /// Целевая папка успешно обработанных писем с домашнего домена (ТЗ §3.3.4).
    /// </summary>
    private const string ProcessedHomeDomainFolder = "Обработано (Домашний домен)";

    /// <summary>
    /// Целевая папка успешно обработанных писем контрагентов (ТЗ §3.3.4).
    /// </summary>
    private const string ProcessedContractorsFolder = "Обработано (Контрагенты)";

    /// <summary>
    /// Целевая папка писем, не отнесённых к объявлению или отклику — например, писем без вложений
    /// (ТЗ §3.2.4, §7.3).
    /// </summary>
    private const string OtherFolder = "Прочее";

    /// <summary>
    /// Целевая папка ошибочных писем с домашнего домена (ТЗ §3.3.4).
    /// </summary>
    private const string ErrorsHomeDomainFolder = "Ошибки (Домашний домен)";

    /// <summary>
    /// Целевая папка ошибочных писем контрагентов (ТЗ §3.3.4).
    /// </summary>
    private const string ErrorsContractorsFolder = "Ошибки (Контрагенты)";

    /// <summary>
    /// Причина автоответа: закупка с указанным номером не найдена в БД (ТЗ §3.2.2).
    /// </summary>
    private const string ReasonProcurementNotFound = "Закупка не найдена";

    /// <summary>
    /// Причина автоответа: срок подачи заявок по закупке истёк (ТЗ §3.2.2).
    /// </summary>
    private const string ReasonDeadlineExpired = "Срок истек";

    /// <inheritdoc />
    /// <remarks>
    /// Порядок операций важен для отказоустойчивости: сначала проверяется идемпотентность по <c>MessageId</c>
    /// (ТЗ §4.1, §7.4), затем письмо классифицируется по домену отправителя.
    /// Ошибки сохранения файлов НЕ перехватываются — они всплывают наверх,
    /// чтобы MassTransit выполнил retry, а при исчерпании попыток сообщение ушло в DLQ (ТЗ §4.2).
    /// </remarks>
    public async Task Consume(ConsumeContext<EmailReceived> context)
    {
        EmailReceived message = context.Message;

        // Сквозная трассировка (ТЗ §4.4): CorrelationId помещается в LogContext,
        // поэтому все записи лога, сделанные в рамках обработки этого письма, содержат один и тот же идентификатор.
        // Имя типа указано полностью: MassTransit содержит собственный класс LogContext.
        using (Serilog.Context.LogContext.PushProperty("CorrelationId", message.CorrelationId ?? message.MessageId.ToString()))
        {
            // 0. Защита от петли автоответов (ТЗ §3.1.3): если письмо содержит один из заголовков-маркеров
            //    автоответа (например, Auto-Submitted со значением, отличным от "no"), это письмо от робота —
            //    оно не обрабатывается, чтобы избежать взаимной пересылки автоответов.
            if (IsAutoReply(message.Headers))
            {
                logger.LogWarning(
                    "Письмо {MessageId} от {From} распознано как автоответ робота и будет проигнорировано.",
                    message.MessageId, message.From);
                return;
            }

            // 0.1. Инструкции по маршрутизации (ТЗ §3.2.4): если тема/тело письма содержит заданный
            //      литерал (например, «КИМ», «[АРХИВ]», «[СПАМ]»), письмо не обрабатывается как закупка,
            //      а сохраняется со статусом Ignored и перемещается в указанную папку.
            RoutingInstruction? routingInstruction = MatchRoutingInstruction(message);
            if (routingInstruction is not null)
            {
                await ApplyRoutingInstructionAsync(context, message, routingInstruction);
                return;
            }

            logger.LogInformation("Получено сообщение {MessageId}. Проверка на дубликат...", message.MessageId);

            // 1. Проверка идемпотентности: ищем письмо по MessageId (ТЗ §4.1, §7.4).
            //    Проверка выполняется ДО сохранения файлов и записи в БД, поэтому повторная доставка
            //    того же письма не создаёт ни новых файлов, ни дубликатов записей.
            bool alreadyExists = await dbContext.Emails.AnyAsync(e => e.MessageId == message.MessageId, context.CancellationToken);

            if (alreadyExists)
            {
                logger.LogWarning("Письмо {MessageId} уже было обработано ранее. Пропускаем.", message.MessageId);
                return;
            }

            // 2. Определяем тип письма по домену отправителя (ТЗ §3.2.1, §3.2.2).
            string senderDomain = ExtractDomain(message.From);
            bool isHomeDomain = IsHomeDomain(senderDomain);

            logger.LogInformation(
                "Письмо {MessageId} получено от домена {SenderDomain}. Тип письма: {EmailKind}.",
                message.MessageId, senderDomain, isHomeDomain ? "Объявление (домашний домен)" : "Отклик (контрагент)");

            if (isHomeDomain)
            {
                await ProcessAnnouncementAsync(context, message);
                return;
            }

            await ProcessProposalAsync(context, message);
        }
    }

    /// <summary>
    /// Ищет первую инструкцию маршрутизации (ТЗ §3.2.4), условие которой совпадает с письмом.
    /// Сравнение <see cref="RoutingInstruction.MatchText"/> с темой и/или телом выполняется
    /// без учёта регистра. Инструкции проверяются в порядке их объявления в конфигурации.
    /// </summary>
    /// <param name="message">Событие с данными письма.</param>
    /// <returns>Первая совпавшая инструкция либо <c>null</c>, если совпадений нет.</returns>
    private RoutingInstruction? MatchRoutingInstruction(EmailReceived message)
    {
        List<RoutingInstruction> instructions = routingOptions.Value.Instructions;
        if (instructions is null || instructions.Count == 0)
            return null;

        foreach (RoutingInstruction instruction in instructions)
        {
            if (string.IsNullOrWhiteSpace(instruction.MatchText))
                continue;

            bool matches = instruction.MatchField?.Trim().ToLowerInvariant() switch
            {
                "subject" => ContainsText(message.Subject, instruction.MatchText),
                "body" => ContainsText(message.Body, instruction.MatchText),
                "both" => ContainsText(message.Subject, instruction.MatchText)
                          || ContainsText(message.Body, instruction.MatchText),
                _ => false
            };

            if (matches)
                return instruction;
        }

        return null;
    }

    /// <summary>
    /// Применяет инструкцию маршрутизации к письму (ТЗ §3.2.4): сохраняет письмо со статусом
    /// <see cref="EmailStatus.Ignored"/> и классификацией <see cref="EmailClassification.Instruction"/>,
    /// затем перемещает его в целевую папку через <see cref="IMailRouter"/>. Как и для обычной обработки,
    /// перед сохранением проверяется идемпотентность по <c>MessageId</c> (ТЗ §4.1, §7.4).
    /// </summary>
    /// <param name="context">Контекст обработки сообщения.</param>
    /// <param name="message">Событие с данными письма.</param>
    /// <param name="instruction">Совпавшая инструкция маршрутизации.</param>
    private async Task ApplyRoutingInstructionAsync(
        ConsumeContext<EmailReceived> context,
        EmailReceived message,
        RoutingInstruction instruction)
    {
        // Идемпотентность: повторная доставка того же письма не должна приводить к повторному
        // сохранению и повторному перемещению (ТЗ §4.1, §7.4).
        bool alreadyExists = await dbContext.Emails.AnyAsync(
            entity => entity.MessageId == message.MessageId, context.CancellationToken);

        if (alreadyExists)
        {
            logger.LogWarning(
                "Письмо {MessageId} уже было обработано ранее. Пропускаем инструкцию {InstructionName}.",
                message.MessageId, instruction.Name);
            return;
        }

        // Письмо содержит инструкцию: оно не обрабатывается как закупка, сохраняется как Ignored/Instruction.
        dbContext.Emails.Add(CreateEmailEntity(message, EmailStatus.Ignored, EmailClassification.Instruction));
        await dbContext.SaveChangesAsync(context.CancellationToken);

        // Перемещение оригинала в целевую папку почтового ящика (для MVP — эмуляция с логированием).
        await mailRouter.MoveToFolderAsync(message.MessageId, instruction.Folder, context.CancellationToken);

        logger.LogInformation(
            "Письмо {MessageId} соответствует инструкции маршрутизации {InstructionName}. " +
            "Перемещено в папку {FolderName}, сохранено со статусом {Status} и классификацией {Classification}.",
            message.MessageId, instruction.Name, instruction.Folder,
            EmailStatus.Ignored, EmailClassification.Instruction);
    }

    /// <summary>
    /// Проверяет, содержит ли строка указанный текст без учёта регистра.
    /// </summary>
    /// <param name="source">Проверяемая строка (тема или тело письма).</param>
    /// <param name="matchText">Искомый литерал.</param>
    /// <returns><c>true</c>, если строка содержит искомый текст.</returns>
    private static bool ContainsText(string? source, string matchText) =>
        !string.IsNullOrWhiteSpace(source)
        && source.Contains(matchText, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Обрабатывает письмо-объявление закупки от домашнего домена (ТЗ §3.2.1, §3.2.3):
    /// извлекает данные из PDF, добавляет или обновляет закупку и сохраняет вложения
    /// в корень папки закупки — <c>{Год}/{Номер}/имя_файла</c>
    /// (для переторжки — <c>{Год}/{Номер}/Переторжка/имя_файла</c>), ТЗ §7.2.
    /// </summary>
    /// <param name="context">Контекст обработки сообщения.</param>
    /// <param name="message">Событие с данными письма.</param>
    private async Task ProcessAnnouncementAsync(ConsumeContext<EmailReceived> context, EmailReceived message)
    {
        // 1. Пробуем извлечь номер закупки из темы письма (ТЗ §6).
        //    Какой из источников (тема или PDF) окажется приоритетным, решает 'Procurement:NumberSources'.
        string subjectNumber = ExtractProcurementNumber(message.Subject);

        // 2. Ищем PDF-вложение (ТЗ §3.2.1): из него берутся ответственный, срок, тип закупки,
        //    а при включённом источнике "Pdf" — ещё и номер закупки.
        EmailAttachment? pdfAttachment = message.Attachments.FirstOrDefault(IsPdfAttachment);
        ProcurementData? procurementData = null;
        string? parseErrorMessage = null;

        if (pdfAttachment is not null)
        {
            logger.LogInformation(
                "Письмо {MessageId} содержит PDF-вложение {FileName}. Запуск извлечения данных закупки...",
                message.MessageId, pdfAttachment.Name);

            ParseResult parseResult = await pdfParser.ParseAsync(pdfAttachment.Content ?? [], context.CancellationToken);

            switch (parseResult.Status)
            {
                case ParseStatus.Success:
                    procurementData = parseResult.Data!;
                    break;

                case ParseStatus.NoDataFound:
                    // Документ прочитан, но обязательных полей в нём нет. Это не фатально:
                    // номер закупки может быть указан в другом включённом источнике (например, в теме письма).
                    parseErrorMessage = parseResult.ErrorMessage;
                    logger.LogWarning(
                        "В PDF-вложении письма {MessageId} не найдены данные закупки: {Reason}. Номер будет взят из другого источника 'Procurement:NumberSources', если он доступен.",
                        message.MessageId, parseResult.ErrorMessage);
                    break;

                default:
                    // Недействительный документ: пробрасываем исключение, чтобы MassTransit выполнил
                    // retry, а затем переместил сообщение в DLQ для ручного разбора (ТЗ §4.2).
                    logger.LogError(
                        "PDF-вложение {FileName} письма {MessageId} недействительно: {Reason}.",
                        pdfAttachment.Name, message.MessageId, parseResult.ErrorMessage);

                    throw new InvalidOperationException(
                        $"PDF-документ письма {message.MessageId} недействителен: {parseResult.ErrorMessage}");
            }
        }

        // 3. Определяем итоговый номер закупки по источникам ProcurementSettings.NumberSources (ТЗ §6):
        //    учитываются только включённые источники, а порядок в списке задаёт приоритет.
        //    Например, ["Subject", "Pdf"] — номер из темы важнее номера из документации, ["Pdf", "Subject"] — наоборот.
        string? effectiveNumber = ResolveProcurementNumber(subjectNumber, procurementData?.Number);

        // 4. Если номера нет ни в одном включённом источнике — это ошибка, сохраняем письмо как Failed/Error.
        //    Вложения без номера закупки на диск НЕ сохраняются (иначе они попали бы в папку «Без-номера»).
        if (string.IsNullOrWhiteSpace(effectiveNumber))
        {
            dbContext.Emails.Add(CreateEmailEntity(message, EmailStatus.Failed, EmailClassification.Error));
            await dbContext.SaveChangesAsync(context.CancellationToken);

            // Оригинал перемещается в папку ошибок по домену отправителя (ТЗ §3.3.4).
            string errorsFolder = GetErrorsFolder(message);
            await mailRouter.MoveToFolderAsync(message.MessageId, errorsFolder, context.CancellationToken);

            logger.LogWarning(
                "В письме-объявлении {MessageId} не найден номер закупки ни в одном из источников ({Sources}) (Причина: {Reason}). Письмо сохранено со статусом {Status} и перемещено в папку {FolderName}.",
                message.MessageId,
                string.Join(", ", GetNumberSources()),
                parseErrorMessage ?? "нет PDF",
                EmailStatus.Failed,
                errorsFolder);

            return;
        }

        // 5. Сохраняем или обновляем закупку, если парсинг прошёл успешно (переторжка не создаёт новую запись, ТЗ §7.1).
        //    Запись закупки всегда ведётся под итоговым номером: если номер выбран из темы письма,
        //    он подставляется в данные из PDF, чтобы папка вложений и запись в БД не расходились.
        //    Возвращённая сущность нужна, чтобы связать вложения с закупкой (procurement_id, ТЗ §8).
        ProcurementEntity? procurement = null;
        if (procurementData is not null)
        {
            ProcurementData dataToStore = string.Equals(procurementData.Number, effectiveNumber, StringComparison.Ordinal)
                ? procurementData
                : procurementData with { Number = effectiveNumber };

            procurement = await UpsertProcurementAsync(dataToStore, context.CancellationToken);
        }

        // 6. Признак переторжки: тип из PDF либо ключевое слово в теме письма (ТЗ §3.2.3, §7.2).
        bool isRebooking = procurementData?.Type == ProcurementType.Rebooking
            || IsRebookingByKeyword(message.Subject);

        // 7. Сохранение файлов в корень папки закупки: {Год}/{Номер}/имя_файла
        //    (для переторжки — {Год}/{Номер}/Переторжка/имя_файла), ТЗ §7.2.
        List<AttachmentEntity> attachments = [];
        if (message.Attachments.Count == 0)
        {
            logger.LogInformation("Письмо {MessageId} не содержит вложений. Сохранение файлов пропущено.", message.MessageId);
        }
        else
        {
            logger.LogInformation(
                "Сохранение {AttachmentCount} вложений объявления {MessageId} в корень папки закупки {ProcurementNumber} (Переторжка: {IsRebooking}).",
                message.Attachments.Count, message.MessageId, effectiveNumber, isRebooking);

            foreach (EmailAttachment attachment in message.Attachments)
            {
                AttachmentEntity savedAttachment = await SaveAttachmentAsync(
                    message.MessageId,
                    procurement?.Id,
                    effectiveNumber!,
                    string.Empty,
                    isRebooking,
                    attachment,
                    context.CancellationToken);

                attachments.Add(savedAttachment);
            }
        }

        // 8. Только после успешного сохранения файлов фиксируем письмо, закупку и метаданные вложений в БД.
        EmailEntity emailEntity = CreateEmailEntity(message, EmailStatus.Processed, EmailClassification.Announcement);
        dbContext.Emails.Add(emailEntity);
        dbContext.Attachments.AddRange(attachments);
        await dbContext.SaveChangesAsync(context.CancellationToken);

        // 9. Оригинал обработанного объявления перемещается в папку «Обработано (Домашний домен)» (ТЗ §3.3.4).
        await mailRouter.MoveToFolderAsync(message.MessageId, ProcessedHomeDomainFolder, context.CancellationToken);

        logger.LogInformation(
            "Письмо-объявление {MessageId} сохранено в базу данных со статусом {Status} и перемещено в папку {FolderName}.",
            message.MessageId, emailEntity.Status, ProcessedHomeDomainFolder);
    }

    /// <summary>
    /// Возвращает список источников номера закупки из конфигурации (ТЗ §6).
    /// Если список пуст или отсутствует, используются источники по умолчанию
    /// (<see cref="DefaultNumberSources"/>), чтобы некорректная конфигурация не «убивала» обработку объявлений.
    /// </summary>
    /// <returns>Источники номера закупки в порядке приоритета.</returns>
    private List<string> GetNumberSources()
    {
        List<string>? sources = procurementOptions.Value.NumberSources;

        if (sources is null || sources.Count == 0)
        {
            logger.LogWarning(
                "Список 'Procurement:NumberSources' не задан или пуст. Применяются источники по умолчанию: {Sources}.",
                string.Join(", ", DefaultNumberSources));

            return [.. DefaultNumberSources];
        }

        return sources;
    }

    /// <summary>
    /// Определяет номер закупки по источникам из <see cref="ProcurementSettings.NumberSources"/> (ТЗ §6).
    /// Источники перебираются в порядке конфигурации, побеждает первый, давший непустой номер:
    /// <list type="bullet">
    /// <item><c>Subject</c> — номер, извлечённый из темы письма;</item>
    /// <item><c>Pdf</c> — номер, извлечённый из PDF-документации.</item>
    /// </list>
    /// Неизвестные значения источников игнорируются с предупреждением в логе, чтобы опечатка в конфигурации
    /// не приводила к «тихому» отказу от номера.
    /// </summary>
    /// <param name="subjectNumber">Номер из темы письма либо <see cref="DefaultProcurementNumber"/>, если его нет.</param>
    /// <param name="pdfNumber">Номер из PDF-документа либо <c>null</c>, если данные не извлечены.</param>
    /// <returns>Выбранный номер закупки либо <c>null</c>, если ни один включённый источник номера не дал.</returns>
    private string? ResolveProcurementNumber(string subjectNumber, string? pdfNumber)
    {
        foreach (string? source in GetNumberSources())
        {
            string? candidate = source?.Trim().ToLowerInvariant() switch
            {
                SubjectNumberSource => string.Equals(subjectNumber, DefaultProcurementNumber, StringComparison.Ordinal)
                    ? null
                    : subjectNumber,
                PdfNumberSource => pdfNumber,
                _ => null
            };

            if (!string.IsNullOrWhiteSpace(candidate))
            {
                logger.LogInformation(
                    "Номер закупки {ProcurementNumber} выбран по источнику {NumberSource}.",
                    candidate, source);

                return candidate;
            }

            // Неизвестное (нераспознанное) имя источника: сообщаем в лог, чтобы исправить конфигурацию.
            if (!string.IsNullOrWhiteSpace(source)
                && source.Trim().ToLowerInvariant() is not (SubjectNumberSource or PdfNumberSource))
            {
                logger.LogWarning(
                    "Неизвестный источник номера закупки {NumberSource} в 'Procurement:NumberSources'. Допустимые значения: {Subject}, {Pdf}.",
                    source, SubjectNumberSource, PdfNumberSource);
            }
        }

        return null;
    }

    /// <summary>
    /// Обрабатывает письмо-отклик контрагента (ТЗ §3.2.2):
    /// проверяет существование закупки по номеру и срок подачи заявок.
    /// При нарушении любого условия письмо сохраняется со статусом <c>Error</c>,
    /// публикуется событие <see cref="AutoReplyRequired"/>, файлы на диск не сохраняются.
    /// </summary>
    /// <param name="context">Контекст обработки сообщения.</param>
    /// <param name="message">Событие с данными письма.</param>
    private async Task ProcessProposalAsync(ConsumeContext<EmailReceived> context, EmailReceived message)
    {
        string procurementNumber = ExtractProcurementNumber(message.Subject);

        // Проверка 1 (существование): ищем закупку по номеру из темы письма.
        ProcurementEntity? procurement = procurementNumber == DefaultProcurementNumber
            ? null
            : await dbContext.Procurements.FirstOrDefaultAsync(
                entity => entity.Number == procurementNumber, context.CancellationToken);

        if (procurement is null)
        {
            logger.LogWarning(
                "Отклик {MessageId} отклонён: закупка {ProcurementNumber} не найдена в базе данных.",
                message.MessageId, procurementNumber);

            await StoreErrorEmailAndRequestAutoReplyAsync(context, message, ReasonProcurementNotFound);
            return;
        }

        // Проверка 2 (дедлайн): заявки после срока подачи не принимаются (ТЗ §3.2.2).
        DateOnly today = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);

        if (procurement.Deadline.HasValue && procurement.Deadline.Value < today)
        {
            logger.LogWarning(
                "Отклик {MessageId} отклонён: срок подачи заявок по закупке {ProcurementNumber} истёк {Deadline}.",
                message.MessageId, procurement.Number, procurement.Deadline.Value);

            await StoreErrorEmailAndRequestAutoReplyAsync(context, message, ReasonDeadlineExpired);
            return;
        }

        // Контрагентом считаем доменное имя отправителя (часть после '@') — оно используется как папка.
        string contractorName = ExtractDomain(message.From);

        List<AttachmentEntity> attachments = [];
        // Письмо без вложений — не ошибка (ТЗ §7.3): на диск ничего не сохраняется,
        // а классификация будет «Прочее» вместо «Отклик» (см. ниже).
        bool hasAttachments = message.Attachments.Count > 0;
        if (!hasAttachments)
        {
            logger.LogInformation(
                "Отклик {MessageId} не содержит вложений. Сохранение файлов пропущено.", message.MessageId);
        }
        else
        {
            // Если текущее состояние закупки — переторжка, файлы кладутся в подкаталог «Переторжка» (ТЗ §7.2).
            bool isRebooking = string.Equals(
                procurement.Type, nameof(ProcurementType.Rebooking), StringComparison.OrdinalIgnoreCase);

            logger.LogInformation(
                "Сохранение {AttachmentCount} вложений отклика {MessageId} (Закупка: {ProcurementNumber}, Контрагент: {Contractor}, Переторжка: {IsRebooking}).",
                message.Attachments.Count, message.MessageId, procurement.Number, contractorName, isRebooking);

            foreach (EmailAttachment attachment in message.Attachments)
            {
                AttachmentEntity savedAttachment = await SaveAttachmentAsync(
                    message.MessageId,
                    procurement.Id,
                    procurement.Number,
                    contractorName,
                    isRebooking,
                    attachment,
                    context.CancellationToken);

                attachments.Add(savedAttachment);
            }
        }

        // Классификация и целевая папка зависят от наличия вложений (ТЗ §3.3.4, §7.3):
        // отклик с вложениями — Proposal → «Обработано (Контрагенты)»,
        // письмо без вложений — Other → «Прочее» (статус в обоих случаях Processed, это не ошибка).
        EmailClassification classification = hasAttachments
            ? EmailClassification.Proposal
            : EmailClassification.Other;

        string targetFolder = hasAttachments ? ProcessedContractorsFolder : OtherFolder;

        EmailEntity emailEntity = CreateEmailEntity(message, EmailStatus.Processed, classification);
        dbContext.Emails.Add(emailEntity);
        dbContext.Attachments.AddRange(attachments);
        await dbContext.SaveChangesAsync(context.CancellationToken);

        // Оригинал перемещается в целевую папку (ТЗ §3.3.4).
        await mailRouter.MoveToFolderAsync(message.MessageId, targetFolder, context.CancellationToken);

        logger.LogInformation(
            "Письмо-отклик {MessageId} сохранено в базу данных со статусом {Status} и классификацией {Classification}. Перемещено в папку {FolderName}.",
            message.MessageId, emailEntity.Status, classification, targetFolder);
    }

    /// <summary>
    /// Сохраняет письмо со статусом <see cref="EmailStatus.Failed"/> и классификацией
    /// <see cref="EmailClassification.Error"/>, а также публикует событие <see cref="AutoReplyRequired"/>,
    /// чтобы отправителю был выслан автоответ с указанной причиной (ТЗ §3.2.2).
    /// </summary>
    /// <param name="context">Контекст обработки сообщения.</param>
    /// <param name="message">Событие с данными письма.</param>
    /// <param name="reason">Причина автоответа (например, <see cref="ReasonProcurementNotFound"/>).</param>
    private async Task StoreErrorEmailAndRequestAutoReplyAsync(
        ConsumeContext<EmailReceived> context,
        EmailReceived message,
        string reason)
    {
        // Файлы не сохраняются: письмо не может быть привязано к закупке либо пришло после срока.
        dbContext.Emails.Add(CreateEmailEntity(message, EmailStatus.Failed, EmailClassification.Error));
        await dbContext.SaveChangesAsync(context.CancellationToken);

        // Оригинал перемещается в папку ошибок, которая выбирается по домену отправителя (ТЗ §3.3.4).
        string errorsFolder = GetErrorsFolder(message);
        await mailRouter.MoveToFolderAsync(message.MessageId, errorsFolder, context.CancellationToken);

        await publishEndpoint.Publish(
            new AutoReplyRequired
            {
                MessageId = message.MessageId,
                RecipientEmail = message.From,
                Reason = reason
            },
            context.CancellationToken);

        logger.LogInformation(
            "Письмо {MessageId} сохранено со статусом {Status} и перемещено в папку {FolderName}. Опубликовано событие {EventName} (Причина: {Reason}, Получатель: {Recipient}).",
            message.MessageId, EmailStatus.Failed, errorsFolder, nameof(AutoReplyRequired), reason, message.From);
    }

    /// <summary>
    /// Определяет папку ошибок по домену отправителя (ТЗ §3.3.4):
    /// письма с домашнего домена попадают в <c>Ошибки (Домашний домен)</c>,
    /// письма остальных отправителей — в <c>Ошибки (Контрагенты)</c>.
    /// </summary>
    /// <param name="message">Событие с данными письма.</param>
    /// <returns>Имя целевой папки для письма с ошибкой.</returns>
    private string GetErrorsFolder(EmailReceived message) =>
        IsHomeDomain(ExtractDomain(message.From)) ? ErrorsHomeDomainFolder : ErrorsContractorsFolder;

    /// <summary>
    /// Сохраняет данные закупки в таблицу <c>procurements</c> либо обновляет существующую запись.
    /// Если закупка с таким номером уже есть (переторжка), запись не дублируется, а обновляется
    /// (ТЗ §7.1, §8): меняются тип, ответственный, срок и <c>UpdatedAt</c>.
    /// </summary>
    /// <param name="data">Данные закупки, извлечённые из PDF.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Сущность добавленной либо обновлённой закупки.</returns>
    private async Task<ProcurementEntity> UpsertProcurementAsync(ProcurementData data, CancellationToken cancellationToken)
    {
        DateTime now = timeProvider.GetUtcNow().UtcDateTime;
        string type = data.Type.ToString();

        ProcurementEntity? existing = await dbContext.Procurements
            .FirstOrDefaultAsync(procurement => procurement.Number == data.Number, cancellationToken);

        if (existing is null)
        {
            ProcurementEntity created = new()
            {
                Id = Guid.NewGuid(),
                Number = data.Number,
                Type = type,
                Responsible = data.Responsible,
                Deadline = data.Deadline,
                State = ProcurementStateOpen,
                CreatedAt = now,
                UpdatedAt = now
            };

            dbContext.Procurements.Add(created);

            logger.LogInformation(
                "Закупка {ProcurementNumber} добавлена в базу данных (Тип: {Type}, Ответственный: {Responsible}, Срок: {Deadline}).",
                data.Number, type, data.Responsible, data.Deadline);

            return created;
        }

        existing.Type = type;
        existing.Responsible = data.Responsible;
        existing.Deadline = data.Deadline;
        existing.UpdatedAt = now;

        logger.LogInformation(
            "Закупка {ProcurementNumber} уже существует. Запись обновлена вместо создания новой (Тип: {Type}).",
            data.Number, type);

        return existing;
    }

    /// <summary>
    /// Определяет, является ли вложение PDF-документом (по MIME-типу или расширению имени файла).
    /// </summary>
    /// <param name="attachment">Вложение письма.</param>
    /// <returns><c>true</c>, если вложение — PDF-документ.</returns>
    private static bool IsPdfAttachment(EmailAttachment attachment) =>
        string.Equals(attachment.ContentType, PdfContentType, StringComparison.OrdinalIgnoreCase)
        || attachment.Name.EndsWith(PdfExtension, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Создаёт сущность письма для записи в БД с заданными статусом и классификацией (ТЗ §8).
    /// </summary>
    /// <param name="message">Событие с данными письма.</param>
    /// <param name="status">Статус обработки письма.</param>
    /// <param name="classification">Классификация письма.</param>
    /// <returns>Готовая к сохранению сущность письма.</returns>
    private EmailEntity CreateEmailEntity(
        EmailReceived message,
        EmailStatus status,
        EmailClassification classification) => new()
        {
            MessageId = message.MessageId,
            FromAddress = message.From,
            Subject = message.Subject,
            ReceivedAt = message.ReceivedAt,
            Status = status,
            Classification = classification,
            ProcessedAt = timeProvider.GetUtcNow().UtcDateTime
        };

    /// <summary>
    /// Сохраняет одно вложение письма в файловое хранилище и создаёт метаданные вложения (ТЗ §8).
    /// </summary>
    /// <param name="messageId">Идентификатор письма, к которому относится вложение.</param>
    /// <param name="procurementId">Идентификатор закупки (если вложение удалось привязать к ней).</param>
    /// <param name="procurementNumber">Номер закупки.</param>
    /// <param name="contractorName">
    /// Доменное имя контрагента-отправителя либо пустая строка для объявления закупки
    /// (тогда файл сохраняется в корень папки закупки).
    /// </param>
    /// <param name="isRebooking">Признак переторжки.</param>
    /// <param name="attachment">Вложение письма.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Запись вложения, готовая к сохранению в БД.</returns>
    private async Task<AttachmentEntity> SaveAttachmentAsync(
        Guid messageId,
        Guid? procurementId,
        string procurementNumber,
        string contractorName,
        bool isRebooking,
        EmailAttachment attachment,
        CancellationToken cancellationToken)
    {
        // Содержимое вложения приходит как byte[] (в JSON — base64), поэтому оборачиваем его в поток.
        using MemoryStream stream = new(attachment.Content ?? []);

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

        // Метаданные вложения сохраняются в таблице attachments (ТЗ §8).
        return new AttachmentEntity
        {
            Id = Guid.NewGuid(),
            MessageId = messageId,
            ProcurementId = procurementId,
            Contractor = string.IsNullOrWhiteSpace(contractorName) ? null : contractorName,
            FileName = attachment.Name,
            StoragePath = savedPath,
            SavedAt = timeProvider.GetUtcNow().UtcDateTime
        };
    }

    /// <summary>
    /// Извлекает номер закупки из темы письма по регулярному выражению из ТЗ (§6, <c>Procurement.NumberRegex</c>).
    /// Если номер не найден, возвращает значение по умолчанию <see cref="DefaultProcurementNumber"/>.
    /// </summary>
    /// <param name="subject">Тема письма.</param>
    /// <returns>Номер закупки или значение по умолчанию.</returns>
    private string ExtractProcurementNumber(string subject)
    {
        if (string.IsNullOrWhiteSpace(subject))
            return DefaultProcurementNumber;

        Match match = _procurementNumberRegex.Match(subject);
        return match.Success ? match.Value : DefaultProcurementNumber;
    }

    /// <summary>
    /// Определяет, относится ли письмо к переторжке по ключевому слову в теме (ТЗ §3.2.3, §7.2).
    /// Ключевое слово берётся из <see cref="ProcurementSettings.RebookingKeyword"/>;
    /// если оно не задано, признак переторжки в теме не определяется.
    /// </summary>
    /// <param name="subject">Тема письма.</param>
    /// <returns><c>true</c>, если тема письма содержит ключевое слово переторжки.</returns>
    private bool IsRebookingByKeyword(string subject)
    {
        string keyword = procurementOptions.Value.RebookingKeyword;

        return !string.IsNullOrWhiteSpace(keyword)
            && !string.IsNullOrWhiteSpace(subject)
            && subject.Contains(keyword, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Извлекает домен из адреса отправителя (часть после последнего символа '@').
    /// Например, из <c>ivanov@romashka.ru</c> возвращает <c>romashka.ru</c>,
    /// из <c>Иванов &lt;ivanov@romashka.ru&gt;</c> — также <c>romashka.ru</c>.
    /// Если символ '@' отсутствует, возвращает очищенную исходную строку.
    /// </summary>
    /// <param name="emailAddress">Адрес отправителя.</param>
    /// <returns>Доменное имя отправителя в нижнем регистре либо пустая строка.</returns>
    private static string ExtractDomain(string emailAddress)
    {
        if (string.IsNullOrWhiteSpace(emailAddress))
            return string.Empty;

        string trimmed = emailAddress.Trim().TrimEnd('>').Trim();
        int atIndex = trimmed.LastIndexOf('@');

        string domain = atIndex >= 0 && atIndex < trimmed.Length - 1
            ? trimmed[(atIndex + 1)..]
            : trimmed;

        return domain.Trim().ToLowerInvariant();
    }

    /// <summary>
    /// Определяет, отправлено ли письмо с домашнего домена (ТЗ §3.2.1).
    /// Сравнение выполняется регистронезависимо; при пустом <c>Mail:HomeDomain</c>
    /// письмо считается откликом контрагента.
    /// </summary>
    /// <param name="senderDomain">Домен отправителя.</param>
    /// <returns><c>true</c>, если письмо отправлено с домашнего домена.</returns>
    private bool IsHomeDomain(string senderDomain)
    {
        string homeDomain = mailOptions.Value.HomeDomain?.Trim() ?? string.Empty;

        if (homeDomain.Length == 0)
        {
            logger.LogWarning(
                "Не задан домашний домен 'Mail:HomeDomain'. Письмо считается откликом контрагента.");
            return false;
        }

        return string.Equals(senderDomain, homeDomain, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Определяет, является ли письмо автоответом робота (ТЗ §3.1.3).
    /// Проверяет наличие заголовков из <see cref="MailSettings.AutoReplyHeaderNames"/>.
    /// Заголовок <c>Auto-Submitted</c> со значением <c>no</c> означает, что письмо создано человеком,
    /// поэтому не считается автоответом; любое иное значение (в том числе <c>auto-replied</c> или пустое) —
    /// признак робота.
    /// </summary>
    /// <param name="headers">Заголовки письма.</param>
    /// <returns><c>true</c>, если письмо распознано как автоответ робота.</returns>
    private bool IsAutoReply(Dictionary<string, string>? headers)
    {
        if (headers is null || headers.Count == 0)
            return false;

        List<string> headerNames = mailOptions.Value.AutoReplyHeaderNames;
        if (headerNames is null || headerNames.Count == 0)
            return false;

        foreach (string headerName in headerNames)
        {
            KeyValuePair<string, string> header = headers.FirstOrDefault(
                h => string.Equals(h.Key, headerName, StringComparison.OrdinalIgnoreCase));

            // У отсутствующего заголовка ключ будет null — пропускаем.
            if (string.IsNullOrEmpty(header.Key))
                continue;

            // "no" — письмо сформировано человеком, не автоответ.
            if (!string.Equals(header.Value?.Trim(), "no", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }
}
