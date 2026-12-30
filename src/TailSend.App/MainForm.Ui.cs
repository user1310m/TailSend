using System.Drawing;
using System.Windows.Forms;
using TailSend.Core;

namespace TailSend.App;

public sealed partial class MainForm
{
    private static readonly Color BackgroundColor = Color.FromArgb(240, 244, 250);
    private static readonly Color InkColor = Color.FromArgb(23, 35, 54);
    private static readonly Color MutedColor = Color.FromArgb(84, 101, 126);
    private static readonly Color AccentColor = Color.FromArgb(29, 94, 214);
    private static readonly Color AccentHoverColor = Color.FromArgb(24, 78, 179);
    private static readonly Color SecondaryBackColor = Color.FromArgb(231, 238, 249);
    private static readonly Color SecondaryHoverColor = Color.FromArgb(217, 228, 245);

    private readonly CheckedListBox _targetList = new();
    private readonly Button _refreshButton = new();
    private readonly Button _settingsButton = new();
    private readonly Button _explorerButton = new();
    private readonly Label _targetStatusLabel = new();

    private readonly ListView _filesList = new();
    private readonly Button _addButton = new();
    private readonly Button _addFolderButton = new();
    private readonly Button _removeButton = new();
    private readonly Button _clearButton = new();
    private readonly Label _filesHintLabel = new();

    private readonly Button _sendButton = new();
    private readonly Button _stopButton = new();
    private readonly Button _retryButton = new();
    private readonly ProgressBar _progressBar = new();
    private readonly Label _statusLabel = new();

    private readonly TextBox _logBox = new();
    private readonly Button _copyLogButton = new();
    private readonly Label _versionFooterLabel = new();
    private readonly LinkLabel _githubLink = new();
    private readonly Button _checkUpdatesButton = new();

    private void InitializeComponent()
    {
        SuspendLayout();

        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = BackgroundColor;
        ClientSize = new Size(840, 852);
        MinimumSize = new Size(760, 744);
        StartPosition = FormStartPosition.CenterScreen;
        Text = "TailSend — отправка файлов через Taildrop";
        Font = new Font("Segoe UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
        AllowDrop = true;

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = BackgroundColor,
            ColumnCount = 1,
            RowCount = 6,
            Padding = new Padding(20, 12, 20, 16)
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 68F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 184F));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 138F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 150F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 30F));

        root.Controls.Add(CreateHeader(), 0, 0);
        root.Controls.Add(CreateTargetCard(), 0, 1);
        root.Controls.Add(CreateFilesCard(), 0, 2);
        root.Controls.Add(CreateTransferCard(), 0, 3);
        root.Controls.Add(CreateLogCard(), 0, 4);
        root.Controls.Add(CreateFooter(), 0, 5);

        Controls.Add(root);
        ResumeLayout(performLayout: true);
    }

    private Panel CreateHeader()
    {
        var header = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = BackgroundColor,
            Margin = new Padding(0, 0, 0, 8)
        };

        var title = new Label
        {
            AutoSize = true,
            BackColor = BackgroundColor,
            ForeColor = InkColor,
            Font = new Font("Segoe UI", 20F, FontStyle.Bold),
            Location = new Point(0, 0),
            Text = "TailSend"
        };
        var subtitle = new Label
        {
            AutoSize = true,
            BackColor = BackgroundColor,
            ForeColor = MutedColor,
            Font = new Font("Segoe UI", 9F),
            Location = new Point(3, 43),
            Text = "Отправка файлов на устройства Tailscale через встроенный Taildrop"
        };

        header.Controls.Add(title);
        header.Controls.Add(subtitle);

        _explorerButton.Text = "Проводник…";
        _explorerButton.Width = 142;
        _explorerButton.Height = 30;
        _explorerButton.Location = new Point(header.ClientSize.Width - _explorerButton.Width, 8);
        _explorerButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _explorerButton.TabIndex = 12;
        _explorerButton.AccessibleName = "Настроить контекстное меню Проводника";
        StyleSecondaryButton(_explorerButton);
        header.Controls.Add(_explorerButton);
        return header;
    }

    private Panel CreateTargetCard()
    {
        var card = CreateCard();
        var layout = CreateCardLayout(rowCount: 3);
        layout.ColumnCount = 3;
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24F));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 104F));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        var title = CreateSectionTitle("1. Устройства для отправки");
        layout.Controls.Add(title, 0, 0);
        layout.SetColumnSpan(title, 3);

        _targetList.Dock = DockStyle.Fill;
        _targetList.CheckOnClick = true;
        _targetList.IntegralHeight = false;
        _targetList.BorderStyle = BorderStyle.FixedSingle;
        _targetList.Font = new Font("Segoe UI", 10F);
        _targetList.Margin = new Padding(0, 2, 8, 2);
        _targetList.TabIndex = 0;
        _targetList.AccessibleName = "Устройства для отправки";
        layout.Controls.Add(_targetList, 0, 1);

        _refreshButton.Text = "Обновить";
        _refreshButton.Width = 100;
        _refreshButton.Height = 34;
        _refreshButton.Margin = new Padding(0, 3, 8, 3);
        _refreshButton.TabIndex = 1;
        _refreshButton.AccessibleName = "Обновить список устройств";
        StyleSecondaryButton(_refreshButton);
        layout.Controls.Add(_refreshButton, 1, 1);

        _settingsButton.Text = "Расположение CLI…";
        _settingsButton.Width = 164;
        _settingsButton.Height = 34;
        _settingsButton.Margin = new Padding(0, 3, 0, 3);
        _settingsButton.TabIndex = 2;
        _settingsButton.AccessibleName = "Указать путь к tailscale.exe";
        StyleSecondaryButton(_settingsButton);
        layout.Controls.Add(_settingsButton, 2, 1);

        _targetStatusLabel.Dock = DockStyle.Fill;
        _targetStatusLabel.AutoEllipsis = true;
        _targetStatusLabel.ForeColor = MutedColor;
        _targetStatusLabel.Font = new Font("Segoe UI", 8.5F);
        _targetStatusLabel.Margin = new Padding(0, 2, 0, 0);
        _targetStatusLabel.TextAlign = ContentAlignment.MiddleLeft;
        _targetStatusLabel.Text = "Получаю список устройств…";
        layout.Controls.Add(_targetStatusLabel, 0, 2);
        layout.SetColumnSpan(_targetStatusLabel, 3);

        card.Controls.Add(layout);
        return card;
    }

    private Panel CreateFilesCard()
    {
        var card = CreateCard();
        var layout = CreateCardLayout(rowCount: 4);
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24F));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40F));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 22F));

        layout.Controls.Add(CreateSectionTitle("2. Файлы для отправки"), 0, 0);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            WrapContents = false,
            BackColor = Color.White,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };

        _addButton.Text = "Добавить файлы…";
        _addButton.Width = 148;
        _addButton.Height = 34;
        _addButton.Margin = new Padding(0, 0, 8, 0);
        _addButton.TabIndex = 3;
        StyleSecondaryButton(_addButton);
        buttons.Controls.Add(_addButton);

        _addFolderButton.Text = "Добавить папку…";
        _addFolderButton.Width = 142;
        _addFolderButton.Height = 34;
        _addFolderButton.Margin = new Padding(0, 0, 8, 0);
        _addFolderButton.TabIndex = 4;
        _addFolderButton.AccessibleName = "Добавить папку для отправки в ZIP";
        StyleSecondaryButton(_addFolderButton);
        buttons.Controls.Add(_addFolderButton);

        _removeButton.Text = "Удалить выбранные";
        _removeButton.Width = 162;
        _removeButton.Height = 34;
        _removeButton.Margin = new Padding(0, 0, 8, 0);
        _removeButton.TabIndex = 5;
        _removeButton.Enabled = false;
        StyleSecondaryButton(_removeButton);
        buttons.Controls.Add(_removeButton);

        _clearButton.Text = "Очистить";
        _clearButton.Width = 104;
        _clearButton.Height = 34;
        _clearButton.Margin = new Padding(0);
        _clearButton.TabIndex = 6;
        _clearButton.Enabled = false;
        StyleSecondaryButton(_clearButton);
        buttons.Controls.Add(_clearButton);

        layout.Controls.Add(buttons, 0, 1);

        _filesList.Dock = DockStyle.Fill;
        _filesList.View = View.Details;
        _filesList.FullRowSelect = true;
        _filesList.MultiSelect = true;
        _filesList.HideSelection = false;
        _filesList.GridLines = false;
        _filesList.BorderStyle = BorderStyle.FixedSingle;
        _filesList.BackColor = Color.White;
        _filesList.Margin = new Padding(0, 3, 0, 3);
        _filesList.TabIndex = 7;
        _filesList.AllowDrop = true;
        _filesList.AccessibleName = "Выбранные файлы";
        _filesList.Columns.Add("Имя файла", 240, HorizontalAlignment.Left);
        _filesList.Columns.Add("Размер", 100, HorizontalAlignment.Right);
        _filesList.Columns.Add("Папка", 300, HorizontalAlignment.Left);
        layout.Controls.Add(_filesList, 0, 2);

        _filesHintLabel.AutoSize = true;
        _filesHintLabel.ForeColor = MutedColor;
        _filesHintLabel.Font = new Font("Segoe UI", 8.25F);
        _filesHintLabel.Margin = new Padding(1, 2, 0, 0);
        _filesHintLabel.AllowDrop = true;
        _filesHintLabel.Text = "Файлы и папки можно перетащить в список. Папки отправляются как ZIP-архивы.";
        layout.Controls.Add(_filesHintLabel, 0, 3);

        card.Controls.Add(layout);
        return card;
    }

    private Panel CreateTransferCard()
    {
        var card = CreateCard();
        var layout = CreateCardLayout(rowCount: 3);
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24F));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        layout.Controls.Add(CreateSectionTitle("3. Отправка"), 0, 0);

        var actions = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 1,
            BackColor = Color.White,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        actions.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        _sendButton.Text = "Отправить файлы";
        _sendButton.Width = 150;
        _sendButton.Height = 36;
        _sendButton.Margin = new Padding(0, 2, 10, 0);
        _sendButton.TabIndex = 8;
        _sendButton.AccessibleName = "Отправить выбранные файлы";
        StylePrimaryButton(_sendButton);
        actions.Controls.Add(_sendButton, 0, 0);

        _stopButton.Text = "Остановить после текущего";
        _stopButton.Width = 210;
        _stopButton.Height = 36;
        _stopButton.Margin = new Padding(0, 2, 10, 0);
        _stopButton.TabIndex = 9;
        _stopButton.Enabled = false;
        StyleSecondaryButton(_stopButton);
        actions.Controls.Add(_stopButton, 1, 0);

        _retryButton.Text = "Повторить неудачные";
        _retryButton.Width = 190;
        _retryButton.Height = 36;
        _retryButton.Margin = new Padding(0, 2, 12, 0);
        _retryButton.TabIndex = 10;
        _retryButton.Enabled = false;
        _retryButton.AccessibleName = "Повторить неудачные отправки";
        StyleSecondaryButton(_retryButton);
        actions.Controls.Add(_retryButton, 2, 0);

        _progressBar.Dock = DockStyle.Fill;
        _progressBar.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _progressBar.Height = 16;
        _progressBar.Margin = new Padding(0, 12, 0, 0);
        _progressBar.Minimum = 0;
        _progressBar.Maximum = 1;
        _progressBar.Style = ProgressBarStyle.Continuous;
        _progressBar.AccessibleName = "Прогресс отправки";
        actions.Controls.Add(_progressBar, 3, 0);

        layout.Controls.Add(actions, 0, 1);

        _statusLabel.Dock = DockStyle.Fill;
        _statusLabel.AutoSize = false;
        _statusLabel.ForeColor = InkColor;
        _statusLabel.Font = new Font("Segoe UI", 9.25F);
        _statusLabel.Margin = new Padding(0, 2, 0, 0);
        _statusLabel.TextAlign = ContentAlignment.MiddleLeft;
        _statusLabel.Text = "Отметьте устройства и добавьте файлы, затем нажмите «Отправить файлы».";
        layout.Controls.Add(_statusLabel, 0, 2);

        card.Controls.Add(layout);
        return card;
    }

    private Panel CreateLogCard()
    {
        var card = CreateCard();
        card.Margin = new Padding(0);
        card.Padding = new Padding(14, 8, 14, 12);

        var layout = CreateCardLayout(rowCount: 2);
        layout.ColumnCount = 2;
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26F));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        layout.Controls.Add(CreateSectionTitle("Журнал"), 0, 0);

        _copyLogButton.Text = "Копировать журнал";
        _copyLogButton.Width = 146;
        _copyLogButton.Height = 24;
        _copyLogButton.Margin = new Padding(0);
        _copyLogButton.TabIndex = 11;
        _copyLogButton.AccessibleName = "Копировать журнал в буфер обмена";
        StyleSecondaryButton(_copyLogButton);
        _copyLogButton.Font = new Font("Segoe UI", 8.5F);
        _copyLogButton.Anchor = AnchorStyles.Right;
        layout.Controls.Add(_copyLogButton, 1, 0);

        _logBox.Dock = DockStyle.Fill;
        _logBox.Multiline = true;
        _logBox.ReadOnly = true;
        _logBox.BorderStyle = BorderStyle.None;
        _logBox.BackColor = Color.FromArgb(247, 249, 252);
        _logBox.ForeColor = InkColor;
        _logBox.Font = new Font("Consolas", 9F);
        _logBox.ScrollBars = ScrollBars.Vertical;
        _logBox.WordWrap = false;
        _logBox.TabStop = false;
        _logBox.AccessibleName = "Журнал операций";
        layout.Controls.Add(_logBox, 0, 1);
        layout.SetColumnSpan(_logBox, 2);

        card.Controls.Add(layout);
        return card;
    }

    private Panel CreateFooter()
    {
        var footer = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = BackgroundColor,
            Margin = new Padding(0)
        };

        _versionFooterLabel.AutoSize = true;
        _versionFooterLabel.ForeColor = MutedColor;
        _versionFooterLabel.Font = new Font("Segoe UI", 8.5F);
        _versionFooterLabel.Location = new Point(1, 5);
        _versionFooterLabel.Text = "Версия " + UpdateVersion.ToText(UpdateVersion.Current);

        _githubLink.AutoSize = true;
        _githubLink.ForeColor = MutedColor;
        _githubLink.Font = new Font("Segoe UI", 8.5F);
        _githubLink.Location = new Point(112, 5);
        _githubLink.Text = "GitHub: user1310m/TailSend";
        _githubLink.LinkColor = AccentColor;
        _githubLink.ActiveLinkColor = AccentHoverColor;
        _githubLink.VisitedLinkColor = AccentColor;
        _githubLink.LinkBehavior = LinkBehavior.HoverUnderline;
        _githubLink.TabIndex = 13;
        _githubLink.AccessibleName = "Открыть страницу TailSend на GitHub";

        _checkUpdatesButton.Text = "Проверить обновления";
        _checkUpdatesButton.Width = 160;
        _checkUpdatesButton.Height = 26;
        _checkUpdatesButton.Location = new Point(footer.ClientSize.Width - _checkUpdatesButton.Width, 1);
        _checkUpdatesButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _checkUpdatesButton.TabIndex = 14;
        _checkUpdatesButton.AccessibleName = "Проверить обновления TailSend на GitHub";
        StyleSecondaryButton(_checkUpdatesButton);
        _checkUpdatesButton.Font = new Font("Segoe UI", 8.5F);

        footer.Controls.Add(_versionFooterLabel);
        footer.Controls.Add(_githubLink);
        footer.Controls.Add(_checkUpdatesButton);
        return footer;
    }

    private static Panel CreateCard()
    {
        return new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            Padding = new Padding(14, 8, 14, 8),
            Margin = new Padding(0, 0, 0, 10)
        };
    }

    private static TableLayoutPanel CreateCardLayout(int rowCount)
    {
        return new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            ColumnCount = 1,
            RowCount = rowCount,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
    }

    private static Label CreateSectionTitle(string text)
    {
        return new Label
        {
            AutoSize = true,
            BackColor = Color.White,
            ForeColor = InkColor,
            Font = new Font("Segoe UI", 9.5F, FontStyle.Bold),
            Margin = new Padding(0),
            Padding = new Padding(0),
            Text = text
        };
    }

    private static void StylePrimaryButton(Button button)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = AccentHoverColor;
        button.FlatAppearance.MouseDownBackColor = Color.FromArgb(20, 63, 148);
        button.BackColor = AccentColor;
        button.ForeColor = Color.White;
        button.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
        button.Cursor = Cursors.Hand;
        button.UseVisualStyleBackColor = false;
        void ApplyState()
        {
            button.BackColor = button.Enabled ? AccentColor : Color.FromArgb(205, 216, 232);
            button.ForeColor = button.Enabled ? Color.White : Color.FromArgb(108, 124, 148);
            button.Cursor = button.Enabled ? Cursors.Hand : Cursors.Default;
        }

        button.EnabledChanged += (_, _) => ApplyState();
        ApplyState();
    }

    private static void StyleSecondaryButton(Button button)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = SecondaryHoverColor;
        button.FlatAppearance.MouseDownBackColor = Color.FromArgb(200, 217, 240);
        button.BackColor = SecondaryBackColor;
        button.ForeColor = InkColor;
        button.Font = new Font("Segoe UI", 9F, FontStyle.Regular);
        button.Cursor = Cursors.Hand;
        button.UseVisualStyleBackColor = false;
        void ApplyState()
        {
            button.BackColor = button.Enabled ? SecondaryBackColor : Color.FromArgb(241, 245, 250);
            button.ForeColor = button.Enabled ? InkColor : Color.FromArgb(145, 159, 180);
            button.Cursor = button.Enabled ? Cursors.Hand : Cursors.Default;
        }

        button.EnabledChanged += (_, _) => ApplyState();
        ApplyState();
    }
}
