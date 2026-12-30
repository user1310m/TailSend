using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows.Forms;
using TailSend.Core;

namespace TailSend.App;

/// <summary>
/// Запускает и выполняет применение скачанного обновления. В режиме
/// --apply-update TailSend работает как временный помощник: ждёт завершения
/// основного процесса, устанавливает пакет и запускает новую версию.
/// </summary>
internal static class AppUpdateHelper
{
    public const string ApplyUpdateSwitch = "--apply-update";

    private static string ExecutablePath => Environment.ProcessPath ?? Application.ExecutablePath;

    private static string AppDirectory =>
        Path.GetDirectoryName(ExecutablePath) ?? AppContext.BaseDirectory;

    public static bool IsInstalledLayout() =>
        File.Exists(Path.Combine(AppDirectory, "unins000.exe"));

    public static bool IsApplyMode(string[] args) =>
        args.Length > 0
        && string.Equals(args[0], ApplyUpdateSwitch, StringComparison.OrdinalIgnoreCase);

    public static void OpenExternalUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(
                "Не удалось открыть ссылку:\n\n" + ex.Message,
                "TailSend",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    public static void LaunchApplyUpdate(PreparedUpdate prepared)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        var executablePath = ExecutablePath;
        var targetDirectory = Path.GetDirectoryName(executablePath);
        if (string.IsNullOrWhiteSpace(targetDirectory))
        {
            throw new UpdateException("Не удалось определить папку программы.");
        }

        if (prepared.Mode == UpdatePackageMode.Portable
            && (string.IsNullOrWhiteSpace(prepared.StagingDirectory)
                || !Directory.Exists(prepared.StagingDirectory)))
        {
            throw new UpdateException("Не подготовлена папка с новой версией.");
        }

        if (prepared.Mode == UpdatePackageMode.Installer && !File.Exists(prepared.AssetPath))
        {
            throw new UpdateException("Установщик обновления не найден.");
        }

        var helperPath = Path.Combine(prepared.UpdateDirectory, "TailSend-updater.exe");
        File.Copy(executablePath, helperPath, overwrite: true);

        var startInfo = new ProcessStartInfo
        {
            FileName = helperPath,
            WorkingDirectory = prepared.UpdateDirectory,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add(ApplyUpdateSwitch);
        AddArgument(startInfo, "--wait-pid", Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        AddArgument(
            startInfo,
            "--mode",
            prepared.Mode == UpdatePackageMode.Installer ? "installer" : "portable");
        AddArgument(startInfo, "--target-dir", targetDirectory);
        AddArgument(startInfo, "--exe", executablePath);
        AddArgument(startInfo, "--update-dir", prepared.UpdateDirectory);
        if (prepared.Mode == UpdatePackageMode.Installer)
        {
            AddArgument(startInfo, "--installer", prepared.AssetPath);
        }
        else
        {
            AddArgument(startInfo, "--staging", prepared.StagingDirectory!);
        }

        _ = Process.Start(startInfo)
            ?? throw new UpdateException("Не удалось запустить помощник обновления.");
    }

    public static int RunApplyUpdate(string[] args)
    {
        ApplyOptions options;
        try
        {
            options = ParseApplyOptions(args);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            ShowFailure("Не удалось запустить обновление:\n\n" + ex.Message);
            return 2;
        }

        var logPath = Path.Combine(options.UpdateDirectory, "update.log");
        try
        {
            AppendLog(
                logPath,
                $"[{DateTimeOffset.Now:O}] Start update: mode={options.Mode}, "
                + $"parentPid={options.ParentProcessId}, target={options.TargetDirectory}");
            WaitForParentExit(options.ParentProcessId);

            if (options.Mode == UpdatePackageMode.Installer)
            {
                if (string.IsNullOrWhiteSpace(options.InstallerPath)
                    || !File.Exists(options.InstallerPath))
                {
                    throw new UpdateException("Установщик обновления не найден.");
                }

                if (!File.Exists(options.ExecutablePath))
                {
                    throw new UpdateException("Исполняемый файл TailSend.exe не найден.");
                }

                var installerLog = Path.Combine(options.UpdateDirectory, "installer.log");
                var tasks = DetectInstallerTasks();
                AppendLog(logPath, "Preserving installer tasks: " + (tasks.Length == 0 ? "(none)" : tasks));
                var startInfo = new ProcessStartInfo
                {
                    FileName = options.InstallerPath,
                    WorkingDirectory = options.TargetDirectory,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                foreach (var argument in new[]
                         {
                             "/VERYSILENT",
                             "/SUPPRESSMSGBOXES",
                             "/NORESTART",
                             "/SP-",
                             "/DIR=" + options.TargetDirectory,
                             "/TASKS=" + tasks,
                             "/LOG=" + installerLog
                         })
                {
                    startInfo.ArgumentList.Add(argument);
                }

                using var installer = Process.Start(startInfo)
                    ?? throw new UpdateException("Не удалось запустить установщик обновления.");
                installer.WaitForExit();
                if (installer.ExitCode != 0)
                {
                    throw new UpdateException(
                        "Установщик завершился с кодом "
                        + installer.ExitCode.ToString(CultureInfo.InvariantCulture)
                        + ".");
                }
            }
            else
            {
                if (string.IsNullOrWhiteSpace(options.StagingDirectory)
                    || !Directory.Exists(options.StagingDirectory))
                {
                    throw new UpdateException("Папка с новой версией не найдена.");
                }

                EnsurePortableUpdateIsNewer(
                    Path.Combine(options.StagingDirectory, "TailSend.exe"),
                    options.ExecutablePath);

                foreach (var sourcePath in Directory.EnumerateFiles(
                             options.StagingDirectory,
                             "*",
                             SearchOption.TopDirectoryOnly))
                {
                    var fileName = Path.GetFileName(sourcePath);
                    if (string.IsNullOrEmpty(fileName))
                    {
                        continue;
                    }

                    File.Copy(sourcePath, Path.Combine(options.TargetDirectory, fileName), overwrite: true);
                }

                if (!File.Exists(options.ExecutablePath))
                {
                    throw new UpdateException("Новый TailSend.exe не найден после копирования.");
                }
            }

            AppendLog(logPath, "Update applied. Starting TailSend...");
            StartTarget(options.ExecutablePath, options.TargetDirectory);
            return 0;
        }
        catch (Exception ex) when (ex is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or UpdateException
            or Win32Exception
            or ArgumentException)
        {
            try
            {
                AppendLog(logPath, "FAILED: " + ex);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            ShowFailure(
                "Не удалось установить обновление TailSend.\n\n"
                + ex.Message
                + "\n\nЖурнал: "
                + logPath);
            TryStartExisting(options.ExecutablePath, options.TargetDirectory);
            return 1;
        }
    }

    public static void CleanupOldUpdates()
    {
        try
        {
            var root = Path.Combine(Path.GetTempPath(), "TailSend", "update");
            if (!Directory.Exists(root))
            {
                return;
            }

            foreach (var directory in Directory.EnumerateDirectories(root))
            {
                try
                {
                    var info = new DirectoryInfo(directory);
                    if (info.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1))
                    {
                        Directory.Delete(directory, recursive: true);
                    }
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void WaitForParentExit(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            if (!process.WaitForExit(60_000))
            {
                throw new UpdateException(
                    "TailSend не завершился за 60 секунд. Обновление отменено.");
            }
        }
        catch (ArgumentException)
        {
            // Процесс уже завершился — можно продолжать.
        }
    }

    internal static string DetectInstallerTasks()
    {
        var desktopDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var desktopShortcut = string.IsNullOrWhiteSpace(desktopDirectory)
            ? string.Empty
            : Path.Combine(desktopDirectory, "TailSend.lnk");
        return BuildInstallerTasks(desktopShortcut, ExplorerContextMenu.HasEntries());
    }

    internal static string BuildInstallerTasks(string desktopShortcutPath, bool contextMenu)
    {
        var desktopIcon = !string.IsNullOrWhiteSpace(desktopShortcutPath)
            && File.Exists(desktopShortcutPath);
        return UpdatePolicy.BuildInstallerTasks(desktopIcon, contextMenu);
    }

    internal static void EnsurePortableUpdateIsNewer(
        string stagedExecutablePath,
        string installedExecutablePath)
    {
        if (!File.Exists(stagedExecutablePath))
        {
            throw new UpdateException("В распакованном архиве нет TailSend.exe.");
        }

        if (!File.Exists(installedExecutablePath))
        {
            throw new UpdateException("Текущий TailSend.exe не найден.");
        }

        if (!UpdateVersion.TryGetFileVersion(stagedExecutablePath, out var candidateVersion)
            || !UpdateVersion.TryGetFileVersion(installedExecutablePath, out var installedVersion))
        {
            throw new UpdateException(
                "Не удалось определить версию TailSend.exe для проверки обновления.");
        }

        if (!UpdateVersion.IsNewer(candidateVersion, installedVersion))
        {
            throw new UpdateException(
                $"Версия нового TailSend.exe ({UpdateVersion.ToText(candidateVersion)}) "
                + $"не новее установленной ({UpdateVersion.ToText(installedVersion)}). "
                + "Обновление отменено.");
        }
    }

    private static void StartTarget(string executablePath, string targetDirectory)
    {
        _ = Process.Start(new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = targetDirectory,
            UseShellExecute = true
        }) ?? throw new UpdateException("Не удалось запустить новую версию TailSend.");
    }

    private static void TryStartExisting(string executablePath, string targetDirectory)
    {
        try
        {
            if (File.Exists(executablePath))
            {
                StartTarget(executablePath, targetDirectory);
            }
        }
        catch (Exception ex) when (ex is Win32Exception
            or InvalidOperationException
            or UpdateException
            or IOException)
        {
        }
    }

    private static void ShowFailure(string message)
    {
        MessageBox.Show(
            message,
            "TailSend — обновление",
            MessageBoxButtons.OK,
            MessageBoxIcon.Warning);
    }

    private static void AppendLog(string logPath, string message)
    {
        File.AppendAllText(
            logPath,
            message + Environment.NewLine,
            new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static void AddArgument(ProcessStartInfo startInfo, params string[] arguments)
    {
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }
    }

    private static ApplyOptions ParseApplyOptions(string[] args)
    {
        var options = new ApplyOptions();
        for (var index = 1; index < args.Length; index += 2)
        {
            if (index + 1 >= args.Length)
            {
                throw new ArgumentException("Не хватает значения для " + args[index] + ".");
            }

            var value = args[index + 1];
            switch (args[index])
            {
                case "--wait-pid":
                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var pid)
                        || pid <= 0)
                    {
                        throw new FormatException("Некорректный идентификатор процесса.");
                    }

                    options.ParentProcessId = pid;
                    break;
                case "--mode":
                    if (!Enum.TryParse<UpdatePackageMode>(value, ignoreCase: true, out var mode))
                    {
                        throw new FormatException("Неизвестный режим обновления.");
                    }

                    options.Mode = mode;
                    break;
                case "--target-dir":
                    options.TargetDirectory = value;
                    break;
                case "--exe":
                    options.ExecutablePath = value;
                    break;
                case "--update-dir":
                    options.UpdateDirectory = value;
                    break;
                case "--installer":
                    options.InstallerPath = value;
                    break;
                case "--staging":
                    options.StagingDirectory = value;
                    break;
                default:
                    throw new ArgumentException("Неизвестный параметр: " + args[index] + ".");
            }
        }

        if (options.ParentProcessId <= 0
            || string.IsNullOrWhiteSpace(options.TargetDirectory)
            || string.IsNullOrWhiteSpace(options.ExecutablePath)
            || string.IsNullOrWhiteSpace(options.UpdateDirectory))
        {
            throw new ArgumentException("Не указаны обязательные параметры обновления.");
        }

        return options;
    }

    private sealed class ApplyOptions
    {
        public int ParentProcessId { get; set; }
        public UpdatePackageMode Mode { get; set; }
        public string TargetDirectory { get; set; } = string.Empty;
        public string ExecutablePath { get; set; } = string.Empty;
        public string UpdateDirectory { get; set; } = string.Empty;
        public string? InstallerPath { get; set; }
        public string? StagingDirectory { get; set; }
    }
}
