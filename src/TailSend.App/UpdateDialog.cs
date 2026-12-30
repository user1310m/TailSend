using System.Drawing;
using System.Windows.Forms;
using TailSend.Core;

namespace TailSend.App;

internal sealed class UpdateDialog : Form
{
    private static readonly Color BackgroundColor = Color.FromArgb(240, 244, 250);
    private static readonly Color InkColor = Color.FromArgb(23, 35, 54);
    private static readonly Color MutedColor = Color.FromArgb(84, 101, 126);
    private static readonly Color AccentColor = Color.FromArgb(29, 94, 214);
    private static readonly Color ErrorColor = Color.FromArgb(170, 40, 40);

    private readonly UpdateService _service;
    private readonly UpdateCheckResult _check;
    private readonly bool _installedLayout;
    private readonly string _releaseUrl;
    private readonly LinkLabel _releaseLink = new();
    private readonly ProgressBar _progressBar = new();
    private readonly Label _statusLabel = new();
    private readonly Button _installButton = new();
    private readonly Button _laterButton = new();
    private readonly CancellationTokenSource _cts = new();

    private bool _busy;
    private bool _closeRequested;
    private bool _allowClose;

    public PreparedUpdate? PreparedUpdate { get; private set; }

    public UpdateDialog(UpdateService service, UpdateCheckResult check, bool installedLayout)
    {
        _service = service;
        _check = check;
        _installedLayout = installedLayout;
        var latest = check.Latest
            ?? throw new ArgumentException("В результате проверки нет данных о релизе.", nameof(check));
        _releaseUrl = latest.ReleaseUrl;

        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = BackgroundColor;
        ClientSize = new Size(580, 480);
        Font = new Font("Segoe UI", 9F);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Text = "Обновление TailSend";

        var title = new Label
        {
            AutoSize = true,
            ForeColor = InkColor,
            Font = new Font("Segoe UI", 14F, FontStyle.Bold),
            Location = new Point(20, 18),
            Text = $"Доступна версия TailSend {latest.Version}"
        };
        var subtitle = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(540, 0),
            ForeColor = MutedColor,
            Location = new Point(22, 54),
            Text = $"Установлена версия {UpdateVersion.ToText(check.CurrentVersion)}. "
                + "Обновление будет скачано с GitHub, проверено по SHA-256 и установлено после перезапуска."
        };
        var notesHeader = new Label
        {
            AutoSize = true,
            ForeColor = InkColor,
            Font = new Font("Segoe UI", 9.5F, FontStyle.Bold),
            Location = new Point(20, 104),
            Text = "Что нового:"
        };

        var notes = string.IsNullOrWhiteSpace(latest.Body)
            ? "Описание изменений не указано."
            : latest.Body.Trim();
        if (notes.Length > 8000)
        {
            notes = notes[..8000] + "\n…";
        }

        var notesBox = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = Color.White,
            ForeColor = InkColor,
            Location = new Point(20, 130),
            Size = new Size(540, 210),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Text = notes,
            TabStop = false,
            AccessibleName = "Описание изменений"
        };

        _releaseLink.AutoSize = true;
        _releaseLink.Location = new Point(20, 350);
        _releaseLink.Text = "Открыть страницу релиза на GitHub";
        _releaseLink.LinkColor = AccentColor;
        _releaseLink.ActiveLinkColor = AccentColor;
        _releaseLink.VisitedLinkColor = AccentColor;
        _releaseLink.LinkBehavior = LinkBehavior.HoverUnderline;
        _releaseLink.LinkClicked += (_, _) => AppUpdateHelper.OpenExternalUrl(_releaseUrl);

        _progressBar.Location = new Point(20, 382);
        _progressBar.Size = new Size(540, 14);
        _progressBar.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _progressBar.Minimum = 0;
        _progressBar.Maximum = 1000;
        _progressBar.Style = ProgressBarStyle.Continuous;
        _progressBar.Visible = false;
        _progressBar.AccessibleName = "Прогресс загрузки обновления";

        _statusLabel.Location = new Point(20, 400);
        _statusLabel.Size = new Size(540, 24);
        _statusLabel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _statusLabel.AutoEllipsis = true;
        _statusLabel.ForeColor = MutedColor;
        _statusLabel.TextAlign = ContentAlignment.MiddleLeft;
        _statusLabel.Text = string.Empty;

        _installButton.Text = "Скачать и установить";
        _installButton.Size = new Size(190, 32);
        _installButton.Location = new Point(250, 432);
        _installButton.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
        _installButton.AccessibleName = "Скачать и установить обновление";
        StyleButton(_installButton, primary: true);
        _installButton.Click += InstallButton_Click;

        _laterButton.Text = "Позже";
        _laterButton.Size = new Size(110, 32);
        _laterButton.Location = new Point(450, 432);
        _laterButton.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
        StyleButton(_laterButton, primary: false);
        _laterButton.Click += LaterButton_Click;

        Controls.Add(title);
        Controls.Add(subtitle);
        Controls.Add(notesHeader);
        Controls.Add(notesBox);
        Controls.Add(_releaseLink);
        Controls.Add(_progressBar);
        Controls.Add(_statusLabel);
        Controls.Add(_installButton);
        Controls.Add(_laterButton);
        AcceptButton = _installButton;
        CancelButton = _laterButton;
        ResumeLayout(performLayout: true);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_busy && !_allowClose)
        {
            e.Cancel = true;
            RequestCancel();
            return;
        }

        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _cts.Dispose();
        }

        base.Dispose(disposing);
    }

    private async void InstallButton_Click(object? sender, EventArgs e)
    {
        await PrepareUpdateAsync();
    }

    private void LaterButton_Click(object? sender, EventArgs e)
    {
        if (_busy)
        {
            RequestCancel();
            return;
        }

        DialogResult = DialogResult.Cancel;
        Close();
    }

    private void RequestCancel()
    {
        if (!_busy || _closeRequested)
        {
            return;
        }

        _closeRequested = true;
        _laterButton.Enabled = false;
        _statusLabel.ForeColor = MutedColor;
        _statusLabel.Text = "Отмена загрузки…";
        _cts.Cancel();
    }

    private async Task PrepareUpdateAsync()
    {
        if (_busy || _check.Latest is null)
        {
            return;
        }

        _busy = true;
        _closeRequested = false;
        _allowClose = false;
        _statusLabel.ForeColor = MutedColor;
        _statusLabel.Text = "Подготовка обновления…";
        _installButton.Enabled = false;
        _installButton.Text = "Скачать и установить";
        _progressBar.Value = 0;
        _progressBar.Style = ProgressBarStyle.Marquee;
        _progressBar.Visible = true;
        _laterButton.Text = "Отмена";
        _laterButton.Enabled = true;

        try
        {
            var architecture = UpdateService.CurrentArchitectureName();
            var progress = new Progress<UpdateProgress>(ReportProgress);
            var prepared = await _service.PrepareUpdateAsync(
                _check.Latest,
                _installedLayout,
                architecture,
                progress,
                _cts.Token);
            PreparedUpdate = prepared;
            _busy = false;
            _allowClose = true;
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (OperationCanceledException)
        {
            if (_closeRequested)
            {
                _busy = false;
                _allowClose = true;
                DialogResult = DialogResult.Cancel;
                Close();
            }
            else
            {
                FinishWithError("Загрузка обновления отменена.");
            }
        }
        catch (Exception ex) when (ex is UpdateException
            or IOException
            or UnauthorizedAccessException
            or InvalidOperationException)
        {
            if (_closeRequested)
            {
                _busy = false;
                _allowClose = true;
                DialogResult = DialogResult.Cancel;
                Close();
            }
            else
            {
                FinishWithError(ex.Message);
            }
        }
    }

    private void ReportProgress(UpdateProgress progress)
    {
        if (IsDisposed || _allowClose)
        {
            return;
        }

        switch (progress.Stage)
        {
            case "download":
                _progressBar.Style = ProgressBarStyle.Continuous;
                if (progress.TotalBytes > 0)
                {
                    var fraction = Math.Clamp(
                        (double)progress.BytesReceived / progress.TotalBytes,
                        0,
                        1);
                    _progressBar.Value = (int)Math.Round(fraction * _progressBar.Maximum);
                    _statusLabel.Text =
                        $"Скачивание обновления… {Megabytes(progress.BytesReceived)} из "
                        + $"{Megabytes(progress.TotalBytes)} МБ ({fraction * 100:0}%).";
                }
                else
                {
                    _progressBar.Style = ProgressBarStyle.Marquee;
                    _statusLabel.Text = "Скачивание обновления…";
                }

                break;
            case "checksum":
                _progressBar.Style = ProgressBarStyle.Marquee;
                _statusLabel.Text = "Проверка SHA-256…";
                break;
            case "extract":
                _progressBar.Style = ProgressBarStyle.Marquee;
                _statusLabel.Text = "Распаковка архива…";
                break;
            case "done":
                _progressBar.Style = ProgressBarStyle.Marquee;
                _statusLabel.Text = "Готово. Запускаю установку…";
                break;
        }
    }

    private void FinishWithError(string message)
    {
        _busy = false;
        _closeRequested = false;
        _progressBar.Visible = false;
        _statusLabel.ForeColor = ErrorColor;
        _statusLabel.Text = "Не удалось подготовить обновление.";
        _installButton.Enabled = true;
        _installButton.Text = "Повторить загрузку";
        _laterButton.Text = "Позже";
        _laterButton.Enabled = true;
        MessageBox.Show(
            this,
            message,
            "Обновление TailSend",
            MessageBoxButtons.OK,
            MessageBoxIcon.Warning);
    }

    private static string Megabytes(long bytes) =>
        (bytes / (1024.0 * 1024.0)).ToString("0.0");

    private static void StyleButton(Button button, bool primary)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 0;
        button.UseVisualStyleBackColor = false;
        button.Cursor = Cursors.Hand;
        button.Font = new Font("Segoe UI", 9F, primary ? FontStyle.Bold : FontStyle.Regular);
        if (primary)
        {
            button.BackColor = AccentColor;
            button.ForeColor = Color.White;
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(24, 78, 179);
            button.FlatAppearance.MouseDownBackColor = Color.FromArgb(20, 63, 148);
        }
        else
        {
            button.BackColor = Color.FromArgb(231, 238, 249);
            button.ForeColor = InkColor;
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(217, 228, 245);
            button.FlatAppearance.MouseDownBackColor = Color.FromArgb(200, 217, 240);
        }

        void ApplyState()
        {
            if (primary)
            {
                button.BackColor = button.Enabled ? AccentColor : Color.FromArgb(205, 216, 232);
                button.ForeColor = button.Enabled ? Color.White : Color.FromArgb(108, 124, 148);
            }
            else
            {
                button.BackColor = button.Enabled ? Color.FromArgb(231, 238, 249) : Color.FromArgb(241, 245, 250);
                button.ForeColor = button.Enabled ? InkColor : Color.FromArgb(145, 159, 180);
            }

            button.Cursor = button.Enabled ? Cursors.Hand : Cursors.Default;
        }

        button.EnabledChanged += (_, _) => ApplyState();
        ApplyState();
    }
}
