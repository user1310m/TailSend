using System.IO.Compression;

namespace TailSend.Core;

public sealed record ArchivedFolder(string ArchivePath, string SourceFolder, long SizeBytes);

public sealed class FolderArchiveException : Exception
{
    public FolderArchiveException(string message)
        : base(message)
    {
    }

    public FolderArchiveException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Упаковывает выбранную папку в ZIP с сохранением её имени как корневого каталога.
/// Временные архивы создаются в отдельном каталоге и не перезаписывают друг друга.
/// </summary>
public sealed class FolderArchiver
{
    public FolderArchiver(string outputDirectory)
    {
        if (string.IsNullOrWhiteSpace(outputDirectory))
        {
            throw new ArgumentException("Каталог для временных архивов не указан.", nameof(outputDirectory));
        }

        OutputDirectory = outputDirectory;
    }

    public string OutputDirectory { get; }

    public ArchivedFolder CreateArchive(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            throw new FolderArchiveException("Путь к папке не указан.");
        }

        string source;
        try
        {
            source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folderPath));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new FolderArchiveException($"Некорректный путь к папке: {ex.Message}", ex);
        }

        if (!Directory.Exists(source))
        {
            throw new FolderArchiveException($"Папка не найдена: {source}");
        }

        var folderName = Path.GetFileName(source);
        if (string.IsNullOrWhiteSpace(folderName))
        {
            throw new FolderArchiveException("Нельзя отправить корень диска. Выберите папку внутри него.");
        }

        var safeName = SanitizeFileName(folderName);
        try
        {
            Directory.CreateDirectory(OutputDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new FolderArchiveException($"Не удалось создать каталог для временных архивов: {ex.Message}", ex);
        }

        var archivePath = GetUniqueArchivePath(safeName);
        try
        {
            ZipFile.CreateFromDirectory(source, archivePath, CompressionLevel.Optimal, includeBaseDirectory: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            TryDelete(archivePath);
            throw new FolderArchiveException($"Не удалось упаковать папку «{folderName}»: {ex.Message}", ex);
        }

        var size = new FileInfo(archivePath).Length;
        return new ArchivedFolder(archivePath, source, size);
    }

    private string GetUniqueArchivePath(string baseName)
    {
        var candidate = Path.Combine(OutputDirectory, baseName + ".zip");
        for (var index = 2; File.Exists(candidate) || Directory.Exists(candidate); index++)
        {
            candidate = Path.Combine(OutputDirectory, $"{baseName} ({index}).zip");
        }

        return candidate;
    }

    private static string SanitizeFileName(string name)
    {
        var invalidCharacters = Path.GetInvalidFileNameChars();
        var sanitized = new string(name.Select(character =>
            invalidCharacters.Contains(character) ? '_' : character).ToArray());
        sanitized = sanitized.TrimEnd(' ', '.');
        return sanitized.Length == 0 ? "folder" : sanitized;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Неполный временный архив не должен маскировать исходную ошибку упаковки.
        }
        catch (UnauthorizedAccessException)
        {
            // То же самое: исходная ошибка важнее ошибки очистки.
        }
    }
}
