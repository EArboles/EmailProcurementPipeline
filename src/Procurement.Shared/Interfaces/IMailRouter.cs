namespace Procurement.Shared.Interfaces;

/// <summary>
/// Абстракция маршрутизатора писем (ТЗ §3.1.1).
/// Перемещает обработанные письма в целевые папки почтового ящика
/// (<c>Обработано (Домашний домен)</c>, <c>Обработано (Контрагенты)</c>, <c>Прочее</c>,
/// <c>Ошибки (Домашний домен)</c>, <c>Ошибки (Контрагенты)</c>, <c>КИМ</c> и т.д.).
/// </summary>
public interface IMailRouter
{
    /// <summary>
    /// Перемещает письмо с указанным идентификатором в заданную папку.
    /// </summary>
    /// <param name="messageId">Уникальный идентификатор письма.</param>
    /// <param name="folderName">Имя целевой папки.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Задача, завершающаяся после перемещения письма.</returns>
    Task MoveToFolderAsync(Guid messageId, string folderName, CancellationToken cancellationToken);
}
