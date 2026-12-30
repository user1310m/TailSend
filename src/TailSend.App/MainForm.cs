using System.Drawing;
using System.Windows.Forms;
using TailSend.Core;

namespace TailSend.App;

public sealed partial class MainForm : Form
{
    private readonly SettingsStore _settingsStore;
    private readonly AppSettings _settings;
    private readonly List<string> _files = [];
    private readonly FolderArchiver _folderArchiver =
        new(Path.Combine(Path.GetTempPath(), "TailSend", "outbox"));
    private readonly HashSet<string> _temporaryFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _archiveSources = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<TransferItem> _failedItems = [];
    private readonly List<string> _initialPaths;
    private readonly NotifyIcon _trayIcon = new();
    private readonly ContextMenuStrip _trayMenu = new();
    private readonly ContextMenuStrip _explorerMenu = new();
    private readonly ToolStripMenuItem _explorerInstallItem = new();
    private readonly ToolStripMenuItem _explorerUninstallItem = new();
    private readonly System.Windows.Forms.Timer _refreshTimer = new() { Interval = 30_000 };

    private string? _cliPath;
    private TailscaleClient? _client;
    private TransferQueue? _transferQueue;
    private bool _loadingTargets;
    private bool _sending;
    private bool _archiving;
    private bool _checkingUpdates;
    private bool _targetsLoadedOnce;
    private bool _lastSilentRefreshFailed;
    private CancellationTokenSource? _sendStopCts;
    private Icon? _ownedTrayIcon;

    public MainForm()
        : this(null)
    {
    }

    public MainForm(IReadOnlyList<string>? initialPaths)
    {
        _initialPaths = initialPaths?.ToList() ?? [];
        _settingsStore = SettingsStore.CreateDefault();
        _settings = _settingsStore.Load();

        InitializeComponent();
        ApplySavedWindowSettings();
        InitializeTrayIcon();
        InitializeExplorerMenu();
        ConfigureClientFromSettings();
        _refreshTimer.Tick += RefreshTimer_Tick;

        _refreshButton.Click += RefreshButton_Click;
        _settingsButton.Click += SettingsButton_Click;
        _targetList.ItemCheck += TargetList_ItemCheck;
        _addButton.Click += AddButton_Click;
        _addFolderButton.Click += AddFolderButton_Click;
        _removeButton.Click += RemoveButton_Click;
        _clearButton.Click += ClearButton_Click;
        _filesList.SelectedIndexChanged += (_, _) => UpdateControls();
        _filesList.Resize += (_, _) => AdjustFileColumns();
        DragEnter += DragEnterHandler;
        DragDrop += DragDropHandler;
        _filesList.DragEnter += DragEnterHandler;
        _filesList.DragDrop += DragDropHandler;
        _filesHintLabel.DragEnter += DragEnterHandler;
        _filesHintLabel.DragDrop += DragDropHandler;
        _sendButton.Click += SendButton_Click;
        _stopButton.Click += StopButton_Click;
        _retryButton.Click += RetryButton_Click;
        _copyLogButton.Click += CopyLogButton_Click;
        _githubLink.LinkClicked += (_, _) => AppUpdateHelper.OpenExternalUrl(UpdateService.RepositoryUrl);
        _checkUpdatesButton.Click += CheckUpdatesButton_Click;

        UpdateControls();
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        AdjustFileColumns();
        AppUpdateHelper.CleanupOldUpdates();
        AppendLog("TailSend запущен.");
        await RefreshTargetsAsync();
        if (!IsDisposed && !_refreshTimer.Enabled)
        {
            _refreshTimer.Start();
        }

        if (_initialPaths.Count > 0)
        {
            await AddPathsAsync(_initialPaths);
            _initialPaths.Clear();
        }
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

        if (_archiving)
        {
            e.Cancel = true;
            _statusLabel.Text = "Идёт упаковка папки. Дождитесь завершения.";
            AppendLog("Закрытие отложено: сначала дождитесь завершения упаковки папки.");
            return;
        }

        SaveWindowAndTargetSettings();
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _refreshTimer.Stop();
        _refreshTimer.Dispose();
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        _trayMenu.Dispose();
        _explorerMenu.Dispose();
        _ownedTrayIcon?.Dispose();
        CleanupTemporaryFiles();
        base.OnFormClosed(e);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (WindowState == FormWindowState.Minimized && _trayIcon.Visible && Visible)
        {
            Hide();
            ShowInTaskbar = false;
            _trayIcon.ShowBalloonTip(
                2500,
                "TailSend",
                "Программа свёрнута в область уведомлений. Двойной щелчок по значку откроет окно.",
                ToolTipIcon.Info);
        }
    }

    private void ApplySavedWindowSettings()
    {
        if (_settings.WindowWidth is not int width || _settings.WindowHeight is not int height)
        {
            return;
        }

        var maxWidth = Math.Max(MinimumSize.Width, SystemInformation.WorkingArea.Width);
        var maxHeight = Math.Max(MinimumSize.Height, SystemInformation.WorkingArea.Height);
        Size = new Size(
            Math.Clamp(width, MinimumSize.Width, maxWidth),
            Math.Clamp(height, MinimumSize.Height, maxHeight));
    }

    private void InitializeTrayIcon()
    {
        _trayMenu.Items.Add("Открыть TailSend", null, (_, _) => RestoreFromTray());
        _trayMenu.Items.Add("Проверить обновления…", null, (_, _) => CheckUpdatesFromTray());
        _trayMenu.Items.Add(new ToolStripSeparator());
        _trayMenu.Items.Add("Выход", null, (_, _) => ExitFromTray());
        _trayIcon.ContextMenuStrip = _trayMenu;
        _trayIcon.Text = "TailSend — отправка файлов через Taildrop";

        if (Icon is not null)
        {
            _trayIcon.Icon = Icon;
        }
        else
        {
            _ownedTrayIcon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            _trayIcon.Icon = _ownedTrayIcon ?? SystemIcons.Application;
        }

        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();
        _trayIcon.Visible = true;
    }

    private void InitializeExplorerMenu()
    {
        _explorerInstallItem.Text = "Добавить «Открыть в TailSend» в меню Проводника";
        _explorerUninstallItem.Text = "Удалить пункт из меню Проводника";
        _explorerInstallItem.Click += ExplorerInstallItem_Click;
        _explorerUninstallItem.Click += ExplorerUninstallItem_Click;
        _explorerMenu.Items.Add(_explorerInstallItem);
        _explorerMenu.Items.Add(_explorerUninstallItem);
        _explorerMenu.Opening += (_, _) => _explorerUninstallItem.Enabled = ExplorerContextMenu.HasEntries();
        _explorerButton.ContextMenuStrip = _explorerMenu;
        _explorerButton.Click += (_, _) =>
        {
            _explorerUninstallItem.Enabled = ExplorerContextMenu.HasEntries();
            _explorerMenu.Show(_explorerButton, new Point(0, _explorerButton.Height));
        };
    }

    private void ExplorerInstallItem_Click(object? sender, EventArgs e)
    {
        try
        {
            var exePath = Environment.ProcessPath ?? Application.ExecutablePath;
            ExplorerContextMenu.Install(exePath);
            AppendLog(
                "Пункт «Открыть в TailSend» добавлен в контекстное меню Проводника для файлов и папок.");
            _statusLabel.Text = "Пункт «Открыть в TailSend» добавлен в меню Проводника.";
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException
            or System.Security.SecurityException
            or IOException
            or InvalidOperationException)
        {
            MessageBox.Show(
                this,
                "Не удалось изменить контекстное меню Проводника:\n\n" + ex.Message,
                "TailSend",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private void ExplorerUninstallItem_Click(object? sender, EventArgs e)
    {
        try
        {
            ExplorerContextMenu.Uninstall();
            AppendLog("Пункт «Открыть в TailSend» удалён из контекстного меню Проводника.");
            _statusLabel.Text = "Пункт «Открыть в TailSend» удалён из меню Проводника.";
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException
            or System.Security.SecurityException
            or IOException)
        {
            MessageBox.Show(
                this,
                "Не удалось изменить контекстное меню Проводника:\n\n" + ex.Message,
                "TailSend",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private void RestoreFromTray()
    {
        if (!Visible)
        {
            ShowInTaskbar = true;
            Show();
        }

        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
        }

        Activate();
        BringToFront();
    }

    private void ExitFromTray()
    {
        if (_sending || _archiving)
        {
            RestoreFromTray();
            _statusLabel.Text = "Дождитесь завершения текущей операции перед выходом.";
            return;
        }

        Close();
    }

    private async void CheckUpdatesButton_Click(object? sender, EventArgs e)
    {
        await CheckForUpdatesAsync();
    }

    private async void CheckUpdatesFromTray()
    {
        RestoreFromTray();
        await CheckForUpdatesAsync();
    }

    private async Task CheckForUpdatesAsync()
    {
        if (_checkingUpdates)
        {
            return;
        }

        if (_sending || _archiving)
        {
            MessageBox.Show(
                this,
                "Дождитесь завершения текущей отправки или упаковки папки, затем повторите проверку обновлений.",
                "Обновления TailSend",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        _checkingUpdates = true;
        _checkUpdatesButton.Enabled = false;
        _checkUpdatesButton.Text = "Проверяю…";
        var exitingForUpdate = false;
        try
        {
            var service = new UpdateService();
            var result = await service.CheckForUpdatesAsync();
            if (IsDisposed)
            {
                return;
            }

            if (result.Latest is null)
            {
                MessageBox.Show(
                    this,
                    "На GitHub пока нет опубликованных релизов.",
                    "Обновления TailSend",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            if (!result.IsUpdateAvailable)
            {
                MessageBox.Show(
                    this,
                    $"У вас установлена последняя версия TailSend — {service.CurrentVersionText}.",
                    "Обновления TailSend",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            using var dialog = new UpdateDialog(service, result, AppUpdateHelper.IsInstalledLayout());
            if (dialog.ShowDialog(this) != DialogResult.OK || dialog.PreparedUpdate is not { } prepared)
            {
                return;
            }

            try
            {
                AppUpdateHelper.LaunchApplyUpdate(prepared);
                exitingForUpdate = true;
                Close();
            }
            catch (Exception ex) when (ex is UpdateException
                or IOException
                or UnauthorizedAccessException
                or InvalidOperationException
                or System.ComponentModel.Win32Exception)
            {
                MessageBox.Show(
                    this,
                    "Не удалось запустить установку обновления:\n\n" + ex.Message,
                    "Обновления TailSend",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (UpdateException ex)
        {
            if (!IsDisposed)
            {
                MessageBox.Show(
                    this,
                    "Не удалось проверить обновления.\n\n" + ex.Message,
                    "Обновления TailSend",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }
        finally
        {
            _checkingUpdates = false;
            if (!exitingForUpdate && !IsDisposed)
            {
                _checkUpdatesButton.Text = "Проверить обновления";
                _checkUpdatesButton.Enabled = true;
            }
        }
    }

    private void SaveWindowAndTargetSettings()
    {
        var bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        if (bounds.Width >= MinimumSize.Width && bounds.Height >= MinimumSize.Height)
        {
            _settings.WindowWidth = bounds.Width;
            _settings.WindowHeight = bounds.Height;
        }

        if (_targetList.Items.Count > 0)
        {
            _settings.LastTargetAddresses = GetCheckedTargets()
                .Select(target => target.Address)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        try
        {
            _settingsStore.Save(_settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Закрытие не должно блокироваться из-за недоступного файла настроек.
        }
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
            _transferQueue = null;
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
        _transferQueue = new TransferQueue(_client);
    }

    private async Task RefreshTargetsAsync(bool silent = false)
    {
        if (_sending || _loadingTargets || _archiving)
        {
            return;
        }

        if (_client is null)
        {
            _targetList.Items.Clear();
            _targetsLoadedOnce = false;
            _targetStatusLabel.Text =
                "tailscale.exe не найден. Укажите путь к нему кнопкой «Расположение CLI…».";
            AppendLog(
                "tailscale.exe не найден автоматически. Установите Tailscale для Windows или укажите "
                + "расположение tailscale.exe вручную.");
            UpdateControls();
            return;
        }

        _loadingTargets = true;
        if (!silent)
        {
            _targetStatusLabel.Text = "Получаю список устройств…";
        }
        UpdateControls();

        try
        {
            var targets = await _client.GetTargetsAsync();
            if (IsDisposed)
            {
                return;
            }

            var wasLoaded = _targetsLoadedOnce;
            var previouslyChecked = GetCheckedTargetAddresses();
            var preferredTargets = wasLoaded
                ? previouslyChecked
                : new HashSet<string>(
                    _settings.LastTargetAddresses ?? [],
                    StringComparer.OrdinalIgnoreCase);
            _targetList.BeginUpdate();
            try
            {
                _targetList.Items.Clear();
                foreach (var target in targets)
                {
                    _targetList.Items.Add(target);
                }

                for (var index = 0; index < targets.Count; index++)
                {
                    if (preferredTargets.Contains(targets[index].Address))
                    {
                        _targetList.SetItemChecked(index, true);
                    }
                }

                if (!wasLoaded && _targetList.CheckedItems.Count == 0 && _targetList.Items.Count > 0)
                {
                    _targetList.SetItemChecked(0, true);
                }
            }
            finally
            {
                _targetList.EndUpdate();
            }
            _targetsLoadedOnce = targets.Count > 0;

            if (silent && _lastSilentRefreshFailed)
            {
                AppendLog("Список устройств снова доступен.");
            }
            _lastSilentRefreshFailed = false;

            var unavailable = targets.Count(target => target.Availability != TaildropAvailability.Online);
            if (targets.Count == 0)
            {
                _targetStatusLabel.Text =
                    "Доступных для Taildrop устройств нет. Проверьте Tailscale и включён ли Taildrop на получателе.";
                if (!silent)
                {
                    AppendLog("Устройства для получения файлов не найдены.");
                }
            }
            else
            {
                _targetStatusLabel.Text = unavailable == 0
                    ? $"Доступно устройств: {targets.Count}. Отметьте одно или несколько."
                    : $"Доступно устройств: {targets.Count}. Отметьте одно или несколько. "
                        + $"Офлайн или статус неизвестен: {unavailable}.";
                if (!silent)
                {
                    AppendLog($"Получен список устройств: {targets.Count}.");
                }
            }
        }
        catch (TailscaleException ex)
        {
            if (IsDisposed)
            {
                return;
            }

            if (silent)
            {
                ReportSilentRefreshFailure(ex.Message);
            }
            else
            {
                _targetList.Items.Clear();
                _targetsLoadedOnce = false;
                _targetStatusLabel.Text = "Не удалось получить список устройств — подробности в журнале.";
                AppendLog("Ошибка получения списка устройств: " + ex.Message);
            }
        }
        catch (Exception ex)
        {
            if (IsDisposed)
            {
                return;
            }

            if (silent)
            {
                ReportSilentRefreshFailure(ex.Message);
            }
            else
            {
                _targetList.Items.Clear();
                _targetsLoadedOnce = false;
                _targetStatusLabel.Text = "Непредвиденная ошибка при получении списка устройств.";
                AppendLog("Непредвиденная ошибка при получении списка устройств: " + ex.Message);
            }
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

    private void ReportSilentRefreshFailure(string message)
    {
        var firstFailure = !_lastSilentRefreshFailed;
        _lastSilentRefreshFailed = true;
        _targetStatusLabel.Text = "Не удалось автоматически обновить список устройств — подробности в журнале.";
        if (firstFailure)
        {
            AppendLog("Автоматическое обновление списка устройств не удалось: " + message);
        }
    }

    private async void RefreshTimer_Tick(object? sender, EventArgs e)
    {
        if (_client is null || _sending || _archiving || _loadingTargets)
        {
            return;
        }

        await RefreshTargetsAsync(silent: true);
    }

    private async void RefreshButton_Click(object? sender, EventArgs e)
    {
        await RefreshTargetsAsync();
    }

    private async void SettingsButton_Click(object? sender, EventArgs e)
    {
        if (_sending || _loadingTargets || _archiving)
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

    private async void AddButton_Click(object? sender, EventArgs e)
    {
        if (_sending || _loadingTargets || _archiving)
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

        await AddPathsAsync(dialog.FileNames);
    }

    private async void AddFolderButton_Click(object? sender, EventArgs e)
    {
        if (_sending || _loadingTargets || _archiving)
        {
            return;
        }

        using var dialog = new FolderBrowserDialog
        {
            Description = "Выберите папку для отправки. Она будет упакована в ZIP-архив.",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        await AddPathsAsync([dialog.SelectedPath]);
    }

    private void DragEnterHandler(object? sender, DragEventArgs e)
    {
        if (_sending || _loadingTargets || _archiving)
        {
            e.Effect = DragDropEffects.None;
            return;
        }

        e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true
            ? DragDropEffects.Copy
            : DragDropEffects.None;
    }

    private async void DragDropHandler(object? sender, DragEventArgs e)
    {
        if (_sending || _loadingTargets || _archiving)
        {
            return;
        }

        if (e.Data?.GetData(DataFormats.FileDrop) is not string[] selectedPaths || selectedPaths.Length == 0)
        {
            return;
        }

        await AddPathsAsync(selectedPaths);
    }

    private async Task AddPathsAsync(IReadOnlyList<string> selectedPaths)
    {
        if (_sending || _loadingTargets || _archiving || selectedPaths.Count == 0)
        {
            return;
        }

        _archiving = true;
        UpdateControls();

        var addedFiles = 0;
        var addedFolders = 0;
        var duplicates = 0;
        var unavailable = 0;

        try
        {
            foreach (var selectedPath in selectedPaths)
            {
                string fullPath;
                try
                {
                    fullPath = Path.GetFullPath(selectedPath);
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    unavailable++;
                    AppendLog($"Не удалось добавить элемент «{selectedPath}»: {ex.Message}");
                    continue;
                }

                if (Directory.Exists(fullPath))
                {
                    var sourceFolder = Path.TrimEndingDirectorySeparator(fullPath);
                    if (_archiveSources.Values.Contains(sourceFolder, StringComparer.OrdinalIgnoreCase))
                    {
                        duplicates++;
                        continue;
                    }

                    if (IsDriveRoot(sourceFolder))
                    {
                        unavailable++;
                        AppendLog($"Нельзя отправить корень диска «{sourceFolder}». Выберите папку внутри него.");
                        continue;
                    }

                    var folderName = Path.GetFileName(sourceFolder);
                    _statusLabel.Text = $"Упаковываю папку «{folderName}»…";
                    AppendLog($"Упаковываю папку «{folderName}» в ZIP…");

                    try
                    {
                        var archived = await Task.Run(() => _folderArchiver.CreateArchive(sourceFolder));
                        if (IsDisposed)
                        {
                            TryDeleteFile(archived.ArchivePath);
                            return;
                        }

                        _temporaryFiles.Add(archived.ArchivePath);
                        _archiveSources[archived.ArchivePath] = archived.SourceFolder;
                        _files.Add(archived.ArchivePath);
                        AddListItem(archived.ArchivePath, archived.SourceFolder);
                        addedFolders++;
                        AppendLog(
                            $"Папка «{folderName}» упакована: «{Path.GetFileName(archived.ArchivePath)}» "
                            + $"({FormatFileSize(archived.SizeBytes)}).");
                    }
                    catch (FolderArchiveException ex)
                    {
                        unavailable++;
                        AppendLog("Не удалось добавить папку: " + ex.Message);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                    {
                        unavailable++;
                        AppendLog($"Не удалось добавить папку «{folderName}»: {ex.Message}");
                    }

                    continue;
                }

                if (!File.Exists(fullPath))
                {
                    unavailable++;
                    AppendLog($"Файл или папка не найдены: {fullPath}");
                    continue;
                }

                if (_files.Contains(fullPath, StringComparer.OrdinalIgnoreCase))
                {
                    duplicates++;
                    continue;
                }

                _files.Add(fullPath);
                AddListItem(fullPath);
                addedFiles++;
            }
        }
        finally
        {
            _archiving = false;
            if (!IsDisposed)
            {
                if (addedFiles + addedFolders > 0)
                {
                    _statusLabel.Text = "Файлы готовы к отправке.";
                }
                else if (unavailable > 0)
                {
                    _statusLabel.Text = "Не удалось добавить выбранные элементы — подробности в журнале.";
                }

                UpdateControls();
            }
        }

        if (addedFiles + addedFolders > 0)
        {
            AppendLog(addedFolders > 0
                ? $"Добавлено файлов: {addedFiles}, папок в ZIP: {addedFolders}."
                : $"Добавлено файлов: {addedFiles}.");
        }

        if (duplicates > 0)
        {
            AppendLog($"Пропущено уже добавленных элементов: {duplicates}.");
        }

        if (unavailable > 0)
        {
            AppendLog($"Недоступных или не упакованных элементов: {unavailable}.");
        }
    }

    private static bool IsDriveRoot(string path)
    {
        var root = Path.GetPathRoot(path);
        return !string.IsNullOrEmpty(root)
            && string.Equals(
                Path.TrimEndingDirectorySeparator(root),
                Path.TrimEndingDirectorySeparator(path),
                StringComparison.OrdinalIgnoreCase);
    }

    private void AddListItem(string fullPath, string? displayFolder = null)
    {
        string sizeText;
        string folder;
        try
        {
            sizeText = FormatFileSize(new FileInfo(fullPath).Length);
            folder = displayFolder ?? Path.GetDirectoryName(fullPath) ?? string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            sizeText = "—";
            folder = displayFolder ?? Path.GetDirectoryName(fullPath) ?? string.Empty;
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
        if (_sending || _loadingTargets || _archiving)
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
                RemoveFileAt(index);
            }
        }
        finally
        {
            _filesList.EndUpdate();
        }

        AppendLog($"Удалено из списка файлов: {selectedIndices.Count}.");
        UpdateControls();
    }

    private void RemoveFileAt(int index)
    {
        if (index < 0 || index >= _files.Count)
        {
            return;
        }

        var path = _files[index];
        _files.RemoveAt(index);
        _filesList.Items.RemoveAt(index);
        _failedItems.RemoveAll(item =>
            string.Equals(item.FilePath, path, StringComparison.OrdinalIgnoreCase));
        if (_temporaryFiles.Remove(path))
        {
            _archiveSources.Remove(path);
            if (!TryDeleteFile(path))
            {
                AppendLog($"Не удалось удалить временный архив: {path}");
            }
        }
    }

    private void ClearButton_Click(object? sender, EventArgs e)
    {
        if (_sending || _loadingTargets || _archiving || _files.Count == 0)
        {
            return;
        }

        var count = _files.Count;
        CleanupTemporaryFiles();
        _files.Clear();
        _failedItems.Clear();
        _filesList.Items.Clear();
        AppendLog($"Список файлов очищен. Удалено из списка: {count}.");
        UpdateControls();
    }

    private void CleanupTemporaryFiles()
    {
        foreach (var path in _temporaryFiles.ToList())
        {
            TryDeleteFile(path);
        }

        _temporaryFiles.Clear();
        _archiveSources.Clear();
    }

    private static bool TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    private void CopyLogButton_Click(object? sender, EventArgs e)
    {
        if (_logBox.TextLength == 0)
        {
            return;
        }

        try
        {
            Clipboard.SetText(_logBox.Text);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or ThreadStateException)
        {
            AppendLog("Не удалось скопировать журнал в буфер обмена: " + ex.Message);
            return;
        }

        AppendLog("Журнал скопирован в буфер обмена.");
    }

    private async void SendButton_Click(object? sender, EventArgs e)
    {
        if (_sending || _loadingTargets || _archiving)
        {
            return;
        }

        var targets = GetCheckedTargets();
        if (targets.Count == 0)
        {
            MessageBox.Show(this, "Сначала отметьте хотя бы одно устройство в списке.", "TailSend",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (_files.Count == 0)
        {
            MessageBox.Show(this, "Добавьте хотя бы один файл.", "TailSend",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (_transferQueue is null)
        {
            MessageBox.Show(this, "tailscale.exe не найден. Укажите путь к нему в настройках программы.",
                "TailSend", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (!ConfirmOfflineTargets(targets))
        {
            return;
        }

        var items = TransferPlanner.CreateItems(_files.ToArray(), targets);
        if (items.Count == 0)
        {
            return;
        }

        await RunTransferAsync(items, isRetry: false);
    }

    private async void RetryButton_Click(object? sender, EventArgs e)
    {
        if (_sending || _loadingTargets || _archiving)
        {
            return;
        }

        if (_transferQueue is null)
        {
            MessageBox.Show(this, "tailscale.exe не найден. Укажите путь к нему в настройках программы.",
                "TailSend", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var items = GetRetryItems();
        if (items.Count == 0)
        {
            _failedItems.Clear();
            UpdateControls();
            return;
        }

        if (!ConfirmOfflineTargets(items.Select(item => item.Target).ToList()))
        {
            return;
        }

        await RunTransferAsync(items, isRetry: true);
    }

    private bool ConfirmOfflineTargets(IReadOnlyList<TaildropTarget> targets)
    {
        var offlineTargets = targets
            .GroupBy(target => target.Address, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .Where(target => target.Availability == TaildropAvailability.Offline)
            .ToList();
        if (offlineTargets.Count == 0)
        {
            return true;
        }

        var offlineWarning = offlineTargets.Count == 1
            ? $"Устройство «{offlineTargets[0].Name}» помечено как офлайн."
            : "Некоторые устройства помечены как офлайн:\n"
                + string.Join("\n", offlineTargets.Select(target => $"• «{target.Name}»"));
        var answer = MessageBox.Show(
            this,
            offlineWarning
            + "\n\nTaildrop всё равно попробует отправить файлы, но передача может не состояться. Продолжить?",
            "Есть офлайн-устройства",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);
        return answer == DialogResult.Yes;
    }

    private List<TransferItem> GetRetryItems()
    {
        if (_failedItems.Count == 0)
        {
            return [];
        }

        var currentFiles = new HashSet<string>(_files, StringComparer.OrdinalIgnoreCase);
        var currentTargets = _targetList.Items
            .OfType<TaildropTarget>()
            .ToDictionary(target => target.Address, StringComparer.OrdinalIgnoreCase);
        var items = new List<TransferItem>();
        foreach (var item in _failedItems)
        {
            if (currentFiles.Contains(item.FilePath)
                && currentTargets.TryGetValue(item.Target.Address, out var target))
            {
                items.Add(new TransferItem(item.FilePath, target));
            }
        }

        return items;
    }

    private async Task RunTransferAsync(IReadOnlyList<TransferItem> items, bool isRetry)
    {
        if (_transferQueue is null || items.Count == 0)
        {
            return;
        }

        using var stopCts = new CancellationTokenSource();
        _sendStopCts = stopCts;
        _sending = true;
        _progressBar.Maximum = items.Count;
        _progressBar.Value = 0;
        var fileCount = items
            .Select(item => item.FilePath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
        var distinctTargets = items
            .Select(item => item.Target)
            .GroupBy(target => target.Address, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList();
        AppendLog(
            $"{(isRetry ? "Повторяю неудачные отправки" : "Начинаю отправку")}: файлов — {fileCount}, "
            + $"устройств — {distinctTargets.Count}, "
            + $"всего отправок — {items.Count}. Устройства: "
            + string.Join(", ", distinctTargets.Select(target => $"«{target.Name}»")) + ".");
        UpdateControls();

        TransferResult? result = null;
        Exception? failure = null;
        try
        {
            var progress = new InlineProgress<TransferProgress>(HandleTransferProgress);
            result = await _transferQueue.SendAsync(items, progress, stopCts.Token);
            _failedItems.Clear();
            _failedItems.AddRange(result.Outcomes.Where(outcome => !outcome.Succeeded).Select(outcome => outcome.Item));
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
        var notSent = items.Count - result.Outcomes.Count;

        if (result.WasStopped)
        {
            _statusLabel.Text =
                $"Остановлено: успешных отправок — {succeeded}, ошибок — {failed}, не отправлено — {notSent}.";
            AppendLog(
                $"Отправка остановлена после текущей. Успешно: {succeeded}, ошибок: {failed}, "
                + $"не отправлено: {notSent}.");
        }
        else if (failed == 0)
        {
            _statusLabel.Text = $"Готово: успешных отправок — {succeeded}.";
            AppendLog($"Готово. Успешно: {succeeded}, ошибок: 0.");
        }
        else
        {
            _statusLabel.Text = $"Завершено: успешных отправок — {succeeded}, ошибок — {failed}.";
            AppendLog($"Готово. Успешно: {succeeded}, ошибок: {failed}.");
        }

        var notificationText = result.WasStopped
            ? $"Отправка остановлена. Успешно: {succeeded}, ошибок: {failed}, не отправлено: {notSent}."
            : failed == 0
                ? $"Отправка завершена. Успешно: {succeeded}."
                : $"Отправка завершена. Успешно: {succeeded}, ошибок: {failed}.";
        _trayIcon.ShowBalloonTip(
            4000,
            "TailSend",
            notificationText,
            result.WasStopped || failed > 0 ? ToolTipIcon.Warning : ToolTipIcon.Info);
    }

    private void HandleTransferProgress(TransferProgress progress)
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

        var targetName = progress.Target?.Name ?? string.Empty;

        switch (progress.Kind)
        {
            case TransferEventKind.Started:
                _statusLabel.Text =
                    $"Отправка {progress.Index + 1} из {progress.Total}: {fileName} → {targetName}";
                AppendLog(
                    $"[{progress.Index + 1}/{progress.Total}] Отправляю «{fileName}» → «{targetName}»…");
                break;

            case TransferEventKind.Succeeded:
                SetProgressValue(progress.Index + 1);
                _statusLabel.Text = $"Отправок завершено: {progress.Index + 1} из {progress.Total}.";
                AppendLog(
                    $"[{progress.Index + 1}/{progress.Total}] «{fileName}» → «{targetName}» — отправлено.");
                break;

            case TransferEventKind.Failed:
                SetProgressValue(progress.Index + 1);
                _statusLabel.Text = $"Ошибка: «{fileName}» → «{targetName}». Продолжаю…";
                AppendLog(
                    $"[{progress.Index + 1}/{progress.Total}] «{fileName}» → «{targetName}» — ошибка: {progress.Message}");
                break;

            case TransferEventKind.Stopped:
                AppendLog("Отправка остановлена после текущей.");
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
        _statusLabel.Text = "Останавливаю после завершения текущей отправки…";
        AppendLog("Запрошена остановка после текущей отправки.");
        UpdateControls();
    }

    private List<TaildropTarget> GetCheckedTargets()
    {
        var targets = new List<TaildropTarget>();
        foreach (var item in _targetList.CheckedItems)
        {
            if (item is TaildropTarget target)
            {
                targets.Add(target);
            }
        }

        return targets;
    }

    private HashSet<string> GetCheckedTargetAddresses()
    {
        return GetCheckedTargets()
            .Select(target => target.Address)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private void TargetList_ItemCheck(object? sender, ItemCheckEventArgs e)
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        try
        {
            BeginInvoke((MethodInvoker)UpdateControls);
        }
        catch (InvalidOperationException)
        {
            // Форма уже закрывается — обновлять состояние элементов управления не нужно.
        }
    }

    private void UpdateControls()
    {
        if (IsDisposed)
        {
            return;
        }

        var busy = _sending || _loadingTargets || _archiving;
        _targetList.Enabled = !busy && _targetList.Items.Count > 0;
        _refreshButton.Enabled = !busy;
        _settingsButton.Enabled = !busy;
        _addButton.Enabled = !busy;
        _addFolderButton.Enabled = !busy;
        _removeButton.Enabled = !busy && _filesList.SelectedIndices.Count > 0;
        _clearButton.Enabled = !busy && _files.Count > 0;
        _sendButton.Enabled = !busy
            && _targetList.CheckedItems.Count > 0
            && _files.Count > 0
            && _transferQueue is not null;
        _stopButton.Enabled = _sending && _sendStopCts is { IsCancellationRequested: false };
        var retryCount = GetRetryItems().Count;
        _retryButton.Enabled = !busy && retryCount > 0;
        _retryButton.Text = retryCount > 0
            ? $"Повторить неудачные ({retryCount})"
            : "Повторить неудачные";
        _filesList.Enabled = !busy;
        _progressBar.Enabled = !busy;
        UpdateFilesSummary();
    }

    private void UpdateFilesSummary()
    {
        if (_files.Count == 0)
        {
            _filesHintLabel.Text =
                "Файлы и папки можно перетащить в список. Папки отправляются как ZIP-архивы.";
            return;
        }

        long totalBytes = 0;
        foreach (var path in _files)
        {
            try
            {
                var info = new FileInfo(path);
                if (info.Exists)
                {
                    totalBytes += info.Length;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // Исчезнувший файл не должен ломать обновление сводки.
            }
        }

        _filesHintLabel.Text =
            $"Файлов: {_files.Count} · суммарный размер: {FormatFileSize(totalBytes)}. "
            + "Папки отправляются как ZIP-архивы.";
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
