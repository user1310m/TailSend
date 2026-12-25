namespace TailSend.Core;

public enum CliCommandKind
{
    Help,
    ListTargets,
    Send
}

public sealed record CliCommand(
    CliCommandKind Kind,
    IReadOnlyList<string> Targets,
    IReadOnlyList<string> Files);

public static class CliCommandLine
{
    public const string HelpText =
        """
        TailSend CLI — отправка файлов через Taildrop

        Использование:
          TailSend.Cli.exe list
          TailSend.Cli.exe send --target <устройство> --file <путь> [--target ...] [--file ...]
          TailSend.Cli.exe --help

        Команды:
          list             показать доступные устройства Taildrop
          send             отправить файлы на выбранные устройства
          --help, -h       показать эту справку

        Параметры send:
          -t, --target     имя или IP-адрес устройства (можно указывать несколько раз)
          -f, --file       файл или папка (можно несколько; папка упаковывается в ZIP)

        Коды выхода:
          0 — все отправки успешны
          1 — хотя бы одна отправка не удалась или была остановлена
          2 — ошибка аргументов, Tailscale или выбранного устройства
        """;

    public static bool TryParse(IReadOnlyList<string> args, out CliCommand command, out string? error)
    {
        ArgumentNullException.ThrowIfNull(args);
        command = new CliCommand(CliCommandKind.Help, [], []);
        error = null;

        if (args.Count == 0 || IsHelp(args[0]))
        {
            return true;
        }

        var verb = args[0].ToLowerInvariant();
        if (verb == "list")
        {
            if (args.Count > 1)
            {
                error = "Команда list не принимает аргументов.";
                return false;
            }

            command = new CliCommand(CliCommandKind.ListTargets, [], []);
            return true;
        }

        if (verb != "send")
        {
            error = $"Неизвестная команда «{args[0]}».";
            return false;
        }

        var targets = new List<string>();
        var files = new List<string>();
        for (var index = 1; index < args.Count; index++)
        {
            var argument = args[index];
            if (argument is "-t" or "--target" or "-f" or "--file")
            {
                if (index + 1 >= args.Count || string.IsNullOrWhiteSpace(args[index + 1]))
                {
                    error = $"Не указано значение для {argument}.";
                    return false;
                }

                var value = args[++index].Trim();
                if (argument is "-t" or "--target")
                {
                    targets.Add(value);
                }
                else
                {
                    files.Add(value);
                }
            }
            else if (argument.StartsWith('-'))
            {
                error = $"Неизвестный параметр «{argument}».";
                return false;
            }
            else
            {
                error = $"Неожиданный аргумент «{argument}». Используйте --target и --file.";
                return false;
            }
        }

        if (targets.Count == 0)
        {
            error = "Укажите хотя бы одно устройство через --target.";
            return false;
        }

        if (files.Count == 0)
        {
            error = "Укажите хотя бы один файл или папку через --file.";
            return false;
        }

        command = new CliCommand(CliCommandKind.Send, targets, files);
        return true;
    }

    private static bool IsHelp(string argument) =>
        argument is "--help" or "-h" or "help";
}

/// <summary>
/// Тонкая консольная оболочка над TailscaleClient и TransferQueue.
/// Не использует WinForms и может тестироваться с подставными TextWriter.
/// </summary>
public sealed class TailSendCli
{
    private readonly string? _cliPath;
    private readonly string _archiveDirectory;

    public TailSendCli(string? cliPath = null, string? archiveDirectory = null)
    {
        _cliPath = cliPath;
        _archiveDirectory = archiveDirectory
            ?? Path.Combine(Path.GetTempPath(), "TailSend", "outbox");
    }

    public async Task<int> RunAsync(
        IReadOnlyList<string> args,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        if (!CliCommandLine.TryParse(args, out var command, out var parseError))
        {
            error.WriteLine(parseError);
            error.WriteLine();
            error.WriteLine(CliCommandLine.HelpText);
            return 2;
        }

        if (command.Kind == CliCommandKind.Help)
        {
            output.WriteLine(CliCommandLine.HelpText);
            return 0;
        }

        var cliPath = _cliPath ?? TailscaleLocator.FindExecutable();
        if (cliPath is null)
        {
            error.WriteLine(
                "tailscale.exe не найден. Установите Tailscale для Windows или задайте переменную "
                + "TAILSEND_TAILSCALE_PATH.");
            return 2;
        }

        var client = new TailscaleClient(cliPath);
        return command.Kind == CliCommandKind.ListTargets
            ? await ListTargetsAsync(client, output, error, cancellationToken)
            : await SendAsync(client, command, output, error, cancellationToken);
    }

    private static async Task<int> ListTargetsAsync(
        TailscaleClient client,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        try
        {
            var targets = await client.GetTargetsAsync(cancellationToken);
            if (targets.Count == 0)
            {
                output.WriteLine("Доступных для Taildrop устройств нет.");
                return 0;
            }

            foreach (var target in targets)
            {
                output.WriteLine($"{target.Address}\t{target.Name}\t{StatusText(target.Availability)}");
            }

            return 0;
        }
        catch (TailscaleException ex)
        {
            error.WriteLine(ex.Message);
            return 2;
        }
        catch (OperationCanceledException)
        {
            error.WriteLine("Операция отменена.");
            return 1;
        }
    }

    private async Task<int> SendAsync(
        TailscaleClient client,
        CliCommand command,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<TaildropTarget> available;
        try
        {
            available = await client.GetTargetsAsync(cancellationToken);
        }
        catch (TailscaleException ex)
        {
            error.WriteLine(ex.Message);
            return 2;
        }
        catch (OperationCanceledException)
        {
            error.WriteLine("Операция отменена.");
            return 1;
        }

        var selectedTargets = new List<TaildropTarget>();
        var selectedAddresses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var requestedTarget in command.Targets)
        {
            var matches = available
                .Where(target =>
                    string.Equals(target.Address, requestedTarget, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(target.Name, requestedTarget, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (matches.Count == 0)
            {
                error.WriteLine($"Устройство «{requestedTarget}» не найдено.");
                if (available.Count > 0)
                {
                    error.WriteLine("Доступные устройства: "
                        + string.Join(", ", available.Select(target => $"{target.Name} ({target.Address})")));
                }

                return 2;
            }

            if (matches.Count > 1)
            {
                error.WriteLine(
                    $"Имя «{requestedTarget}» соответствует нескольким устройствам. Укажите IP-адрес.");
                return 2;
            }

            if (selectedAddresses.Add(matches[0].Address))
            {
                selectedTargets.Add(matches[0]);
            }
        }

        if (selectedTargets.Count == 0)
        {
            error.WriteLine("Не выбрано ни одного устройства.");
            return 2;
        }

        var archiver = new FolderArchiver(_archiveDirectory);
        var temporaryArchives = new List<string>();
        var files = new List<string>();
        try
        {
            foreach (var requestedFile in command.Files)
            {
                if (Directory.Exists(requestedFile))
                {
                    try
                    {
                        var archived = archiver.CreateArchive(requestedFile);
                        temporaryArchives.Add(archived.ArchivePath);
                        files.Add(archived.ArchivePath);
                        output.WriteLine(
                            $"Папка упакована: «{Path.GetFileName(archived.ArchivePath)}» "
                            + $"({FormatFileSize(archived.SizeBytes)}).");
                    }
                    catch (FolderArchiveException ex)
                    {
                        error.WriteLine(ex.Message);
                        return 2;
                    }
                }
                else
                {
                    files.Add(requestedFile);
                }
            }

            foreach (var offlineTarget in selectedTargets
                         .Where(target => target.Availability == TaildropAvailability.Offline))
            {
                output.WriteLine(
                    $"Предупреждение: устройство «{offlineTarget.Name}» помечено как офлайн, пробую отправить.");
            }

            var items = TransferPlanner.CreateItems(files, selectedTargets);
            var queue = new TransferQueue(client);
            var progress = new InlineProgress<TransferProgress>(item =>
            {
                var fileName = Path.GetFileName(item.FilePath);
                if (string.IsNullOrEmpty(fileName))
                {
                    fileName = item.FilePath;
                }

                var targetName = item.Target?.Name ?? string.Empty;
                switch (item.Kind)
                {
                    case TransferEventKind.Started:
                        output.WriteLine(
                            $"[{item.Index + 1}/{item.Total}] «{fileName}» → «{targetName}»…");
                        break;
                    case TransferEventKind.Succeeded:
                        output.WriteLine(
                            $"[{item.Index + 1}/{item.Total}] «{fileName}» → «{targetName}» — отправлено.");
                        break;
                    case TransferEventKind.Failed:
                        error.WriteLine(
                            $"[{item.Index + 1}/{item.Total}] «{fileName}» → «{targetName}» — ошибка: {item.Message}");
                        break;
                    case TransferEventKind.Stopped:
                        error.WriteLine("Отправка остановлена после текущей.");
                        break;
                }
            });

            TransferResult result;
            try
            {
                result = await queue.SendAsync(items, progress, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                error.WriteLine("Операция отменена.");
                return 1;
            }

            var succeeded = result.Outcomes.Count(outcome => outcome.Succeeded);
            var failed = result.Outcomes.Count(outcome => !outcome.Succeeded);
            output.WriteLine($"Готово: успешно {succeeded}, ошибок {failed}.");
            if (result.WasStopped)
            {
                output.WriteLine("Отправка остановлена после текущей.");
            }

            return result.WasStopped || failed > 0 ? 1 : 0;
        }
        finally
        {
            foreach (var archive in temporaryArchives)
            {
                try
                {
                    if (File.Exists(archive))
                    {
                        File.Delete(archive);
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
    }

    private static string StatusText(TaildropAvailability availability) => availability switch
    {
        TaildropAvailability.Online => "онлайн",
        TaildropAvailability.Offline => "офлайн",
        _ => "статус неизвестен"
    };

    private static string FormatFileSize(long bytes)
    {
        string[] units = ["Б", "КБ", "МБ", "ГБ", "ТБ"];
        double value = bytes;
        var unitIndex = 0;
        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }

        return unitIndex == 0
            ? $"{bytes:N0} {units[unitIndex]}"
            : $"{value:0.##} {units[unitIndex]}";
    }

    private sealed class InlineProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
