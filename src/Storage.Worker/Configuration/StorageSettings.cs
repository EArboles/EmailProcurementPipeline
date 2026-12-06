namespace Storage.Worker.Configuration;

/// <summary>
/// Настройки файлового хранилища (секция "Storage" в конфигурации).
/// </summary>
public class StorageSettings
{
    /// <summary>
    /// Базовый (корневой) путь к файловому хранилищу, в котором сохраняются вложения.
    /// </summary>
    public string RootPath { get; set; } = string.Empty;
}
