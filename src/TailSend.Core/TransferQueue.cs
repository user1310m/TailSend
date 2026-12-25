namespace TailSend.Core;

public enum TransferEventKind
{
    Started,
    Succeeded,
    Failed,
    Stopped
}

public sealed record TransferItem(string FilePath, TaildropTarget Target);

public sealed record TransferProgress(
    int Index,
    int Total,
    string FilePath,
    TaildropTarget? Target,
    TransferEventKind Kind,
    string? Message = null);

public sealed record TransferOutcome(TransferItem Item, bool Succeeded, string? Error);

public sealed record TransferResult(IReadOnlyList<TransferOutcome> Outcomes, bool WasStopped);

public static class TransferPlanner
{
    /// <summary>
    /// Строит очередь «устройство → файлы»: сначала все файлы для первого
    /// устройства, затем для второго и так далее.
    /// </summary>
    public static IReadOnlyList<TransferItem> CreateItems(
        IReadOnlyList<string> filePaths,
        IReadOnlyList<TaildropTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(filePaths);
        ArgumentNullException.ThrowIfNull(targets);

        var items = new List<TransferItem>(filePaths.Count * targets.Count);
        foreach (var target in targets)
        {
            foreach (var filePath in filePaths)
            {
                items.Add(new TransferItem(filePath, target));
            }
        }

        return items;
    }
}

/// <summary>
/// Отправляет очередь по одной паре «файл × устройство». Остановка вступает
/// в силу после завершения текущей пары, чтобы не обрывать передачу файла.
/// </summary>
public sealed class TransferQueue
{
    private readonly TailscaleClient _client;

    public TransferQueue(TailscaleClient client)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public async Task<TransferResult> SendAsync(
        IReadOnlyList<TransferItem> items,
        IProgress<TransferProgress>? progress = null,
        CancellationToken stopAfterCurrent = default)
    {
        ArgumentNullException.ThrowIfNull(items);

        var outcomes = new List<TransferOutcome>(items.Count);
        var stopped = false;
        var total = items.Count;

        for (var index = 0; index < total; index++)
        {
            if (stopAfterCurrent.IsCancellationRequested)
            {
                stopped = true;
                break;
            }

            var item = items[index];
            progress?.Report(new TransferProgress(
                index, total, item.FilePath, item.Target, TransferEventKind.Started));

            FileSendResult result;
            try
            {
                result = await _client.SendFileAsync(item.FilePath, item.Target);
            }
            catch (Exception ex)
            {
                result = new FileSendResult(false, "Непредвиденная ошибка: " + ex.Message);
            }

            outcomes.Add(new TransferOutcome(item, result.Succeeded, result.Error));
            progress?.Report(new TransferProgress(
                index,
                total,
                item.FilePath,
                item.Target,
                result.Succeeded ? TransferEventKind.Succeeded : TransferEventKind.Failed,
                result.Error));
        }

        if (stopped)
        {
            progress?.Report(new TransferProgress(
                outcomes.Count,
                total,
                string.Empty,
                null,
                TransferEventKind.Stopped,
                "Отправка остановлена после текущей."));
        }

        return new TransferResult(outcomes, stopped);
    }
}
