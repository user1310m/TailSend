using System.Text;
using System.Text.Json;

Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

var cliArgs = Environment.GetCommandLineArgs().Skip(1).ToArray();

try
{
    if (cliArgs.SequenceEqual(["file", "cp", "--targets"]))
    {
        var listExit = Environment.GetEnvironmentVariable("TAILSEND_FAKE_LIST_EXIT");
        if (int.TryParse(listExit, out var exitCode) && exitCode != 0)
        {
            Console.Error.Write(Environment.GetEnvironmentVariable("TAILSEND_FAKE_LIST_ERROR")
                ?? "fake tailscale: не удалось получить список целей");
            return exitCode;
        }

        var targetsFile = Environment.GetEnvironmentVariable("TAILSEND_FAKE_TARGETS_FILE");
        var targets = targetsFile is not null
            ? File.ReadAllText(targetsFile, Encoding.UTF8)
            : "100.64.0.2\tFake-PC\n100.64.0.3\tНоутбук\toffline; last seen 5m ago\n";
        Console.Out.Write(targets);
        return 0;
    }

    if (cliArgs.Length >= 2 && cliArgs[0] == "file" && cliArgs[1] == "cp")
    {
        var separatorIndex = Array.IndexOf(cliArgs, "--");
        if (separatorIndex < 0 || separatorIndex + 2 >= cliArgs.Length)
        {
            Console.Error.WriteLine("fake tailscale: неожиданные аргументы: " + string.Join(" | ", cliArgs));
            return 2;
        }

        var positional = cliArgs[(separatorIndex + 1)..];
        var target = positional[^1];
        var files = positional[..^1];

        var logPath = Environment.GetEnvironmentVariable("TAILSEND_FAKE_LOG");
        if (!string.IsNullOrEmpty(logPath))
        {
            File.AppendAllText(logPath, JsonSerializer.Serialize(cliArgs) + Environment.NewLine, Encoding.UTF8);
        }

        var delayText = Environment.GetEnvironmentVariable("TAILSEND_FAKE_DELAY_MS");
        if (int.TryParse(delayText, out var delayMs) && delayMs > 0)
        {
            Thread.Sleep(delayMs);
        }

        var failSubstring = Environment.GetEnvironmentVariable("TAILSEND_FAKE_FAIL_SUBSTRING");
        if (!string.IsNullOrEmpty(failSubstring))
        {
            var failedFile = files.FirstOrDefault(file =>
                file.Contains(failSubstring, StringComparison.OrdinalIgnoreCase));
            if (failedFile is not null)
            {
                Console.Error.WriteLine(
                    $"fake tailscale: не удалось отправить «{Path.GetFileName(failedFile)}» на {target}");
                return 7;
            }
        }

        return 0;
    }

    Console.Error.WriteLine("fake tailscale: неожиданные аргументы: " + string.Join(" | ", cliArgs));
    return 2;
}
catch (Exception ex)
{
    Console.Error.WriteLine("fake tailscale: " + ex.Message);
    return 99;
}
