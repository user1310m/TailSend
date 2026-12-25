using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace TailSend.Core;

public sealed record FileSendResult(bool Succeeded, string? Error);

public sealed class TailscaleClient
{
    private static readonly Regex AnsiEscape = new(
        @"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07]*(?:\x07|\x1B\\))",
        RegexOptions.Compiled);

    private static readonly TimeSpan TargetsTimeout = TimeSpan.FromSeconds(20);

    public TailscaleClient(string cliPath)
    {
        if (string.IsNullOrWhiteSpace(cliPath))
        {
            throw new ArgumentException("Путь к tailscale.exe не указан.", nameof(cliPath));
        }

        CliPath = cliPath;
    }

    public string CliPath { get; }

    public async Task<IReadOnlyList<TaildropTarget>> GetTargetsAsync(CancellationToken cancellationToken = default)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TargetsTimeout);

        CliResult result;
        try
        {
            result = await RunAsync(["file", "cp", "--targets"], timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TailscaleException(
                "Tailscale не ответил за 20 секунд. Убедитесь, что служба Tailscale запущена, и повторите попытку.");
        }

        if (result.ExitCode != 0)
        {
            throw new TailscaleException(BuildFriendlyError(result));
        }

        return TaildropTargetParser.Parse(result.StandardOutput);
    }

    public async Task<FileSendResult> SendFileAsync(string filePath, TaildropTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);

        if (Directory.Exists(filePath))
        {
            return new FileSendResult(false, "Папки не поддерживаются. Выберите отдельные файлы.");
        }

        if (!File.Exists(filePath))
        {
            return new FileSendResult(false, $"Файл не найден: {filePath}");
        }

        CliResult result;
        try
        {
            // "--" защищает имена файлов, начинающиеся с дефиса.
            result = await RunAsync(
            [
                "file", "cp", "--update-interval=0", "--", filePath, target.ToCliArgument()
            ]);
        }
        catch (TailscaleException ex)
        {
            return new FileSendResult(false, ex.Message);
        }

        return result.ExitCode == 0
            ? new FileSendResult(true, null)
            : new FileSendResult(false, BuildFriendlyError(result));
    }

    private async Task<CliResult> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken = default)
    {
        if (!TailscaleLocator.IsUsableFile(CliPath))
        {
            throw new TailscaleException(
                $"tailscale.exe не найден по пути «{CliPath}». Укажите актуальный путь в настройках программы.");
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = CliPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        // Taildrop выводит прогресс только в терминал; явно отключаем цвет.
        startInfo.Environment["NO_COLOR"] = "1";

        Process? process;
        try
        {
            process = Process.Start(startInfo);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new TailscaleException($"Не удалось запустить tailscale.exe: {ex.Message}", ex);
        }

        if (process is null)
        {
            throw new TailscaleException("Не удалось запустить tailscale.exe: процесс не был создан.");
        }

        using (process)
        {
            var standardOutputTask = process.StandardOutput.ReadToEndAsync();
            var standardErrorTask = process.StandardError.ReadToEndAsync();

            try
            {
                await process.WaitForExitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
                catch (InvalidOperationException)
                {
                    // Процесс уже завершился между проверкой и Kill.
                }

                throw;
            }

            var standardOutput = await standardOutputTask;
            var standardError = await standardErrorTask;
            return new CliResult(process.ExitCode, standardOutput, standardError);
        }
    }

    private static string BuildFriendlyError(CliResult result)
    {
        var error = Clean(result.StandardError);
        var output = Clean(result.StandardOutput);
        var details = error.Length > 0 ? error : output;
        if (details.Length == 0)
        {
            details = $"tailscale завершился с кодом {result.ExitCode}.";
        }

        if (details.Contains("failed to connect to local tailscaled", StringComparison.OrdinalIgnoreCase)
            || details.Contains("no tailscaled process found", StringComparison.OrdinalIgnoreCase)
            || details.Contains("Access is denied", StringComparison.OrdinalIgnoreCase))
        {
            return "Не удалось подключиться к Tailscale. Убедитесь, что Tailscale установлен, запущен "
                + "и доступен текущему пользователю.\n\n" + details;
        }

        return "Tailscale сообщил об ошибке:\n" + details;
    }

    private static string Clean(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        return AnsiEscape.Replace(text, string.Empty)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Trim();
    }

    private sealed record CliResult(int ExitCode, string StandardOutput, string StandardError);
}
