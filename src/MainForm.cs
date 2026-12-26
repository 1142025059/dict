using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Dict.History;
using Dict.Translation;

namespace Dict
{
    public sealed class MainForm : Form
    {
        private const int WmHotKey = 0x0312;
        private const int HotKeyId = 0x4449;
        private const uint ModAlt = 0x0001;
        private const uint ModControl = 0x0002;
        private const uint ModNoRepeat = 0x4000;
        private const int MaxCharacters = 5000;

        private readonly Color _background = Color.FromArgb(244, 246, 251);
        private readonly Color _textColor = Color.FromArgb(31, 42, 68);
        private readonly Color _mutedColor = Color.FromArgb(122, 134, 154);
        private readonly Color _accent = Color.FromArgb(47, 107, 255);
        private readonly Color _borderColor = Color.FromArgb(211, 219, 233);

        private readonly ITranslator _translator;
        private readonly TranslationHistoryStore _historyStore;
        private TextBox _inputBox;
        private TextBox _outputBox;
        private ComboBox _sourceBox;
        private Button _translateButton;
        private Button _historyButton;
        private Button _copyButton;
        private Button _clearButton;
        private Label _statusLabel;
        private Label _countLabel;
        private Label _hotkeyLabel;
        private NotifyIcon _trayIcon;
        private ContextMenuStrip _trayMenu;
        private bool _busy;
        private bool _hotkeyRegistered;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        public MainForm()
        {
            _translator = new YoudaoWebTranslator();
            _historyStore = new TranslationHistoryStore();
            BuildUi();
            CreateTrayIcon();
            Shown += OnFormShown;
            FormClosing += OnFormClosing;
            FormClosed += OnFormClosed;
        }

        private void BuildUi()
        {
            SuspendLayout();

            Text = "Dict 翻译";
            Font = new Font("Microsoft YaHei UI", 9.5F);
            BackColor = _background;
            ClientSize = new Size(680, 560);
            MinimumSize = new Size(580, 460);
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            KeyPreview = true;

            try
            {
                Icon appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (appIcon != null)
                {
                    Icon = appIcon;
                }
            }
            catch
            {
                // 图标提取失败不影响使用。
            }

            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.ColumnCount = 1;
            root.RowCount = 5;
            root.Padding = new Padding(18, 14, 18, 12);
            root.BackColor = _background;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56F));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 38F));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 42F));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 58F));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 52F));
            Controls.Add(root);

            // 顶部标题区
            Panel header = new Panel();
            header.Dock = DockStyle.Fill;
            header.Margin = new Padding(0);
            header.BackColor = Color.Transparent;

            Label title = new Label();
            title.Text = "Dict 翻译";
            title.AutoSize = true;
            title.Location = new Point(0, 0);
            title.ForeColor = _textColor;
            title.Font = new Font("Microsoft YaHei UI", 18F, FontStyle.Bold);

            Label subtitle = new Label();
            subtitle.Text = "日文 / 英文 → 中文 · 轻量个人翻译工具";
            subtitle.AutoSize = true;
            subtitle.Location = new Point(2, 34);
            subtitle.ForeColor = _mutedColor;
            subtitle.Font = new Font("Microsoft YaHei UI", 8.5F);

            _hotkeyLabel = new Label();
            _hotkeyLabel.Text = "全局快捷键  Ctrl + Alt + T";
            _hotkeyLabel.AutoSize = true;
            _hotkeyLabel.ForeColor = Color.FromArgb(78, 107, 255);
            _hotkeyLabel.Font = new Font("Microsoft YaHei UI", 8.5F);
            _hotkeyLabel.BackColor = Color.FromArgb(232, 239, 255);
            _hotkeyLabel.Padding = new Padding(8, 4, 8, 4);
            _hotkeyLabel.Location = new Point(430, 12);
            header.Resize += delegate
            {
                _hotkeyLabel.Location = new Point(Math.Max(0, header.ClientSize.Width - _hotkeyLabel.Width), 12);
            };

            header.Controls.Add(title);
            header.Controls.Add(subtitle);
            header.Controls.Add(_hotkeyLabel);
            root.Controls.Add(header, 0, 0);

            // 语言选项栏
            FlowLayoutPanel options = new FlowLayoutPanel();
            options.Dock = DockStyle.Fill;
            options.FlowDirection = FlowDirection.LeftToRight;
            options.WrapContents = false;
            options.Margin = new Padding(0);
            options.Padding = new Padding(0, 2, 0, 0);
            options.BackColor = Color.Transparent;

            Label sourceLabel = new Label();
            sourceLabel.Text = "源语言";
            sourceLabel.AutoSize = true;
            sourceLabel.ForeColor = Color.FromArgb(69, 82, 105);
            sourceLabel.Margin = new Padding(0, 6, 8, 0);

            _sourceBox = new ComboBox();
            _sourceBox.DropDownStyle = ComboBoxStyle.DropDownList;
            _sourceBox.Font = new Font("Microsoft YaHei UI", 9.5F);
            _sourceBox.Width = 118;
            _sourceBox.Items.AddRange(new object[] { "自动检测", "日语", "英语" });
            _sourceBox.SelectedIndex = 0;
            _sourceBox.Margin = new Padding(0, 0, 14, 0);

            Label targetLabel = new Label();
            targetLabel.Text = "→  简体中文";
            targetLabel.AutoSize = true;
            targetLabel.ForeColor = Color.FromArgb(69, 82, 105);
            targetLabel.Margin = new Padding(0, 6, 0, 0);

            Label shortcutHint = new Label();
            shortcutHint.Text = "Ctrl + Enter 快速翻译";
            shortcutHint.AutoSize = true;
            shortcutHint.ForeColor = _mutedColor;
            shortcutHint.Font = new Font("Microsoft YaHei UI", 8.5F);
            shortcutHint.Margin = new Padding(20, 7, 0, 0);

            options.Controls.Add(sourceLabel);
            options.Controls.Add(_sourceBox);
            options.Controls.Add(targetLabel);
            options.Controls.Add(shortcutHint);
            root.Controls.Add(options, 0, 1);

            // 输入框
            _inputBox = new TextBox();
            _inputBox.Multiline = true;
            _inputBox.ScrollBars = ScrollBars.Vertical;
            _inputBox.AcceptsReturn = true;
            _inputBox.AcceptsTab = false;
            _inputBox.MaxLength = MaxCharacters;
            _inputBox.BackColor = Color.White;
            _inputBox.ForeColor = _textColor;
            _inputBox.Font = new Font("Microsoft YaHei UI", 11F);
            _inputBox.TextChanged += delegate { UpdateCharacterCount(); };

            Label inputHint;
            TableLayoutPanel inputSection = CreateTextSection("原文", _inputBox, out inputHint);
            _countLabel = inputHint;
            _countLabel.Text = "0 / " + MaxCharacters;
            root.Controls.Add(inputSection, 0, 2);

            // 译文框
            _outputBox = new TextBox();
            _outputBox.Multiline = true;
            _outputBox.ScrollBars = ScrollBars.Vertical;
            _outputBox.ReadOnly = true;
            _outputBox.TabStop = false;
            _outputBox.ShortcutsEnabled = true;
            _outputBox.BackColor = Color.FromArgb(251, 252, 255);
            _outputBox.ForeColor = _textColor;
            _outputBox.Font = new Font("Microsoft YaHei UI", 11F);

            Label outputHint;
            TableLayoutPanel outputSection = CreateTextSection("译文", _outputBox, out outputHint);
            outputHint.Text = "有道网页翻译";
            root.Controls.Add(outputSection, 0, 3);

            // 底部状态与按钮
            Panel footer = new Panel();
            footer.Dock = DockStyle.Fill;
            footer.Margin = new Padding(0);
            footer.Padding = new Padding(0);
            footer.BackColor = Color.Transparent;

            _statusLabel = new Label();
            _statusLabel.Dock = DockStyle.Fill;
            _statusLabel.AutoEllipsis = true;
            _statusLabel.TextAlign = ContentAlignment.MiddleLeft;
            _statusLabel.ForeColor = _mutedColor;
            _statusLabel.Font = new Font("Microsoft YaHei UI", 8.5F);
            _statusLabel.BackColor = Color.Transparent;
            _statusLabel.Text = "就绪 · 输入文本后按 Ctrl + Enter 翻译";

            FlowLayoutPanel actions = new FlowLayoutPanel();
            actions.AutoSize = true;
            actions.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            actions.FlowDirection = FlowDirection.RightToLeft;
            actions.WrapContents = false;
            actions.Padding = new Padding(0);
            actions.Margin = new Padding(0);
            actions.BackColor = Color.Transparent;

            _translateButton = CreateButton("翻译", true, 104);
            _translateButton.Click += async delegate { await RunTranslationAsync(); };

            _historyButton = CreateButton("历史记录", false, 92);
            _historyButton.Click += delegate { OpenHistory(); };

            _copyButton = CreateButton("复制译文", false, 92);
            _copyButton.Click += delegate { CopyOutput(); };

            _clearButton = CreateButton("清空", false, 72);
            _clearButton.Click += delegate { ClearAll(); };

            actions.Controls.Add(_translateButton);
            actions.Controls.Add(_historyButton);
            actions.Controls.Add(_copyButton);
            actions.Controls.Add(_clearButton);

            footer.Controls.Add(_statusLabel);
            footer.Controls.Add(actions);
            actions.BringToFront();
            footer.Resize += delegate { PositionFooter(footer, actions); };
            actions.SizeChanged += delegate { PositionFooter(footer, actions); };
            root.Controls.Add(footer, 0, 4);

            ResumeLayout(false);
            PerformLayout();
        }

        private TableLayoutPanel CreateTextSection(string titleText, TextBox box, out Label hintLabel)
        {
            TableLayoutPanel section = new TableLayoutPanel();
            section.Dock = DockStyle.Fill;
            section.ColumnCount = 1;
            section.RowCount = 2;
            section.Margin = new Padding(0, 3, 0, 7);
            section.Padding = new Padding(0);
            section.BackColor = Color.Transparent;
            section.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            section.RowStyles.Add(new RowStyle(SizeType.Absolute, 24F));
            section.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            TableLayoutPanel header = new TableLayoutPanel();
            header.Dock = DockStyle.Fill;
            header.ColumnCount = 2;
            header.RowCount = 1;
            header.Margin = new Padding(0);
            header.Padding = new Padding(0);
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            Label title = new Label();
            title.Text = titleText;
            title.AutoSize = true;
            title.Anchor = AnchorStyles.Left;
            title.ForeColor = _textColor;
            title.Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold);
            title.Margin = new Padding(0);

            hintLabel = new Label();
            hintLabel.AutoSize = true;
            hintLabel.Anchor = AnchorStyles.Right;
            hintLabel.ForeColor = Color.FromArgb(139, 149, 168);
            hintLabel.Font = new Font("Microsoft YaHei UI", 8.5F);
            hintLabel.Margin = new Padding(0);

            header.Controls.Add(title, 0, 0);
            header.Controls.Add(hintLabel, 1, 0);

            Panel host = CreateTextBoxHost(box);

            section.Controls.Add(header, 0, 0);
            section.Controls.Add(host, 0, 1);
            return section;
        }

        private Panel CreateTextBoxHost(TextBox box)
        {
            Panel border = new Panel();
            border.Dock = DockStyle.Fill;
            border.BackColor = _borderColor;
            border.Padding = new Padding(1);
            border.Margin = new Padding(0);

            Panel inner = new Panel();
            inner.Dock = DockStyle.Fill;
            inner.BackColor = box.BackColor;
            inner.Padding = new Padding(8, 7, 5, 7);

            box.BorderStyle = BorderStyle.None;
            box.Dock = DockStyle.Fill;
            box.Margin = new Padding(0);

            box.Enter += delegate { border.BackColor = _accent; };
            box.Leave += delegate { border.BackColor = _borderColor; };

            inner.Controls.Add(box);
            border.Controls.Add(inner);
            return border;
        }

        private void PositionFooter(Panel footer, FlowLayoutPanel actions)
        {
            if (actions.Width <= 0)
            {
                return;
            }

            int x = Math.Max(0, footer.ClientSize.Width - actions.Width);
            int y = Math.Max(0, (footer.ClientSize.Height - actions.Height) / 2);
            actions.Location = new Point(x, y);
            _statusLabel.Padding = new Padding(0, 0, actions.Width + 10, 0);
        }

        private Button CreateButton(string text, bool primary, int width)
        {
            Button button = new Button();
            button.Text = text;
            button.Width = width;
            button.Height = 36;
            button.FlatStyle = FlatStyle.Flat;
            button.Cursor = Cursors.Hand;
            button.UseVisualStyleBackColor = false;
            button.Font = new Font("Microsoft YaHei UI", 9.5F, primary ? FontStyle.Bold : FontStyle.Regular);
            button.Margin = new Padding(8, 0, 0, 0);
            button.TabStop = primary;

            if (primary)
            {
                button.BackColor = _accent;
                button.ForeColor = Color.White;
                button.FlatAppearance.BorderSize = 0;
                button.FlatAppearance.MouseOverBackColor = Color.FromArgb(30, 86, 224);
                button.FlatAppearance.MouseDownBackColor = Color.FromArgb(22, 72, 196);
            }
            else
            {
                button.BackColor = Color.White;
                button.ForeColor = Color.FromArgb(45, 55, 72);
                button.FlatAppearance.BorderSize = 1;
                button.FlatAppearance.BorderColor = Color.FromArgb(208, 217, 232);
                button.FlatAppearance.MouseOverBackColor = Color.FromArgb(238, 243, 255);
                button.FlatAppearance.MouseDownBackColor = Color.FromArgb(224, 234, 252);
            }

            return button;
        }

        private void CreateTrayIcon()
        {
            _trayMenu = new ContextMenuStrip();

            ToolStripMenuItem openItem = new ToolStripMenuItem("打开 Dict 翻译");
            openItem.Click += delegate { ShowAndFocus(); };

            ToolStripMenuItem clipboardItem = new ToolStripMenuItem("翻译剪贴板内容");
            clipboardItem.Click += delegate { TranslateClipboard(); };

            ToolStripMenuItem exitItem = new ToolStripMenuItem("退出");
            exitItem.Click += delegate { Close(); };

            _trayMenu.Items.Add(openItem);
            _trayMenu.Items.Add(clipboardItem);
            _trayMenu.Items.Add(new ToolStripSeparator());
            _trayMenu.Items.Add(exitItem);

            _trayIcon = new NotifyIcon();
            _trayIcon.Icon = Icon != null ? Icon : SystemIcons.Application;
            _trayIcon.Text = "Dict 翻译 · Ctrl+Alt+T";
            _trayIcon.ContextMenuStrip = _trayMenu;
            _trayIcon.Visible = true;
            _trayIcon.DoubleClick += delegate { ShowAndFocus(); };
        }

        private void OnFormShown(object sender, EventArgs e)
        {
            _hotkeyRegistered = RegisterHotKey(Handle, HotKeyId, ModControl | ModAlt | ModNoRepeat, (uint)Keys.T);
            if (!_hotkeyRegistered)
            {
                SetStatus("全局快捷键 Ctrl+Alt+T 注册失败（可能被其他程序占用）", true);
            }
            _inputBox.Focus();
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            if (_hotkeyRegistered)
            {
                UnregisterHotKey(Handle, HotKeyId);
                _hotkeyRegistered = false;
            }

            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
            }
        }

        private void OnFormClosed(object sender, FormClosedEventArgs e)
        {
            if (_trayIcon != null)
            {
                _trayIcon.Dispose();
                _trayIcon = null;
            }
            if (_trayMenu != null)
            {
                _trayMenu.Dispose();
                _trayMenu = null;
            }
            _translator.Dispose();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WmHotKey && m.WParam.ToInt32() == HotKeyId)
            {
                ShowAndFocus();
                return;
            }

            if (Program.ShowWindowMessage != 0 && m.Msg == Program.ShowWindowMessage)
            {
                ShowAndFocus();
                return;
            }

            base.WndProc(ref m);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.Enter))
            {
                if (!_busy)
                {
                    Task ignored = RunTranslationAsync();
                }
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private async Task RunTranslationAsync()
        {
            if (_busy)
            {
                return;
            }

            string text = _inputBox.Text.Trim();
            if (text.Length == 0)
            {
                SetStatus("请先输入要翻译的文本", true);
                _inputBox.Focus();
                return;
            }
            if (text.Length > MaxCharacters)
            {
                SetStatus("单次最多翻译 " + MaxCharacters + " 个字符", true);
                return;
            }

            _busy = true;
            _translateButton.Enabled = false;
            _historyButton.Enabled = false;
            _translateButton.Text = "翻译中…";
            Cursor = Cursors.WaitCursor;
            _outputBox.Clear();
            SetStatus("正在翻译…", false);

            Stopwatch watch = Stopwatch.StartNew();
            try
            {
                string source = "auto";
                if (_sourceBox.SelectedIndex == 1)
                {
                    source = "ja";
                }
                else if (_sourceBox.SelectedIndex == 2)
                {
                    source = "en";
                }

                string result = await _translator.TranslateAsync(text, source);
                watch.Stop();
                _outputBox.Text = result;
                bool historySaved = TrySaveHistory(text, source, result, watch.ElapsedMilliseconds);
                string status = "完成 · " + watch.ElapsedMilliseconds + " ms · " + _translator.ProviderName;
                if (!historySaved)
                {
                    status += " · 历史保存失败";
                }
                SetStatus(status, !historySaved);
            }
            catch (Exception ex)
            {
                watch.Stop();
                SetStatus("翻译失败：" + ex.Message, true);
                MessageBox.Show(this, ex.Message, "翻译失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                _busy = false;
                _translateButton.Enabled = true;
                _historyButton.Enabled = true;
                _translateButton.Text = "翻译";
                Cursor = Cursors.Default;
            }
        }

        private bool TrySaveHistory(string sourceText, string sourceLanguage, string targetText, long elapsedMs)
        {
            try
            {
                TranslationRecord record = new TranslationRecord();
                record.Id = Guid.NewGuid().ToString("N");
                record.CreatedAtUtcTicks = DateTime.UtcNow.Ticks;
                record.SourceLanguage = sourceLanguage;
                record.TargetLanguage = "zh-CHS";
                record.SourceText = sourceText ?? string.Empty;
                record.TargetText = targetText ?? string.Empty;
                record.ElapsedMs = elapsedMs;
                _historyStore.Add(record);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private void OpenHistory()
        {
            if (_busy)
            {
                SetStatus("正在翻译，请稍候…", false);
                return;
            }
            using (HistoryForm form = new HistoryForm(_historyStore, Icon))
            {
                form.ShowDialog(this);
            }
            _inputBox.Focus();
        }

        private void CopyOutput()
        {
            string text = _outputBox.Text;
            if (string.IsNullOrEmpty(text))
            {
                SetStatus("还没有可复制的译文", true);
                return;
            }

            try
            {
                Clipboard.SetText(text);
                SetStatus("译文已复制到剪贴板", false);
            }
            catch (Exception)
            {
                SetStatus("复制失败，请稍后重试", true);
            }
        }

        private void ClearAll()
        {
            if (_busy)
            {
                return;
            }
            _inputBox.Clear();
            _outputBox.Clear();
            SetStatus("就绪 · 输入文本后按 Ctrl + Enter 翻译", false);
            _inputBox.Focus();
        }

        private void TranslateClipboard()
        {
            if (_busy)
            {
                SetStatus("正在翻译，请稍候…", false);
                ShowAndFocus();
                return;
            }

            string text;
            try
            {
                if (!Clipboard.ContainsText())
                {
                    SetStatus("剪贴板里没有文本", true);
                    ShowAndFocus();
                    return;
                }
                text = Clipboard.GetText();
            }
            catch (Exception)
            {
                SetStatus("读取剪贴板失败，请稍后重试", true);
                ShowAndFocus();
                return;
            }

            ShowAndFocus();
            _inputBox.Text = text;
            _inputBox.SelectionStart = _inputBox.TextLength;
            Task ignored = RunTranslationAsync();
        }

        private void ShowAndFocus()
        {
            if (!Visible)
            {
                Show();
            }
            if (WindowState == FormWindowState.Minimized)
            {
                WindowState = FormWindowState.Normal;
            }

            Activate();
            BringToFront();
            TopMost = true;
            TopMost = false;

            BeginInvoke(new Action(delegate
            {
                if (_inputBox != null)
                {
                    _inputBox.Focus();
                    _inputBox.SelectAll();
                }
            }));
        }

        private void UpdateCharacterCount()
        {
            if (_countLabel == null)
            {
                return;
            }
            int length = _inputBox.TextLength;
            _countLabel.Text = length + " / " + MaxCharacters;
            _countLabel.ForeColor = length >= MaxCharacters ? Color.FromArgb(209, 67, 67) : Color.FromArgb(139, 149, 168);
        }

        private void SetStatus(string text, bool isError)
        {
            _statusLabel.Text = text;
            _statusLabel.ForeColor = isError ? Color.FromArgb(201, 58, 58) : _mutedColor;
        }
    }
}