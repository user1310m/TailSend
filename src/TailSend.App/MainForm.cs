using System.Windows.Forms;
using TailSend.Core;

namespace TailSend.App;

public sealed partial class MainForm : Form
{
    private readonly SettingsStore _settingsStore;
    private readonly AppSettings _settings;
    private readonly List<string> _files = [];

    private string? _cliPath;
    private TailscaleClient? _client;
    private BatchSender? _batchSender;
    private bool _loadingTargets;
    private bool _sending;
    private CancellationTokenSource? _sendStopCts;

    public MainForm()
    {
        _settingsStore = SettingsStore.CreateDefault();
        _settings = _settingsStore.Load();

        InitializeComponent();
        ConfigureClientFromSettings();

        _refreshButton.Click += RefreshButton_Click;
        _settingsButton.Click += SettingsButton_Click;
        _targetCombo.SelectedIndexChanged += (_, _) => UpdateControls();
        _addButton.Click += AddButton_Click;
        _removeButton.Click += RemoveButton_Click;
        _clearButton.Click += ClearButton_Click;
        _filesList.SelectedIndexChanged += (_, _) => UpdateControls();
        _filesList.Resize += (_, _) => AdjustFileColumns();
        _sendButton.Click += SendButton_Click;
        _stopButton.Click += StopButton_Click;

        UpdateControls();
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        AdjustFileColumns();
        AppendLog("TailSend запущен.");
        await RefreshTargetsAsync();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_sending)
        {
            e.Cancel = true;
            _statusLabel.Text = "Идёт отправка. Нажмите «Остановить после текущего» и дождитесь завершения.";
            AppendLog("Закрытие отложено: сначала дождитесь завершения текущего файла.");
            return;
        }

        base.OnFormClosing(e);
    }

    private void ConfigureClientFromSettings()
    {
        var path = TailscaleLocator.IsUsableFile(_settings.TailscalePath)
            ? _settings.TailscalePath!
            : TailscaleLocator.FindExecutable();

        if (path is null)
        {
            _cliPath = null;
            _client = null;
            _batchSender = null;
        }
        else
        {
            UseCliPath(path);
        }
    }

    private void UseCliPath(string path)
    {
        _cliPath = path;
        _client = new TailscaleClient(path);
        _batchSender = new BatchSender(_client);
    }

    private async Task RefreshTargetsAsync()
    {
        if (_sending || _loadingTargets)
        {
            return;
        }

        if (_client is null)
        {
            _targetCombo.Items.Clear();
            _targetStatusLabel.Text =
                "tailscale.exe не найден. Укажите путь к нему кнопкой «Расположение CLI…».";
            AppendLog(
                "tailscale.exe не найден автоматически. Установите Tailscale для Windows или укажите "
                + "расположение tailscale.exe вручную.");
            UpdateControls();
            return;
        }

        _loadingTargets = true;
        _targetStatusLabel.Text = "Получаю список устройств…";
        UpdateControls();

        try
        {
            var targets = await _client.GetTargetsAsync();
            if (IsDisposed)
            {
                return;
            }

            var previouslySelected = _targetCombo.SelectedItem as TaildropTarget;
            _targetCombo.BeginUpdate();
            try
            {
                _targetCombo.Items.Clear();
                foreach (var target in targets)
                {
                    _targetCombo.Items.Add(target);
                }

                if (previouslySelected is not null)
                {
                    var sameTarget = targets.FirstOrDefault(target =>
                        string.Equals(target.Address, previouslySelected.Address, StringComparison.OrdinalIgnoreCase));
                    if (sameTarget is not null)
                    {
                        _targetCombo.SelectedItem = sameTarget;
                    }
                }

                if (_targetCombo.SelectedIndex < 0 && _targetCombo.Items.Count > 0)
                {
                    _targetCombo.SelectedIndex = 0;
                }
            }
            finally
            {
                _targetCombo.EndUpdate();
            }

            var unavailable = targets.Count(target => target.Availability != TaildropAvailability.Online);
            if (targets.Count == 0)
            {
                _targetStatusLabel.Text =
                    "Доступных для Taildrop устройств нет. Проверьте Tailscale и включён ли Taildrop на получателе.";
                AppendLog("Устройства для получения файлов не найдены.");
            }
            else
            {
                _targetStatusLabel.Text = unavailable == 0
                    ? $"Доступно устройств: {targets.Count}."
                    : $"Доступно устройств: {targets.Count}. Офлайн или статус неизвестен: {unavailable}.";
                AppendLog($"Получен список устройств: {targets.Count}.");
            }
        }
        catch (TailscaleException ex)
        {
            if (IsDisposed)
            {
                return;
            }

            _targetCombo.Items.Clear();
            _targetStatusLabel.Text = "Не удалось получить список устройств — подробности в журнале.";
            AppendLog("Ошибка получения списка устройств: " + ex.Message);
        }
        catch (Exception ex)
        {
            if (IsDisposed)
            {
                return;
            }

            _targetCombo.Items.Clear();
            _targetStatusLabel.Text = "Непредвиденная ошибка при получении списка устройств.";
            AppendLog("Непредвиденная ошибка при получении списка устройств: " + ex.Message);
        }
        finally
        {
            _loadingTargets = false;
            if (!IsDisposed)
            {
                UpdateControls();
            }
        }
    }

    private async void RefreshButton_Click(object? sender, EventArgs e)
    {
        await RefreshTargetsAsync();
    }

    private async void SettingsButton_Click(object? sender, EventArgs e)
    {
        if (_sending || _loadingTargets)
        {
            return;
        }

        using var dialog = new OpenFileDialog
        {
            Title = "Укажите tailscale.exe",
            Filter = "tailscale.exe|tailscale.exe|Исполняемые файлы (*.exe)|*.exe",
            CheckFileExists = true,
            Multiselect = false,
            RestoreDirectory = true,
            FileName = _cliPath is null ? "tailscale.exe" : Path.GetFileName(_cliPath)
        };
        if (_cliPath is not null)
        {
            dialog.InitialDirectory = Path.GetDirectoryName(_cliPath) ?? string.Empty;
        }

        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        var selectedPath = dialog.FileName;
        if (!File.Exists(selectedPath))
        {
            MessageBox.Show(this, "Выбранный файл не существует.", "TailSend",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        string? saveError = null;
        try
        {
            _settings.TailscalePath = selectedPath;
            _settingsStore.Save(_settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            saveError = ex.Message;
        }

        UseCliPath(selectedPath);
        AppendLog("Указан путь к tailscale.exe: " + selectedPath);
        await RefreshTargetsAsync();

        if (saveError is not null && !IsDisposed)
        {
            AppendLog("Не удалось сохранить путь к tailscale.exe в настройках: " + saveError);
            MessageBox.Show(
                this,
                "Путь применён до перезапуска, но сохранить настройку не удалось:\n\n" + saveError,
                "TailSend",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private void AddButton_Click(object? sender, EventArgs e)
    {
        if (_sending || _loadingTargets)
        {
            return;
        }

        using var dialog = new OpenFileDialog
        {
            Title = "Выберите файлы для отправки",
            Filter = "Все файлы (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = true,
            RestoreDirectory = true
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        var added = 0;
        var duplicates = 0;
        var unavailable = 0;

        _filesList.BeginUpdate();
        try
        {
            foreach (var selectedPath in dialog.FileNames)
            {
                string fullPath;
                try
                {
                    fullPath = Path.GetFullPath(selectedPath);
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    unavailable++;
                    AppendLog($"Не удалось добавить файл «{selectedPath}»: {ex.Message}");
                    continue;
                }

                if (!File.Exists(fullPath))
                {
                    unavailable++;
                    continue;
                }

                if (_files.Contains(fullPath, StringComparer.OrdinalIgnoreCase))
                {
                    duplicates++;
                    continue;
                }

                _files.Add(fullPath);
                AddListItem(fullPath);
                added++;
            }
        }
        finally
        {
            _filesList.EndUpdate();
        }

        if (added > 0)
        {
            AppendLog($"Добавлено файлов: {added}.");
        }

        if (duplicates > 0)
        {
            AppendLog($"Пропущено уже добавленных файлов: {duplicates}.");
        }

        if (unavailable > 0)
        {
            AppendLog($"Недоступных файлов: {unavailable}.");
        }

        UpdateControls();
    }

    private void AddListItem(string fullPath)
    {
        string sizeText;
        string folder;
        try
        {
            sizeText = FormatFileSize(new FileInfo(fullPath).Length);
            folder = Path.GetDirectoryName(fullPath) ?? string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            sizeText = "—";
            folder = Path.GetDirectoryName(fullPath) ?? string.Empty;
        }

        var item = new ListViewItem(Path.GetFileName(fullPath))
        {
            Tag = fullPath,
            ToolTipText = fullPath
        };
        item.SubItems.Add(sizeText);
        item.SubItems.Add(folder);
        _filesList.Items.Add(item);
    }

    private void RemoveButton_Click(object? sender, EventArgs e)
    {
        if (_sending || _loadingTargets)
        {
            return;
        }

        var selectedIndices = _filesList.SelectedIndices
            .Cast<int>()
            .OrderByDescending(index => index)
            .ToList();
        if (selectedIndices.Count == 0)
        {
            return;
        }

        _filesList.BeginUpdate();
        try
        {
            foreach (var index in selectedIndices)
            {
                if (index >= 0 && index < _files.Count)
                {
                    _files.RemoveAt(index);
                    _filesList.Items.RemoveAt(index);
                }
            }
        }
        finally
        {
            _filesList.EndUpdate();
        }

        AppendLog($"Удалено из списка файлов: {selectedIndices.Count}.");
        UpdateControls();
    }

    private void ClearButton_Click(object? sender, EventArgs e)
    {
        if (_sending || _loadingTargets || _files.Count == 0)
        {
            return;
        }

        var count = _files.Count;
        _files.Clear();
        _filesList.Items.Clear();
        AppendLog($"Список файлов очищен. Удалено из списка: {count}.");
        UpdateControls();
    }

    private async void SendButton_Click(object? sender, EventArgs e)
    {
        if (_sending || _loadingTargets)
        {
            return;
        }

        if (_targetCombo.SelectedItem is not TaildropTarget target)
        {
            MessageBox.Show(this, "Сначала выберите устройство из списка.", "TailSend",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (_files.Count == 0)
        {
            MessageBox.Show(this, "Добавьте хотя бы один файл.", "TailSend",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (_batchSender is null)
        {
            MessageBox.Show(this, "tailscale.exe не найден. Укажите путь к нему в настройках программы.",
                "TailSend", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (target.Availability == TaildropAvailability.Offline)
        {
            var answer = MessageBox.Show(
                this,
                $"Устройство «{target.Name}» помечено как офлайн.\n\n"
                + "Taildrop всё равно попробует отправить файлы, но передача может не состояться. Продолжить?",
                "Устройство офлайн",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes)
            {
                return;
            }
        }

        var files = _files.ToArray();
        using var stopCts = new CancellationTokenSource();
        _sendStopCts = stopCts;
        _sending = true;
        _progressBar.Maximum = files.Length;
        _progressBar.Value = 0;
        AppendLog(
            $"Начинаю отправку файлов: {files.Length}. Устройство: «{target.Name}» ({target.Address}).");
        UpdateControls();

        BatchSendResult? result = null;
        Exception? failure = null;
        try
        {
            var progress = new InlineProgress<BatchProgress>(HandleBatchProgress);
            result = await _batchSender.SendAsync(files, target, progress, stopCts.Token);
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            _sending = false;
            _sendStopCts = null;
            if (!IsDisposed)
            {
                UpdateControls();
            }
        }

        if (IsDisposed)
        {
            return;
        }

        if (failure is not null)
        {
            _statusLabel.Text = "Операция завершилась непредвиденной ошибкой — подробности в журнале.";
            AppendLog("Непредвиденная ошибка отправки: " + failure.Message);
            return;
        }

        if (result is null)
        {
            return;
        }

        var succeeded = result.Outcomes.Count(outcome => outcome.Succeeded);
        var failed = result.Outcomes.Count(outcome => !outcome.Succeeded);
        var notSent = files.Length - result.Outcomes.Count;

        if (result.WasStopped)
        {
            _statusLabel.Text =
                $"Остановлено: передано в Taildrop — {succeeded}, ошибок — {failed}, не отправлено — {notSent}.";
            AppendLog(
                $"Отправка остановлена после текущего файла. Успешно: {succeeded}, ошибок: {failed}, "
                + $"не отправлено: {notSent}.");
        }
        else if (failed == 0)
        {
            _statusLabel.Text = $"Готово: файлов передано в Taildrop — {succeeded}.";
            AppendLog($"Готово. Успешно: {succeeded}, ошибок: 0.");
        }
        else
        {
            _statusLabel.Text = $"Завершено: передано в Taildrop — {succeeded}, ошибок — {failed}.";
            AppendLog($"Готово. Успешно: {succeeded}, ошибок: {failed}.");
        }
    }

    private void HandleBatchProgress(BatchProgress progress)
    {
        if (IsDisposed)
        {
            return;
        }

        var fileName = Path.GetFileName(progress.FilePath);
        if (string.IsNullOrEmpty(fileName))
        {
            fileName = progress.FilePath;
        }

        switch (progress.Kind)
        {
            case BatchEventKind.Started:
                _statusLabel.Text = $"Отправка {progress.Index + 1} из {progress.Total}: {fileName}";
                AppendLog($"[{progress.Index + 1}/{progress.Total}] Отправляю «{fileName}»…");
                break;

            case BatchEventKind.Succeeded:
                SetProgressValue(progress.Index + 1);
                _statusLabel.Text = $"Передано в Taildrop: {progress.Index + 1} из {progress.Total}.";
                AppendLog($"[{progress.Index + 1}/{progress.Total}] «{fileName}» — отправлено.");
                break;

            case BatchEventKind.Failed:
                SetProgressValue(progress.Index + 1);
                _statusLabel.Text = $"Ошибка при отправке «{fileName}». Продолжаю…";
                AppendLog($"[{progress.Index + 1}/{progress.Total}] «{fileName}» — ошибка: {progress.Message}");
                break;

            case BatchEventKind.Stopped:
                AppendLog("Отправка остановлена после текущего файла.");
                break;
        }
    }

    private void SetProgressValue(int value)
    {
        _progressBar.Value = Math.Clamp(value, _progressBar.Minimum, _progressBar.Maximum);
    }

    private void StopButton_Click(object? sender, EventArgs e)
    {
        if (!_sending || _sendStopCts is null || _sendStopCts.IsCancellationRequested)
        {
            return;
        }

        _sendStopCts.Cancel();
        _statusLabel.Text = "Останавливаю после завершения текущего файла…";
        AppendLog("Запрошена остановка после текущего файла.");
        UpdateControls();
    }

    private void UpdateControls()
    {
        if (IsDisposed)
        {
            return;
        }

        var busy = _sending || _loadingTargets;
        _targetCombo.Enabled = !busy && _targetCombo.Items.Count > 0;
        _refreshButton.Enabled = !busy;
        _settingsButton.Enabled = !busy;
        _addButton.Enabled = !busy;
        _removeButton.Enabled = !busy && _filesList.SelectedIndices.Count > 0;
        _clearButton.Enabled = !busy && _files.Count > 0;
        _sendButton.Enabled = !busy
            && _targetCombo.SelectedItem is TaildropTarget
            && _files.Count > 0
            && _batchSender is not null;
        _stopButton.Enabled = _sending && _sendStopCts is { IsCancellationRequested: false };
        _filesList.Enabled = !busy;
        _progressBar.Enabled = !busy;
    }

    private void AdjustFileColumns()
    {
        if (_filesList.Columns.Count != 3 || _filesList.ClientSize.Width <= 0)
        {
            return;
        }

        const int nameWidth = 240;
        const int sizeWidth = 100;
        var folderWidth = _filesList.ClientSize.Width - nameWidth - sizeWidth
            - SystemInformation.VerticalScrollBarWidth - 4;
        _filesList.Columns[2].Width = Math.Max(160, folderWidth);
    }

    private void AppendLog(string message)
    {
        if (IsDisposed || _logBox.IsDisposed)
        {
            return;
        }

        _logBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
        _logBox.SelectionStart = _logBox.TextLength;
        _logBox.ScrollToCaret();
    }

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
