namespace TailSend.Core;

public enum BatchEventKind
{
    Started,
    Succeeded,
    Failed,
    Stopped
}

public sealed record BatchProgress(
    int Index,
    int Total,
    string FilePath,
    BatchEventKind Kind,
    string? Message = null);

public sealed record FileSendOutcome(string FilePath, bool Succeeded, string? Error);

public sealed record BatchSendResult(IReadOnlyList<FileSendOutcome> Outcomes, bool WasStopped);

/// <summary>
/// Отправляет файлы по одному. Запрошенная остановка вступает в силу только
/// после завершения текущего файла, чтобы не обрывать его передачу.
/// </summary>
public sealed class BatchSender
{
    private readonly TailscaleClient _client;

    public BatchSender(TailscaleClient client)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public async Task<BatchSendResult> SendAsync(
        IReadOnlyList<string> filePaths,
        TaildropTarget target,
        IProgress<BatchProgress>? progress = null,
        CancellationToken stopAfterCurrent = default)
    {
        ArgumentNullException.ThrowIfNull(filePaths);
        ArgumentNullException.ThrowIfNull(target);

        var outcomes = new List<FileSendOutcome>(filePaths.Count);
        var stopped = false;
        var total = filePaths.Count;

        for (var index = 0; index < total; index++)
        {
            if (stopAfterCurrent.IsCancellationRequested)
            {
                stopped = true;
                break;
            }

            var filePath = filePaths[index];
            progress?.Report(new BatchProgress(index, total, filePath, BatchEventKind.Started));

            FileSendResult result;
            try
            {
                result = await _client.SendFileAsync(filePath, target);
            }
            catch (Exception ex)
            {
                result = new FileSendResult(false, "Непредвиденная ошибка: " + ex.Message);
            }

            var outcome = new FileSendOutcome(filePath, result.Succeeded, result.Error);
            outcomes.Add(outcome);
            progress?.Report(new BatchProgress(
                index,
                total,
                filePath,
                result.Succeeded ? BatchEventKind.Succeeded : BatchEventKind.Failed,
                result.Error));
        }

        if (stopped)
        {
            progress?.Report(new BatchProgress(
                outcomes.Count,
                total,
                string.Empty,
                BatchEventKind.Stopped,
                "Отправка остановлена после текущего файла."));
        }

        return new BatchSendResult(outcomes, stopped);
    }
}
