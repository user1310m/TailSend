using System.Security;
using Microsoft.Win32;

namespace TailSend.App;

/// <summary>
/// Управляет пунктом «Открыть в TailSend» в контекстном меню Проводника
/// для одного выбранного файла или папки. Записи создаются только в HKCU
/// и только по явной команде пользователя.
/// </summary>
internal static class ExplorerContextMenu
{
    private const string FileVerbKey = @"Software\Classes\*\shell\TailSend";
    private const string FolderVerbKey = @"Software\Classes\Directory\shell\TailSend";
    private const string VerbText = "Открыть в TailSend";

    public static bool HasEntries()
    {
        try
        {
            using var currentUser = Registry.CurrentUser;
            using var fileVerb = currentUser.OpenSubKey(FileVerbKey);
            using var folderVerb = currentUser.OpenSubKey(FolderVerbKey);
            return fileVerb is not null || folderVerb is not null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            return false;
        }
    }

    public static void Install(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
        {
            throw new ArgumentException("Путь к TailSend.exe не указан.", nameof(exePath));
        }

        var command = BuildCommand(exePath);
        using var currentUser = Registry.CurrentUser;
        InstallVerb(currentUser, FileVerbKey, exePath, command);
        InstallVerb(currentUser, FolderVerbKey, exePath, command);
    }

    public static void Uninstall()
    {
        using var currentUser = Registry.CurrentUser;
        currentUser.DeleteSubKeyTree(FileVerbKey, throwOnMissingSubKey: false);
        currentUser.DeleteSubKeyTree(FolderVerbKey, throwOnMissingSubKey: false);
    }

    internal static string BuildCommand(string exePath) =>
        "\"" + exePath + "\" --add \"%1\"";

    private static void InstallVerb(
        RegistryKey currentUser,
        string keyPath,
        string exePath,
        string command)
    {
        using var verb = currentUser.CreateSubKey(keyPath, writable: true)
            ?? throw new InvalidOperationException("Не удалось создать ключ реестра: " + keyPath);
        verb.SetValue("MUIVerb", VerbText, RegistryValueKind.String);
        verb.SetValue("Icon", exePath, RegistryValueKind.String);
        verb.SetValue("MultiSelectModel", "Single", RegistryValueKind.String);

        using var commandKey = verb.CreateSubKey("command", writable: true)
            ?? throw new InvalidOperationException("Не удалось создать команду контекстного меню.");
        commandKey.SetValue(string.Empty, command, RegistryValueKind.String);
    }
}
