using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace TailSend.Core;

public sealed class UpdateException : Exception
{
    public UpdateException(string message)
        : base(message)
    {
    }

    public UpdateException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public static class UpdateVersion
{
    public static Version Current
    {
        get
        {
            var version = typeof(UpdateVersion).Assembly.GetName().Version ?? new Version(1, 0, 0);
            return Normalize(version);
        }
    }

    public static Version Normalize(Version version) =>
        new(version.Major, version.Minor, Math.Max(version.Build, 0));

    public static string ToText(Version version) =>
        $"{version.Major}.{version.Minor}.{Math.Max(version.Build, 0)}";

    public static bool TryParseTag(string? tag, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(tag))
        {
            return false;
        }

        var value = tag.Trim();
        if (value.StartsWith('v') || value.StartsWith('V'))
        {
            value = value[1..];
        }

        var suffixIndex = value.IndexOfAny(['-', '+', ' ']);
        if (suffixIndex >= 0)
        {
            value = value[..suffixIndex];
        }

        var parts = value.Split('.');
        if (parts.Length is < 2 or > 3)
        {
            return false;
        }

        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minor))
        {
            return false;
        }

        var build = 0;
        if (parts.Length == 3
            && !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out build))
        {
            return false;
        }

        version = new Version(major, minor, build);
        return true;
    }

    public static bool IsNewer(Version candidate, Version current) =>
        Normalize(candidate).CompareTo(Normalize(current)) > 0;

    public static bool TryGetFileVersion(string filePath, out Version version)
    {
        version = new Version(0, 0, 0);
        try
        {
            var info = FileVersionInfo.GetVersionInfo(filePath);
            if (!Version.TryParse(info.FileVersion, out var parsed))
            {
                return false;
            }

            version = Normalize(parsed);
            return true;
        }
        catch (Exception ex) when (ex is IOException
            or UnauthorizedAccessException
            or ArgumentException)
        {
            return false;
        }
    }
}

public static class UpdatePolicy
{
    public static string BuildInstallerTasks(bool desktopIcon, bool contextMenu)
    {
        var tasks = new List<string>();
        if (desktopIcon)
        {
            tasks.Add("desktopicon");
        }

        if (contextMenu)
        {
            tasks.Add("contextmenu");
        }

        return string.Join(",", tasks);
    }
}

public sealed record ReleaseAsset(string Name, string DownloadUrl, long Size);

public sealed record ReleaseInfo(
    string TagName,
    Version Version,
    string ReleaseName,
    string ReleaseUrl,
    string Body,
    IReadOnlyList<ReleaseAsset> Assets);

public sealed record UpdateCheckResult(
    Version CurrentVersion,
    ReleaseInfo? Latest,
    bool IsUpdateAvailable);

public enum UpdatePackageMode
{
    Portable,
    Installer
}

public sealed record PreparedUpdate(
    ReleaseInfo Release,
    UpdatePackageMode Mode,
    string AssetName,
    string AssetPath,
    string? StagingDirectory,
    string Sha256,
    string UpdateDirectory);

public sealed record UpdateProgress(string Stage, long BytesReceived, long TotalBytes);

public sealed class UpdateService
{
    public const string RepositoryUrl = "https://github.com/user1310m/TailSend";
    public const string ReleasesUrl = RepositoryUrl + "/releases/latest";
    private const string DefaultApiBase = "https://api.github.com/repos/user1310m/TailSend";
    private static readonly HttpClient SharedHttpClient = CreateHttpClient();

    private readonly HttpClient _httpClient;
    private readonly string _apiBase;
    private readonly Version _currentVersion;

    public UpdateService(
        HttpClient? httpClient = null,
        string? apiBase = null,
        Version? currentVersion = null)
    {
        _httpClient = httpClient ?? SharedHttpClient;
        _apiBase = (apiBase ?? DefaultApiBase).TrimEnd('/');
        _currentVersion = UpdateVersion.Normalize(currentVersion ?? UpdateVersion.Current);
    }

    public Version CurrentVersion => _currentVersion;

    public string CurrentVersionText => UpdateVersion.ToText(_currentVersion);

    public static string CurrentArchitectureName() =>
        RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "arm64",
            _ => throw new UpdateException(
                "Автообновление поддерживается только для Windows x64 и ARM64.")
        };

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken cancellationToken = default)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(20));
        var token = timeoutCts.Token;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{_apiBase}/releases/latest");
            AddGitHubHeaders(request);
            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                token);

            if (!response.IsSuccessStatusCode)
            {
                var detail = await TryReadApiMessageAsync(response, token);
                if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                {
                    throw new UpdateException(
                        "GitHub временно ограничил частоту запросов. Попробуйте позже или откройте "
                        + "страницу релиза на GitHub вручную." + detail);
                }

                throw new UpdateException(
                    $"GitHub вернул ошибку {(int)response.StatusCode}." + detail);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(token);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token);
            var root = document.RootElement;

            var tagName = GetString(root, "tag_name");
            if (!UpdateVersion.TryParseTag(tagName, out var latestVersion))
            {
                throw new UpdateException(
                    "Не удалось определить версию последнего релиза на GitHub.");
            }

            var releaseName = GetString(root, "name");
            if (string.IsNullOrWhiteSpace(releaseName))
            {
                releaseName = tagName;
            }

            var releaseUrl = GetString(root, "html_url");
            if (string.IsNullOrWhiteSpace(releaseUrl))
            {
                releaseUrl = ReleasesUrl;
            }

            var assets = new List<ReleaseAsset>();
            if (root.TryGetProperty("assets", out var assetsElement)
                && assetsElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var assetElement in assetsElement.EnumerateArray())
                {
                    if (assetElement.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var name = GetString(assetElement, "name");
                    var downloadUrl = GetString(assetElement, "browser_download_url");
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(downloadUrl))
                    {
                        continue;
                    }

                    long size = 0;
                    if (assetElement.TryGetProperty("size", out var sizeElement)
                        && sizeElement.ValueKind == JsonValueKind.Number)
                    {
                        sizeElement.TryGetInt64(out size);
                    }

                    assets.Add(new ReleaseAsset(name, downloadUrl, size));
                }
            }

            var latest = new ReleaseInfo(
                tagName,
                UpdateVersion.Normalize(latestVersion),
                releaseName,
                releaseUrl,
                GetString(root, "body"),
                assets);
            return new UpdateCheckResult(
                _currentVersion,
                latest,
                UpdateVersion.IsNewer(latest.Version, _currentVersion));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw new UpdateException("Превышено время ожидания ответа GitHub.");
        }
        catch (HttpRequestException ex)
        {
            throw new UpdateException("Не удалось подключиться к GitHub: " + ex.Message, ex);
        }
        catch (JsonException ex)
        {
            throw new UpdateException("GitHub вернул неожиданный ответ.", ex);
        }
    }

    public static ReleaseAsset? FindInstallerAsset(ReleaseInfo release, string architecture) =>
        release.Assets.FirstOrDefault(asset =>
            asset.Name.StartsWith("TailSend-Setup-", StringComparison.OrdinalIgnoreCase)
            && asset.Name.EndsWith($"-{architecture}.exe", StringComparison.OrdinalIgnoreCase));

    public static ReleaseAsset? FindPortableAsset(ReleaseInfo release, string architecture) =>
        release.Assets.FirstOrDefault(asset =>
            asset.Name.StartsWith("TailSend-", StringComparison.OrdinalIgnoreCase)
            && !asset.Name.StartsWith("TailSend-Setup-", StringComparison.OrdinalIgnoreCase)
            && asset.Name.EndsWith($"-win-{architecture}.zip", StringComparison.OrdinalIgnoreCase));

    public static ReleaseAsset? FindChecksumsAsset(ReleaseInfo release) =>
        release.Assets.FirstOrDefault(asset =>
            string.Equals(asset.Name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase));

    public static string? FindExpectedSha256(string checksumsText, string fileName)
    {
        foreach (var rawLine in checksumsText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = rawLine.Trim().Split([' ', '\t'], 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2)
            {
                continue;
            }

            var hash = parts[0].Trim().ToLowerInvariant();
            var name = parts[1].Trim().TrimStart('*');
            if (hash.Length == 64
                && string.Equals(name, fileName, StringComparison.OrdinalIgnoreCase))
            {
                return hash;
            }
        }

        return null;
    }

    public static async Task<string> ComputeSha256Async(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            128 * 1024,
            useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public async Task<PreparedUpdate> PrepareUpdateAsync(
        ReleaseInfo release,
        bool installedLayout,
        string architecture,
        IProgress<UpdateProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(release);
        var mode = installedLayout ? UpdatePackageMode.Installer : UpdatePackageMode.Portable;
        var asset = installedLayout
            ? FindInstallerAsset(release, architecture)
            : FindPortableAsset(release, architecture);
        if (asset is null)
        {
            throw new UpdateException(
                $"В релизе {release.TagName} не найден "
                + (installedLayout ? "установщик" : "портативный архив")
                + $" для архитектуры {architecture}.");
        }

        var checksumsAsset = FindChecksumsAsset(release)
            ?? throw new UpdateException(
                "В релизе отсутствует SHA256SUMS.txt — обновление отменено.");
        var updateDirectory = Path.Combine(
            Path.GetTempPath(),
            "TailSend",
            "update",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(updateDirectory);

        try
        {
            var assetPath = Path.Combine(updateDirectory, asset.Name);
            using (var downloadCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                downloadCts.CancelAfter(TimeSpan.FromMinutes(15));
                await DownloadAssetAsync(asset, assetPath, progress, downloadCts.Token);
            }

            progress?.Report(new UpdateProgress("checksum", 0, 0));
            string checksumsText;
            using (var checksumsCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                checksumsCts.CancelAfter(TimeSpan.FromSeconds(30));
                using var request = new HttpRequestMessage(HttpMethod.Get, checksumsAsset.DownloadUrl);
                AddGitHubHeaders(request);
                using var response = await _httpClient.SendAsync(request, checksumsCts.Token);
                if (!response.IsSuccessStatusCode)
                {
                    throw new UpdateException(
                        $"Не удалось скачать SHA256SUMS.txt: GitHub вернул {(int)response.StatusCode}.");
                }

                checksumsText = await response.Content.ReadAsStringAsync(checksumsCts.Token);
            }

            var expectedHash = FindExpectedSha256(checksumsText, asset.Name)
                ?? throw new UpdateException(
                    $"В SHA256SUMS.txt нет контрольной суммы для {asset.Name}. Обновление отменено.");
            var actualHash = await ComputeSha256Async(assetPath, cancellationToken);
            if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new UpdateException(
                    "Контрольная сумма загруженного файла не совпала с SHA256SUMS.txt. "
                    + "Обновление отменено.");
            }

            string? stagingDirectory = null;
            if (mode == UpdatePackageMode.Portable)
            {
                progress?.Report(new UpdateProgress("extract", 0, 0));
                stagingDirectory = Path.Combine(updateDirectory, "package");
                Directory.CreateDirectory(stagingDirectory);
                ZipFile.ExtractToDirectory(assetPath, stagingDirectory, overwriteFiles: true);
                if (!File.Exists(Path.Combine(stagingDirectory, "TailSend.exe")))
                {
                    throw new UpdateException(
                        "В загруженном архиве нет TailSend.exe. Обновление отменено.");
                }
            }

            progress?.Report(new UpdateProgress("done", 0, 0));
            return new PreparedUpdate(
                release,
                mode,
                asset.Name,
                assetPath,
                stagingDirectory,
                expectedHash,
                updateDirectory);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            TryDeleteDirectory(updateDirectory);
            throw;
        }
        catch (OperationCanceledException)
        {
            TryDeleteDirectory(updateDirectory);
            throw new UpdateException("Превышено время ожидания загрузки обновления.");
        }
        catch (UpdateException)
        {
            TryDeleteDirectory(updateDirectory);
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException
            or IOException
            or InvalidDataException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
            TryDeleteDirectory(updateDirectory);
            throw new UpdateException("Не удалось подготовить обновление: " + ex.Message, ex);
        }
    }

    private async Task DownloadAssetAsync(
        ReleaseAsset asset,
        string destinationPath,
        IProgress<UpdateProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, asset.DownloadUrl);
        request.Headers.UserAgent.ParseAdd($"TailSend/{UpdateVersion.ToText(_currentVersion)}");
        using var response = await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new UpdateException(
                $"Не удалось скачать {asset.Name}: GitHub вернул {(int)response.StatusCode}.");
        }

        var totalBytes = response.Content.Headers.ContentLength ?? asset.Size;
        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var output = new FileStream(
            destinationPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            128 * 1024,
            useAsync: true);
        var buffer = new byte[128 * 1024];
        long received = 0;
        progress?.Report(new UpdateProgress("download", 0, totalBytes));
        while (true)
        {
            var read = await input.ReadAsync(buffer.AsMemory(), cancellationToken);
            if (read == 0)
            {
                break;
            }

            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            received += read;
            progress?.Report(new UpdateProgress("download", received, totalBytes));
        }

        await output.FlushAsync(cancellationToken);
        if (asset.Size > 0 && received != asset.Size)
        {
            throw new UpdateException(
                $"Размер загруженного файла не совпадает с ожидаемым ({received} вместо {asset.Size} байт).");
        }
    }

    private void AddGitHubHeaders(HttpRequestMessage request)
    {
        request.Headers.UserAgent.ParseAdd($"TailSend/{UpdateVersion.ToText(_currentVersion)}");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }

    private static async Task<string> TryReadApiMessageAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(text))
            {
                return string.Empty;
            }

            using var document = JsonDocument.Parse(text);
            var message = GetString(document.RootElement, "message");
            if (string.IsNullOrWhiteSpace(message))
            {
                return string.Empty;
            }

            message = message.ReplaceLineEndings(" ").Trim();
            if (message.Length > 240)
            {
                message = message[..240] + "…";
            }

            return " " + message;
        }
        catch (Exception ex) when (ex is JsonException or HttpRequestException or IOException)
        {
            return string.Empty;
        }
    }

    private static string GetString(JsonElement element, string propertyName)
    {
        if (element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(propertyName, out var value)
            && value.ValueKind == JsonValueKind.String)
        {
            return value.GetString() ?? string.Empty;
        }

        return string.Empty;
    }

    private static HttpClient CreateHttpClient() =>
        new() { Timeout = Timeout.InfiniteTimeSpan };

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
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
