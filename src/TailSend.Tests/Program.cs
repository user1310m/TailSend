using System.IO.Compression;
using System.Text;
using System.Text.Json;
using TailSend.Core;

Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

var tests = new (string Name, Func<Task> Run)[]
{
    ("Разбор целей Taildrop", Tests.ParseTargets),
    ("Аргумент цели для IPv4 и IPv6", Tests.FormatTargetArgument),
    ("Сохранение и загрузка настроек", Tests.SettingsRoundTrip),
    ("Настройки: путь переопределяется переменной окружения", Tests.SettingsPathCanBeOverridden),
    ("Поиск tailscale.exe по переменной окружения", Tests.LocatorUsesOverride),
    ("Получение целей через заглушку tailscale.exe", Tests.FakeListsTargets),
    ("Ошибка подключения к tailscaled", Tests.FriendlyConnectionError),
    ("Отсутствующий tailscale.exe", Tests.MissingExecutable),
    ("Очередь: успех, ошибка, успех", Tests.TransferQueueContinuesAfterFailure),
    ("Очередь: отсутствующий файл", Tests.TransferQueueReportsMissingFile),
    ("Очередь: два устройства и два файла", Tests.TransferQueueSendsEveryPair),
    ("Очередь: остановка после текущей", Tests.StopAfterCurrentTransfer),
    ("CLI: справка", Tests.CliHelp),
    ("CLI: список устройств", Tests.CliListsTargets),
    ("CLI: отправка на два устройства", Tests.CliSendsFilesToTwoTargets),
    ("CLI: неизвестное устройство", Tests.CliUnknownTarget),
    ("CLI: ошибка отправки даёт код 1", Tests.CliReportsFailedTransfer),
    ("Папка упаковывается в ZIP", Tests.FolderArchiveContainsSourceTree),
    ("Имена временных архивов уникальны", Tests.FolderArchiveNamesAreUnique),
    ("Ошибки упаковки папок", Tests.FolderArchiveErrors)
};

var failed = 0;
foreach (var test in tests)
{
    try
    {
        await test.Run();
        Console.WriteLine("PASS  " + test.Name);
    }
    catch (Exception ex)
    {
        failed++;
        Console.WriteLine("FAIL  " + test.Name);
        Console.WriteLine(ex);
    }
}

Console.WriteLine();
Console.WriteLine($"Итого: {tests.Length - failed} из {tests.Length} тестов прошли.");
return failed == 0 ? 0 : 1;

internal static class Tests
{
    public static Task ParseTargets()
    {
        var output = string.Join("\n",
        [
            "100.64.0.4\tZeta",
            "fd7a:115c:a1e0::1\tАльфа\toffline; last seen 5m ago",
            "100.64.0.2\tBeta\tunknown-status; last seen 1h ago",
            "это не цель",
            "\tБезАдреса\tignored",
            ""
        ]);

        var targets = TaildropTargetParser.Parse(output);
        Check.Equal(3, targets.Count, "количество целей");
        Check.Equal("Zeta", targets[0].Name, "первой идёт онлайн-цель");
        Check.Equal(TaildropAvailability.Online, targets[0].Availability);
        Check.Equal("Beta", targets[1].Name, "второй идёт цель с неизвестным статусом");
        Check.Equal(TaildropAvailability.Unknown, targets[1].Availability);
        Check.Equal("Альфа", targets[2].Name, "последней идёт офлайн-цель");
        Check.Equal(TaildropAvailability.Offline, targets[2].Availability);
        Check.True(targets[2].Detail.StartsWith("offline", StringComparison.Ordinal), "detail офлайн-цели сохранён");
        Check.Equal("Альфа (офлайн)", targets[2].DisplayName);
        return Task.CompletedTask;
    }

    public static Task FormatTargetArgument()
    {
        var ipv4 = new TaildropTarget("100.64.0.2", "PC", TaildropAvailability.Online);
        var ipv6 = new TaildropTarget("fd7a:115c:a1e0::1", "PC", TaildropAvailability.Online);
        var bracketed = new TaildropTarget("[fd7a:115c:a1e0::1]", "PC", TaildropAvailability.Online);

        Check.Equal("100.64.0.2:", ipv4.ToCliArgument());
        Check.Equal("[fd7a:115c:a1e0::1]:", ipv6.ToCliArgument());
        Check.Equal("[fd7a:115c:a1e0::1]:", bracketed.ToCliArgument());
        return Task.CompletedTask;
    }

    public static Task SettingsRoundTrip()
    {
        using var temp = new TempDirectory();
        var store = new SettingsStore(Path.Combine(temp.DirectoryPath, "nested", "settings.json"));
        var expectedPath = @"C:\Fake\Tailscale\tailscale.exe";
        var expectedTargets = new List<string> { "100.64.0.2", "fd7a:115c:a1e0::1" };

        store.Save(new AppSettings
        {
            TailscalePath = expectedPath,
            WindowWidth = 1024,
            WindowHeight = 768,
            LastTargetAddresses = expectedTargets
        });
        var loaded = store.Load();

        Check.Equal(expectedPath, loaded.TailscalePath, "путь к CLI сохранён");
        Check.True(loaded.WindowWidth == 1024, "ширина окна сохранена");
        Check.True(loaded.WindowHeight == 768, "высота окна сохранена");
        Check.Equal(string.Join(",", expectedTargets), string.Join(",", loaded.LastTargetAddresses ?? []),
            "последние отмеченные устройства сохранены");
        Check.True(File.Exists(store.FilePath), "файл настроек создан");
        return Task.CompletedTask;
    }

    public static Task SettingsPathCanBeOverridden()
    {
        using var temp = new TempDirectory();
        var customPath = Path.Combine(temp.DirectoryPath, "custom", "settings.json");

        return TestEnvironment.WithVariablesAsync(
            new Dictionary<string, string?> { ["TAILSEND_SETTINGS_PATH"] = customPath },
            () =>
            {
                var store = SettingsStore.CreateDefault();
                Check.Equal(Path.GetFullPath(customPath), Path.GetFullPath(store.FilePath),
                    "CreateDefault использует TAILSEND_SETTINGS_PATH");
                return Task.CompletedTask;
            });
    }

    public static async Task LocatorUsesOverride()
    {
        var fake = TestEnvironment.FakeTailscalePath();
        await TestEnvironment.WithVariablesAsync(
            new Dictionary<string, string?> { ["TAILSEND_TAILSCALE_PATH"] = fake },
            () =>
            {
                Check.Equal(Path.GetFullPath(fake), TailscaleLocator.FindExecutable(), "найден заданный путь");
                return Task.CompletedTask;
            });
    }

    public static async Task FakeListsTargets()
    {
        using var temp = new TempDirectory();
        var targetsFile = Path.Combine(temp.DirectoryPath, "targets.txt");
        await File.WriteAllTextAsync(targetsFile,
            "100.64.0.20\tРабочий ПК\n100.64.0.21\tНоутбук\toffline; last seen 2m ago\n", Encoding.UTF8);

        await TestEnvironment.WithVariablesAsync(
            new Dictionary<string, string?> { ["TAILSEND_FAKE_TARGETS_FILE"] = targetsFile },
            async () =>
            {
                var client = new TailscaleClient(TestEnvironment.FakeTailscalePath());
                var targets = await client.GetTargetsAsync();
                Check.Equal(2, targets.Count, "получено две цели");
                Check.Equal("Рабочий ПК", targets[0].Name, "кириллическое имя прочитано");
                Check.Equal(TaildropAvailability.Offline, targets[1].Availability);
            });
    }

    public static async Task FriendlyConnectionError()
    {
        await TestEnvironment.WithVariablesAsync(
            new Dictionary<string, string?>
            {
                ["TAILSEND_FAKE_LIST_EXIT"] = "1",
                ["TAILSEND_FAKE_LIST_ERROR"] =
                    "failed to connect to local tailscaled (fake): Access is denied"
            },
            async () =>
            {
                var client = new TailscaleClient(TestEnvironment.FakeTailscalePath());
                var error = await Check.ThrowsAsync<TailscaleException>(() => client.GetTargetsAsync());
                Check.Contains("Не удалось подключиться к Tailscale", error.Message);
                Check.Contains("Access is denied", error.Message);
            });
    }

    public static async Task MissingExecutable()
    {
        using var temp = new TempDirectory();
        var missingPath = Path.Combine(temp.DirectoryPath, "missing-tailscale.exe");
        var client = new TailscaleClient(missingPath);

        var listError = await Check.ThrowsAsync<TailscaleException>(() => client.GetTargetsAsync());
        Check.Contains("не найден", listError.Message);

        var file = Path.Combine(temp.DirectoryPath, "sample.txt");
        await File.WriteAllTextAsync(file, "sample");
        var sendResult = await client.SendFileAsync(
            file,
            new TaildropTarget("100.64.0.2", "PC", TaildropAvailability.Online));
        Check.True(!sendResult.Succeeded, "отправка должна завершиться ошибкой");
        Check.Contains("не найден", sendResult.Error);
    }

    public static async Task TransferQueueContinuesAfterFailure()
    {
        using var temp = new TempDirectory();
        var fixture = await FakeFixture.CreateAsync(temp);
        var alpha = await fixture.CreateFileAsync("alpha.txt", "A");
        var beta = await fixture.CreateFileAsync("beta.txt", "B");
        var gamma = await fixture.CreateFileAsync("gamma.txt", "C");
        var logPath = Path.Combine(temp.DirectoryPath, "invocations.log");
        var events = new List<TransferProgress>();

        await TestEnvironment.WithVariablesAsync(
            new Dictionary<string, string?>
            {
                ["TAILSEND_FAKE_TARGETS_FILE"] = fixture.TargetsFile,
                ["TAILSEND_FAKE_LOG"] = logPath,
                ["TAILSEND_FAKE_FAIL_SUBSTRING"] = "beta.txt",
                ["TAILSEND_FAKE_DELAY_MS"] = "0"
            },
            async () =>
            {
                var items = TransferPlanner.CreateItems([alpha, beta, gamma], [fixture.Target]);
                var result = await fixture.Sender.SendAsync(
                    items,
                    new InlineProgress<TransferProgress>(events.Add));

                Check.True(!result.WasStopped, "остановка не запрашивалась");
                Check.Equal(3, result.Outcomes.Count);
                Check.True(result.Outcomes[0].Succeeded, "alpha отправлен");
                Check.True(!result.Outcomes[1].Succeeded, "beta должен завершиться ошибкой");
                Check.Contains("beta.txt", result.Outcomes[1].Error);
                Check.True(result.Outcomes[2].Succeeded, "gamma отправлен после ошибки");

                var kinds = events.Select(item => item.Kind).ToArray();
                Check.Equal(
                    string.Join(",", new[]
                    {
                        TransferEventKind.Started, TransferEventKind.Succeeded,
                        TransferEventKind.Started, TransferEventKind.Failed,
                        TransferEventKind.Started, TransferEventKind.Succeeded
                    }),
                    string.Join(",", kinds),
                    "события по каждому файлу");
            });

        var invocations = await ReadInvocationsAsync(logPath);
        Check.Equal(3, invocations.Count, "три запуска tailscale file cp");
        var expected = new[]
        {
            "file", "cp", "--update-interval=0", "--", alpha, "100.64.0.100:"
        };
        Check.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(invocations[0]),
            "точные аргументы вызова без оболочки");
        Check.Equal(alpha, invocations[0][4]);
        Check.Equal("100.64.0.100:", invocations[0][5]);
        Check.Equal(gamma, invocations[2][4]);
    }

    public static async Task TransferQueueReportsMissingFile()
    {
        using var temp = new TempDirectory();
        var fixture = await FakeFixture.CreateAsync(temp);
        var existing = await fixture.CreateFileAsync("existing.txt", "X");
        var missing = Path.Combine(temp.DirectoryPath, "disappeared.txt");
        var logPath = Path.Combine(temp.DirectoryPath, "invocations.log");

        await TestEnvironment.WithVariablesAsync(
            new Dictionary<string, string?>
            {
                ["TAILSEND_FAKE_TARGETS_FILE"] = fixture.TargetsFile,
                ["TAILSEND_FAKE_LOG"] = logPath,
                ["TAILSEND_FAKE_FAIL_SUBSTRING"] = null
            },
            async () =>
            {
                var items = TransferPlanner.CreateItems([missing, existing], [fixture.Target]);
                var result = await fixture.Sender.SendAsync(items);
                Check.Equal(2, result.Outcomes.Count);
                Check.True(!result.Outcomes[0].Succeeded, "отсутствующий файл не отправлен");
                Check.Contains("Файл не найден", result.Outcomes[0].Error);
                Check.True(result.Outcomes[1].Succeeded, "следующий файл отправлен");
            });

        var invocations = await ReadInvocationsAsync(logPath);
        Check.Equal(1, invocations.Count, "CLI запускался только для существующего файла");
        Check.Equal(existing, invocations[0][4]);
    }

    public static async Task StopAfterCurrentTransfer()
    {
        using var temp = new TempDirectory();
        var fixture = await FakeFixture.CreateAsync(temp);
        var alpha = await fixture.CreateFileAsync("alpha.txt", "A");
        var beta = await fixture.CreateFileAsync("beta.txt", "B");
        var logPath = Path.Combine(temp.DirectoryPath, "invocations.log");
        var events = new List<TransferProgress>();

        await TestEnvironment.WithVariablesAsync(
            new Dictionary<string, string?>
            {
                ["TAILSEND_FAKE_TARGETS_FILE"] = fixture.TargetsFile,
                ["TAILSEND_FAKE_LOG"] = logPath,
                ["TAILSEND_FAKE_FAIL_SUBSTRING"] = null
            },
            async () =>
            {
                using var stopCts = new CancellationTokenSource();
                var progress = new InlineProgress<TransferProgress>(item =>
                {
                    events.Add(item);
                    if (item.Kind == TransferEventKind.Started)
                    {
                        stopCts.Cancel();
                    }
                });

                var items = TransferPlanner.CreateItems([alpha, beta], [fixture.Target]);
                var result = await fixture.Sender.SendAsync(items, progress, stopCts.Token);

                Check.True(result.WasStopped, "отправка должна быть остановлена");
                Check.Equal(1, result.Outcomes.Count, "текущий файл завершён, следующий не начат");
                Check.True(result.Outcomes[0].Succeeded, "текущий файл отправлен");
                Check.Equal(
                    string.Join(",", new[]
                    {
                        TransferEventKind.Started, TransferEventKind.Succeeded, TransferEventKind.Stopped
                    }),
                    string.Join(",", events.Select(item => item.Kind)),
                    "события остановки");
            });

        var invocations = await ReadInvocationsAsync(logPath);
        Check.Equal(1, invocations.Count, "второй файл не отправлялся");
        Check.Equal(alpha, invocations[0][4]);
    }

    public static async Task TransferQueueSendsEveryPair()
    {
        using var temp = new TempDirectory();
        var fixture = await FakeFixture.CreateAsync(
            temp,
            "100.64.0.100\tПервый ПК\n100.64.0.101\tВторой ПК\n");
        Check.Equal(2, fixture.Targets.Count, "получены два устройства");
        var alpha = await fixture.CreateFileAsync("alpha.txt", "A");
        var beta = await fixture.CreateFileAsync("beta.txt", "B");
        var logPath = Path.Combine(temp.DirectoryPath, "invocations.log");
        var events = new List<TransferProgress>();

        var items = TransferPlanner.CreateItems([alpha, beta], fixture.Targets);
        Check.Equal(4, items.Count, "очередь содержит четыре пары");
        Check.Equal(alpha, items[0].FilePath, "сначала первый файл первого устройства");
        Check.Equal(fixture.Targets[0].Address, items[0].Target.Address);
        Check.Equal(beta, items[1].FilePath);
        Check.Equal(alpha, items[2].FilePath, "затем файлы второго устройства");
        Check.Equal(fixture.Targets[1].Address, items[2].Target.Address);

        await TestEnvironment.WithVariablesAsync(
            new Dictionary<string, string?>
            {
                ["TAILSEND_FAKE_TARGETS_FILE"] = fixture.TargetsFile,
                ["TAILSEND_FAKE_LOG"] = logPath,
                ["TAILSEND_FAKE_FAIL_SUBSTRING"] = "beta.txt",
                ["TAILSEND_FAKE_DELAY_MS"] = "0"
            },
            async () =>
            {
                var result = await fixture.Sender.SendAsync(
                    items,
                    new InlineProgress<TransferProgress>(events.Add));

                Check.True(!result.WasStopped, "остановка не запрашивалась");
                Check.Equal(4, result.Outcomes.Count, "выполнены все четыре пары");
                Check.Equal(
                    "True,False,True,False",
                    string.Join(",", result.Outcomes.Select(outcome => outcome.Succeeded)),
                    "beta не отправлен ни на одно устройство, alpha отправлен на оба");
                Check.Equal(fixture.Targets[1].Address, result.Outcomes[3].Item.Target.Address);
                Check.Equal(8, events.Count, "по два события на каждую пару");
                Check.True(events.All(item => item.Total == 4), "общее количество передано во всех событиях");
                Check.Equal(0, events[0].Index);
                Check.Equal(2, events[4].Index, "второе устройство начинается с индекса 2");
                Check.Equal(
                    string.Join(",", new[]
                    {
                        TransferEventKind.Started, TransferEventKind.Succeeded,
                        TransferEventKind.Started, TransferEventKind.Failed,
                        TransferEventKind.Started, TransferEventKind.Succeeded,
                        TransferEventKind.Started, TransferEventKind.Failed
                    }),
                    string.Join(",", events.Select(item => item.Kind)),
                    "события по всем парам");
            });

        var invocations = await ReadInvocationsAsync(logPath);
        Check.Equal(4, invocations.Count, "четыре запуска tailscale file cp");
        Check.Equal(alpha, invocations[0][4]);
        Check.Equal(fixture.Targets[0].ToCliArgument(), invocations[0][5]);
        Check.Equal(alpha, invocations[2][4]);
        Check.Equal(fixture.Targets[1].ToCliArgument(), invocations[2][5]);
    }

    public static async Task CliHelp()
    {
        using var temp = new TempDirectory();
        var output = new StringWriter();
        var error = new StringWriter();
        var exitCode = await new TailSendCli(
            cliPath: "unused",
            archiveDirectory: Path.Combine(temp.DirectoryPath, "outbox"))
            .RunAsync(["--help"], output, error);

        Check.Equal(0, exitCode, "код выхода справки");
        Check.Contains("Использование:", output.ToString());
        Check.Contains("--target", output.ToString());
        Check.Equal(string.Empty, error.ToString(), "справка не пишет в stderr");
    }

    public static async Task CliListsTargets()
    {
        using var temp = new TempDirectory();
        var fixture = await FakeFixture.CreateAsync(
            temp,
            "100.64.0.100\tПервый ПК\n100.64.0.101\tВторой ПК\toffline; last seen 5m ago\n");
        var output = new StringWriter();
        var error = new StringWriter();
        var exitCode = -1;

        await TestEnvironment.WithVariablesAsync(
            new Dictionary<string, string?> { ["TAILSEND_FAKE_TARGETS_FILE"] = fixture.TargetsFile },
            async () =>
            {
                exitCode = await new TailSendCli(
                    cliPath: TestEnvironment.FakeTailscalePath(),
                    archiveDirectory: Path.Combine(temp.DirectoryPath, "outbox"))
                    .RunAsync(["list"], output, error);
            });

        Check.Equal(0, exitCode, "код выхода list");
        Check.Equal(string.Empty, error.ToString(), "list не пишет в stderr");
        var text = output.ToString();
        Check.Contains("Первый ПК", text);
        Check.Contains("Второй ПК", text);
        Check.Contains("100.64.0.101", text);
        Check.Contains("офлайн", text);
        Check.Contains("онлайн", text);
    }

    public static async Task CliSendsFilesToTwoTargets()
    {
        using var temp = new TempDirectory();
        var fixture = await FakeFixture.CreateAsync(
            temp,
            "100.64.0.100\tПервый ПК\n100.64.0.101\tВторой ПК\n");
        var alpha = await fixture.CreateFileAsync("alpha.txt", "A");
        var beta = await fixture.CreateFileAsync("beta.txt", "B");
        var logPath = Path.Combine(temp.DirectoryPath, "invocations.log");
        var output = new StringWriter();
        var error = new StringWriter();
        var exitCode = -1;

        await TestEnvironment.WithVariablesAsync(
            new Dictionary<string, string?>
            {
                ["TAILSEND_FAKE_TARGETS_FILE"] = fixture.TargetsFile,
                ["TAILSEND_FAKE_LOG"] = logPath,
                ["TAILSEND_FAKE_FAIL_SUBSTRING"] = null,
                ["TAILSEND_FAKE_DELAY_MS"] = "0"
            },
            async () =>
            {
                exitCode = await new TailSendCli(
                    cliPath: TestEnvironment.FakeTailscalePath(),
                    archiveDirectory: Path.Combine(temp.DirectoryPath, "outbox"))
                    .RunAsync(
                    [
                        "send", "--target", "Первый ПК", "--target", "100.64.0.101",
                        "--file", alpha, "--file", beta
                    ], output, error);
            });

        Check.Equal(0, exitCode, "код выхода send");
        Check.Equal(string.Empty, error.ToString(), "успешная отправка не пишет в stderr");
        Check.Contains("Готово: успешно 4, ошибок 0.", output.ToString());

        var invocations = await ReadInvocationsAsync(logPath);
        Check.Equal(4, invocations.Count, "CLI выполнил четыре пары");
        var firstTarget = fixture.Targets.Single(target => target.Name == "Первый ПК");
        var secondTarget = fixture.Targets.Single(target => target.Name == "Второй ПК");
        Check.Equal(alpha, invocations[0][4]);
        Check.Equal(firstTarget.ToCliArgument(), invocations[0][5]);
        Check.Equal(beta, invocations[1][4]);
        Check.Equal(secondTarget.ToCliArgument(), invocations[2][5]);
    }

    public static async Task CliUnknownTarget()
    {
        using var temp = new TempDirectory();
        var fixture = await FakeFixture.CreateAsync(temp);
        var file = await fixture.CreateFileAsync("alpha.txt", "A");
        var output = new StringWriter();
        var error = new StringWriter();
        var exitCode = -1;

        await TestEnvironment.WithVariablesAsync(
            new Dictionary<string, string?> { ["TAILSEND_FAKE_TARGETS_FILE"] = fixture.TargetsFile },
            async () =>
            {
                exitCode = await new TailSendCli(
                    cliPath: TestEnvironment.FakeTailscalePath(),
                    archiveDirectory: Path.Combine(temp.DirectoryPath, "outbox"))
                    .RunAsync(
                        ["send", "--target", "Нет такого устройства", "--file", file],
                        output,
                        error);
            });

        Check.Equal(2, exitCode, "неизвестная цель — код 2");
        Check.Contains("не найдено", error.ToString());
        Check.Contains("Тестовый ПК", error.ToString());
        Check.Equal(string.Empty, output.ToString(), "до ошибки цель не отправлялась");
    }

    public static async Task CliReportsFailedTransfer()
    {
        using var temp = new TempDirectory();
        var fixture = await FakeFixture.CreateAsync(temp);
        var file = await fixture.CreateFileAsync("alpha.txt", "A");
        var logPath = Path.Combine(temp.DirectoryPath, "invocations.log");
        var output = new StringWriter();
        var error = new StringWriter();
        var exitCode = -1;

        await TestEnvironment.WithVariablesAsync(
            new Dictionary<string, string?>
            {
                ["TAILSEND_FAKE_TARGETS_FILE"] = fixture.TargetsFile,
                ["TAILSEND_FAKE_LOG"] = logPath,
                ["TAILSEND_FAKE_FAIL_SUBSTRING"] = "alpha.txt",
                ["TAILSEND_FAKE_DELAY_MS"] = "0"
            },
            async () =>
            {
                exitCode = await new TailSendCli(
                    cliPath: TestEnvironment.FakeTailscalePath(),
                    archiveDirectory: Path.Combine(temp.DirectoryPath, "outbox"))
                    .RunAsync(
                        ["send", "--target", fixture.Target.Address, "--file", file],
                        output,
                        error);
            });

        Check.Equal(1, exitCode, "ошибка отправки — код 1");
        Check.Contains("ошибка", error.ToString());
        Check.Contains("alpha.txt", error.ToString());
        Check.Contains("Готово: успешно 0, ошибок 1.", output.ToString());
    }

    public static Task FolderArchiveContainsSourceTree()
    {
        using var temp = new TempDirectory();
        var sourceFolder = Path.Combine(temp.DirectoryPath, "Отчёт проекта");
        Directory.CreateDirectory(Path.Combine(sourceFolder, "вложенная"));
        Directory.CreateDirectory(Path.Combine(sourceFolder, "пустая"));
        File.WriteAllText(Path.Combine(sourceFolder, "вложенная", "файл.txt"), "содержимое", Encoding.UTF8);

        var archiver = new FolderArchiver(Path.Combine(temp.DirectoryPath, "outbox"));
        var archived = archiver.CreateArchive(sourceFolder);

        Check.True(File.Exists(archived.ArchivePath), "ZIP-архив создан");
        Check.Equal("Отчёт проекта.zip", Path.GetFileName(archived.ArchivePath));
        Check.Equal(sourceFolder, archived.SourceFolder);
        Check.True(archived.SizeBytes > 0, "размер архива больше нуля");

        using var archive = ZipFile.OpenRead(archived.ArchivePath);
        var entryNames = archive.Entries.Select(entry => entry.FullName.Replace('\\', '/')).ToList();
        Check.True(entryNames.All(name => name.StartsWith("Отчёт проекта/", StringComparison.Ordinal)),
            "все записи архива находятся внутри исходной папки");
        Check.True(entryNames.Contains("Отчёт проекта/вложенная/файл.txt"), "вложенный файл сохранён");
        Check.True(entryNames.Contains("Отчёт проекта/пустая/"), "пустая папка сохранена");
        return Task.CompletedTask;
    }

    public static Task FolderArchiveNamesAreUnique()
    {
        using var temp = new TempDirectory();
        var sourceFolder = Path.Combine(temp.DirectoryPath, "Документы");
        Directory.CreateDirectory(sourceFolder);
        File.WriteAllText(Path.Combine(sourceFolder, "файл.txt"), "данные");
        var archiver = new FolderArchiver(Path.Combine(temp.DirectoryPath, "outbox"));

        var first = archiver.CreateArchive(sourceFolder);
        var second = archiver.CreateArchive(sourceFolder);
        var third = archiver.CreateArchive(sourceFolder);

        Check.Equal("Документы.zip", Path.GetFileName(first.ArchivePath));
        Check.Equal("Документы (2).zip", Path.GetFileName(second.ArchivePath));
        Check.Equal("Документы (3).zip", Path.GetFileName(third.ArchivePath));
        Check.True(File.Exists(first.ArchivePath) && File.Exists(second.ArchivePath) && File.Exists(third.ArchivePath),
            "все архивы сохранены");
        return Task.CompletedTask;
    }

    public static Task FolderArchiveErrors()
    {
        using var temp = new TempDirectory();
        var archiver = new FolderArchiver(Path.Combine(temp.DirectoryPath, "outbox"));

        var missingFolder = Path.Combine(temp.DirectoryPath, "нет такой папки");
        var missingError = Check.Throws<FolderArchiveException>(() => archiver.CreateArchive(missingFolder));
        Check.Contains("Папка не найдена", missingError.Message);

        var filePath = Path.Combine(temp.DirectoryPath, "это файл.txt");
        File.WriteAllText(filePath, "не папка");
        var fileError = Check.Throws<FolderArchiveException>(() => archiver.CreateArchive(filePath));
        Check.Contains("Папка не найдена", fileError.Message);
        return Task.CompletedTask;
    }

    private static async Task<List<string[]>> ReadInvocationsAsync(string logPath)
    {
        if (!File.Exists(logPath))
        {
            return [];
        }

        var lines = await File.ReadAllLinesAsync(logPath, Encoding.UTF8);
        return lines
            .Where(line => line.Length > 0)
            .Select(line => JsonSerializer.Deserialize<string[]>(line)
                ?? throw new InvalidOperationException("Пустая запись в журнале заглушки."))
            .ToList();
    }
}

internal sealed class FakeFixture
{
    private string _filePrefix = "file";

    private FakeFixture(string targetsFile, IReadOnlyList<TaildropTarget> targets, TransferQueue sender)
    {
        TargetsFile = targetsFile;
        Targets = targets;
        Sender = sender;
    }

    public string TargetsFile { get; }
    public IReadOnlyList<TaildropTarget> Targets { get; }
    public TaildropTarget Target => Targets[0];
    public TransferQueue Sender { get; }

    public static async Task<FakeFixture> CreateAsync(TempDirectory temp, string? targetsText = null)
    {
        var targetsFile = Path.Combine(temp.DirectoryPath, "targets.txt");
        await File.WriteAllTextAsync(
            targetsFile,
            targetsText ?? "100.64.0.100\tТестовый ПК\n",
            Encoding.UTF8);

        var client = new TailscaleClient(TestEnvironment.FakeTailscalePath());
        var previousTargets = Environment.GetEnvironmentVariable("TAILSEND_FAKE_TARGETS_FILE");
        IReadOnlyList<TaildropTarget> targets;
        try
        {
            Environment.SetEnvironmentVariable("TAILSEND_FAKE_TARGETS_FILE", targetsFile);
            targets = await client.GetTargetsAsync();
        }
        finally
        {
            Environment.SetEnvironmentVariable("TAILSEND_FAKE_TARGETS_FILE", previousTargets);
        }

        var fixture = new FakeFixture(targetsFile, targets, new TransferQueue(client))
        {
            _filePrefix = Guid.NewGuid().ToString("N")
        };
        return fixture;
    }

    public async Task<string> CreateFileAsync(string logicalName, string content)
    {
        // Уникальный GUID в имени исключает случайное совпадение с подстрокой
        // ошибки из другого теста, даже если тесты когда-нибудь будут параллельны.
        var path = Path.Combine(Path.GetDirectoryName(TargetsFile)!, $"{_filePrefix}-{logicalName}");
        await File.WriteAllTextAsync(path, content, Encoding.UTF8);
        return path;
    }
}

internal sealed class TempDirectory : IDisposable
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "TailSendTests");

    public TempDirectory()
    {
        DirectoryPath = System.IO.Path.Combine(Root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(DirectoryPath);
    }

    public string DirectoryPath { get; }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(DirectoryPath)
                && DirectoryPath.StartsWith(Root, StringComparison.OrdinalIgnoreCase))
            {
                Directory.Delete(DirectoryPath, recursive: true);
            }
        }
        catch (IOException)
        {
            // Временный каталог не является результатом теста; не маскируем итог.
        }
        catch (UnauthorizedAccessException)
        {
            // То же самое: не маскируем итог теста ошибкой очистки.
        }
    }
}

internal static class TestEnvironment
{
    public static string FakeTailscalePath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        DirectoryInfo? root = null;
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "TailSend.sln")))
            {
                root = directory;
                break;
            }

            directory = directory.Parent;
        }

        if (root is null)
        {
            throw new InvalidOperationException("Не найден корень репозитория TailSend (TailSend.sln).");
        }

        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent?.Name ?? "Debug";
        var fakePath = Path.Combine(
            root.FullName,
            "src",
            "TailSend.FakeTailscale",
            "bin",
            configuration,
            "net10.0",
            "TailSend.FakeTailscale.exe");
        if (!File.Exists(fakePath))
        {
            throw new FileNotFoundException("Не найдена собранная заглушка Tailscale.", fakePath);
        }

        return fakePath;
    }

    public static async Task WithVariablesAsync(
        IReadOnlyDictionary<string, string?> values,
        Func<Task> action)
    {
        var previous = values.Keys.ToDictionary(key => key, Environment.GetEnvironmentVariable);
        try
        {
            foreach (var pair in values)
            {
                Environment.SetEnvironmentVariable(pair.Key, pair.Value);
            }

            await action();
        }
        finally
        {
            foreach (var pair in previous)
            {
                Environment.SetEnvironmentVariable(pair.Key, pair.Value);
            }
        }
    }
}

internal sealed class InlineProgress<T>(Action<T> handler) : IProgress<T>
{
    public void Report(T value) => handler(value);
}

internal static class Check
{
    public static void True(bool condition, string? message = null)
    {
        if (!condition)
        {
            throw new Exception("Проверка не пройдена: " + (message ?? "условие ложно"));
        }
    }

    public static void Equal<T>(T expected, T actual, string? message = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new Exception(
                $"Проверка не пройдена: {message ?? "значения не равны"}. Ожидалось «{expected}», получено «{actual}».");
        }
    }

    public static void Contains(string expectedSubstring, string? actual, string? message = null)
    {
        if (actual is null || !actual.Contains(expectedSubstring, StringComparison.Ordinal))
        {
            throw new Exception(
                $"Проверка не пройдена: {message ?? "подстрока не найдена"}. "
                + $"Ожидалось вхождение «{expectedSubstring}», получено «{actual}».");
        }
    }

    public static async Task<TException> ThrowsAsync<TException>(Func<Task> action)
        where TException : Exception
    {
        try
        {
            await action();
        }
        catch (TException ex)
        {
            return ex;
        }

        throw new Exception($"Ожидалось исключение {typeof(TException).Name}, но оно не было вызвано.");
    }

    public static TException Throws<TException>(Action action)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException ex)
        {
            return ex;
        }

        throw new Exception($"Ожидалось исключение {typeof(TException).Name}, но оно не было вызвано.");
    }
}
