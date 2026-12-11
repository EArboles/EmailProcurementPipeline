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
/// Генерирует набор писем (объявление, два отклика, автоответ-робот и письмо с инструкцией «КИМ»)
/// и возвращает их как поток <see cref="IAsyncEnumerable{T}"/> вместо немедленной публикации в шину.
/// Количество писем задаётся параметром <c>messageCount</c>: шаблонный набор повторяется циклами,
/// что позволяет использовать источник как в обычных тестах (5 писем), так и в нагрузочных (сотни писем).
/// </summary>
public class EmulatorMailSource : IMailSource
{
    /// <summary>
    /// Количество писем, генерируемых эмулятором по умолчанию (один полный шаблонный цикл).
    /// </summary>
    public const int DefaultMessageCount = 5;

    /// <summary>
    /// Задержка между письмами по умолчанию (5 секунд), эмулирующая реальное поступление почты.
    /// </summary>
    private static readonly TimeSpan DefaultDelayBetweenEmails = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Задержка между письмами. В тестах задаётся <see cref="TimeSpan.Zero"/>, чтобы не замедлять выполнение.
    /// </summary>
    private readonly TimeSpan _delayBetweenEmails;

    /// <summary>
    /// Поставщик текущего времени (UTC): используется для <c>OccurredAt</c> и <c>ReceivedAt</c>.
    /// В тестах подменяется <c>FakeTimeProvider</c>, чтобы сдвигать время вперёд.
    /// </summary>
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Сколько писем отдаст источник за одно чтение потока.
    /// Набор шаблонов (объявление, два отклика, робот, «КИМ») повторяется циклами,
    /// а последний цикл обрезается до нужного количества.
    /// </summary>
    private readonly int _messageCount;

    /// <summary>
    /// Создаёт эмулятор источника писем.
    /// </summary>
    /// <param name="timeProvider">
    /// Поставщик текущего времени (UTC): используется для <c>OccurredAt</c> и <c>ReceivedAt</c>.
    /// В приложении — <see cref="TimeProvider.System"/> (внедряется через DI), в тестах — <c>FakeTimeProvider</c>.
    /// </param>
    /// <param name="delayBetweenEmails">
    /// Задержка между письмами; по умолчанию 5 секунд. В тестах задаётся <see cref="TimeSpan.Zero"/>.
    /// </param>
    /// <param name="messageCount">
    /// Сколько писем сгенерировать за одно чтение потока. По умолчанию —
    /// <see cref="DefaultMessageCount"/> (один полный шаблонный цикл из пяти писем).
    /// В нагрузочных тестах задаётся, например, 500.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="messageCount"/> меньше либо равен нулю.
    /// </exception>
    public EmulatorMailSource(
        TimeProvider timeProvider,
        TimeSpan? delayBetweenEmails = null,
        int messageCount = DefaultMessageCount)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(messageCount, 1);

        _timeProvider = timeProvider;
        _delayBetweenEmails = delayBetweenEmails ?? DefaultDelayBetweenEmails;
        _messageCount = messageCount;
    }

    /// <summary>
    /// Фиксированная дата создания/изменения документов PDF.
    /// QuestPDF по умолчанию встраивает в PDF текущие дату и время, из-за чего
    /// повторная генерация того же документа даёт разные байты и, как следствие,
    /// разные SHA-256 хэши. Это приводит к появлению дубликатов файлов в Storage.Worker
    /// («documentation (1).pdf» и т.д.). Фиксация метаданных делает генерацию
    /// детерминированной даже между перезапусками приложения.
    /// </summary>
    private static readonly DateTime FixedMetadataDate = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// Кэш байтов PDF-объявления закупки. Генерируется один раз, при последующих
    /// вызовах используется уже созданный массив — для проверки идемпотентности
    /// дедупликации по SHA-256.
    /// </summary>
    private static readonly Lazy<byte[]> CachedAnnouncementPdf = new(() => CreatePdf(
        "Объявление закупки",
        "№ закупки: ЗК-2026-00123",
        "Ответственный: Иванов И.И.",
        "Срок подачи: 12.12.2026"));

    /// <summary>
    /// Кэш байтов PDF-отклика ООО «Ромашка». Генерируется один раз.
    /// </summary>
    private static readonly Lazy<byte[]> CachedRomashkaProposalPdf = new(() => CreatePdf(
        "Коммерческое предложение",
        "От: ООО Ромашка",
        "Мы готовы выполнить работы."));

    /// <summary>
    /// Кэш байтов PDF-отклика ПАО «Лука». Генерируется один раз.
    /// </summary>
    private static readonly Lazy<byte[]> CachedLukaProposalPdf = new(() => CreatePdf(
        "Коммерческое предложение",
        "От: ПАО Лука",
        "Мы готовы выполнить работы."));

    /// <summary>
    /// Статический конструктор: настраивает лицензию QuestPDF один раз за время жизни приложения,
    /// до первого обращения к кэшированным PDF.
    /// </summary>
    static EmulatorMailSource()
    {
        QuestPDF.Settings.License = LicenseType.Community;
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<EmailReceived> ReadAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // Письма генерируются лениво — по одному между задержками, как при реальном поступлении почты.
        foreach (EmailReceived message in BuildMessages())
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(_delayBetweenEmails, cancellationToken);
            yield return message;
        }
    }

    /// <summary>
    /// Формирует поток писем заданного размера: шаблонный набор повторяется циклами
    /// (объявление → два отклика → робот → «КИМ»), последний цикл обрезается по <see cref="_messageCount"/>.
    /// Метки времени берутся из поставщика времени на момент создания каждого письма,
    /// поэтому в тестах их можно сдвигать вперёд между письмами.
    /// </summary>
    /// <returns>Последовательность писем <see cref="EmailReceived"/> нужной длины.</returns>
    private IEnumerable<EmailReceived> BuildMessages()
    {
        int produced = 0;

        while (produced < _messageCount)
        {
            foreach (EmailReceived message in BuildTemplateMessages())
            {
                if (produced >= _messageCount)
                    yield break;

                produced++;
                yield return message;
            }
        }
    }

    /// <summary>
    /// Формирует один шаблонный набор тестовых писем: объявление закупки, два отклика контрагентов,
    /// письмо-робот и письмо с инструкцией маршрутизации «КИМ».
    /// Метки времени берутся из поставщика времени, поэтому в тестах их можно сдвигать вперёд.
    /// </summary>
    /// <returns>Последовательность из пяти писем <see cref="EmailReceived"/>.</returns>
    private IEnumerable<EmailReceived> BuildTemplateMessages()
    {
        // 1. Объявление закупки (от домашнего домена). Байты берутся из кэша —
        // повторная генерация не выполняется, содержимое идентично между запусками.
        byte[] announcementPdf = CachedAnnouncementPdf.Value;
        Guid announcementId = Guid.NewGuid();

        yield return new EmailReceived
        {
            MessageId = announcementId,
            // Метка времени создания события и идентификатор корреляции для сквозной трассировки (ТЗ §4.4, §5.2).
            OccurredAt = _timeProvider.GetUtcNow().UtcDateTime,
            CorrelationId = announcementId.ToString(),
            From = "ivanov@home-domain.local",
            To = ["contractor1@romashka.ru", "contractor2@luka.ru"],
            Cc = ["procurement@home-domain.local"],
            Subject = "Объявление закупки ЗК-2026-00123",
            Body = "Направляем документацию по закупке ЗК-2026-00123.",
            ReceivedAt = _timeProvider.GetUtcNow().UtcDateTime,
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

        // 2. Первый отклик контрагента (ООО Ромашка). Байты берутся из кэша.
        byte[] firstProposalPdf = CachedRomashkaProposalPdf.Value;
        Guid firstProposalId = Guid.NewGuid();

        yield return new EmailReceived
        {
            MessageId = firstProposalId,
            // Метка времени создания события и идентификатор корреляции для сквозной трассировки (ТЗ §4.4, §5.2).
            OccurredAt = _timeProvider.GetUtcNow().UtcDateTime,
            CorrelationId = firstProposalId.ToString(),
            From = "manager@romashka.ru",
            To = ["procurement@home-domain.local"],
            Subject = "Re: Предложение по закупке ЗК-2026-00123",
            Body = "Направляем коммерческое предложение по закупке.",
            ReceivedAt = _timeProvider.GetUtcNow().UtcDateTime,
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

        // 3. Второй отклик контрагента (ПАО Лука). Байты берутся из кэша.
        byte[] secondProposalPdf = CachedLukaProposalPdf.Value;
        Guid secondProposalId = Guid.NewGuid();

        yield return new EmailReceived
        {
            MessageId = secondProposalId,
            // Метка времени создания события и идентификатор корреляции для сквозной трассировки (ТЗ §4.4, §5.2).
            OccurredAt = _timeProvider.GetUtcNow().UtcDateTime,
            CorrelationId = secondProposalId.ToString(),
            From = "manager@luka.ru",
            To = ["procurement@home-domain.local"],
            Subject = "Re: Предложение по закупке ЗК-2026-00123",
            Body = "Направляем коммерческое предложение по закупке.",
            ReceivedAt = _timeProvider.GetUtcNow().UtcDateTime,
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
        Guid autoReplyId = Guid.NewGuid();

        yield return new EmailReceived
        {
            MessageId = autoReplyId,
            // Метка времени создания события и идентификатор корреляции для сквозной трассировки (ТЗ §4.4, §5.2).
            OccurredAt = _timeProvider.GetUtcNow().UtcDateTime,
            CorrelationId = autoReplyId.ToString(),
            From = "noreply@romashka.ru",
            To = ["procurement@home-domain.local"],
            Subject = "Автоответ: Re: Предложение по закупке ЗК-2026-00123",
            Body = "Это автоматическое сообщение. Пожалуйста, не отвечайте на него.",
            ReceivedAt = _timeProvider.GetUtcNow().UtcDateTime,
            Headers = new() { { "Auto-Submitted", "auto-replied" } }
        };

        // 5. Письмо с инструкцией маршрутизации (КИМ). Должно быть перемещено в папку «КИМ»
        //    и сохранено со статусом Ignored (ТЗ §3.2.4).
        Guid kimMessageId = Guid.NewGuid();

        yield return new EmailReceived
        {
            MessageId = kimMessageId,
            OccurredAt = _timeProvider.GetUtcNow().UtcDateTime,
            CorrelationId = kimMessageId.ToString(),
            From = "secretary@home-domain.local", // От домашнего домена, но не объявление
            To = ["procurement@home-domain.local"],
            Subject = "Секретная закупка КИМ",
            Body = "Просьба передать это письмо в отдел КИМ. Не обрабатывать как закупку.",
            ReceivedAt = _timeProvider.GetUtcNow().UtcDateTime,
            Headers = new() { { "Auto-Submitted", "no" } }
            // Вложений нет, чтобы не мешать проверке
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
        })
        // Фиксируем метаданные, чтобы PDF был побайтово детерминированным:
        // без этого QuestPDF пишет текущую дату создания/изменения и хэш меняется между запусками.
        .WithMetadata(new DocumentMetadata
        {
            CreationDate = FixedMetadataDate,
            ModifiedDate = FixedMetadataDate,
        })
        .GeneratePdf();
    }
}
