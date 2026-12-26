using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Windows.Forms;
using Dict.History;

namespace Dict
{
    public sealed class HistoryForm : Form
    {
        private readonly TranslationHistoryStore _store;
        private readonly Color _background = Color.FromArgb(244, 246, 251);
        private readonly Color _textColor = Color.FromArgb(31, 42, 68);
        private readonly Color _mutedColor = Color.FromArgb(122, 134, 154);
        private readonly Color _accent = Color.FromArgb(47, 107, 255);
        private readonly Color _borderColor = Color.FromArgb(211, 219, 233);

        private Panel _headerPanel;
        private Label _summaryLabel;
        private Label _pathLabel;
        private ListView _list;
        private TextBox _sourceBox;
        private TextBox _targetBox;
        private NumericUpDown _cleanupCount;
        private Button _cleanupButton;
        private Button _clearAllButton;
        private Button _deleteButton;
        private Button _copyButton;
        private Button _closeButton;
        private bool _refreshing;

        public HistoryForm(TranslationHistoryStore store, Icon icon)
        {
            if (store == null)
            {
                throw new ArgumentNullException("store");
            }
            _store = store;
            if (icon != null)
            {
                Icon = icon;
            }
            BuildUi();
            RefreshList();
            Shown += delegate { _list.Focus(); };
        }

        private void BuildUi()
        {
            SuspendLayout();

            Text = "历史记录 · Dict 翻译";
            Font = new Font("Microsoft YaHei UI", 9.5F);
            BackColor = _background;
            ClientSize = new Size(860, 640);
            MinimumSize = new Size(740, 540);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            KeyPreview = true;

            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.ColumnCount = 1;
            root.RowCount = 4;
            root.Padding = new Padding(16, 12, 16, 12);
            root.BackColor = _background;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 76F));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 52F));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 48F));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 54F));
            Controls.Add(root);

            // 顶部标题、占用统计与文件位置
            _headerPanel = new Panel();
            _headerPanel.Dock = DockStyle.Fill;
            _headerPanel.Margin = new Padding(0);
            _headerPanel.BackColor = Color.Transparent;

            Label title = new Label();
            title.Text = "翻译历史";
            title.AutoSize = true;
            title.Location = new Point(0, 0);
            title.ForeColor = _textColor;
            title.Font = new Font("Microsoft YaHei UI", 16F, FontStyle.Bold);

            _summaryLabel = new Label();
            _summaryLabel.AutoSize = true;
            _summaryLabel.ForeColor = _textColor;
            _summaryLabel.Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold);

            _pathLabel = new Label();
            _pathLabel.AutoSize = false;
            _pathLabel.AutoEllipsis = true;
            _pathLabel.ForeColor = _mutedColor;
            _pathLabel.Font = new Font("Microsoft YaHei UI", 8.5F);
            _pathLabel.Text = "历史文件：" + _store.FilePath;

            _headerPanel.Controls.Add(title);
            _headerPanel.Controls.Add(_summaryLabel);
            _headerPanel.Controls.Add(_pathLabel);
            _headerPanel.Resize += delegate { PositionHeader(); };
            root.Controls.Add(_headerPanel, 0, 0);

            // 历史记录列表
            _list = new ListView();
            _list.Dock = DockStyle.Fill;
            _list.View = View.Details;
            _list.FullRowSelect = true;
            _list.HideSelection = false;
            _list.MultiSelect = false;
            _list.GridLines = false;
            _list.BorderStyle = BorderStyle.FixedSingle;
            _list.BackColor = Color.White;
            _list.ForeColor = _textColor;
            _list.Font = new Font("Microsoft YaHei UI", 9F);
            _list.Margin = new Padding(0, 4, 0, 8);
            _list.Columns.Add("时间", 140);
            _list.Columns.Add("语种", 96);
            _list.Columns.Add("原文", 250);
            _list.Columns.Add("译文", 290);
            _list.Resize += delegate { LayoutListColumns(); };
            _list.SelectedIndexChanged += delegate
            {
                if (!_refreshing)
                {
                    UpdateDetail();
                }
            };
            _list.DoubleClick += delegate { CopySelectedTranslation(); };
            root.Controls.Add(_list, 0, 1);

            // 选中记录详情
            TableLayoutPanel detail = new TableLayoutPanel();
            detail.Dock = DockStyle.Fill;
            detail.ColumnCount = 2;
            detail.RowCount = 1;
            detail.Margin = new Padding(0, 0, 0, 8);
            detail.Padding = new Padding(0);
            detail.BackColor = Color.Transparent;
            detail.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            detail.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            detail.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            _sourceBox = CreateDetailTextBox();
            _targetBox = CreateDetailTextBox();

            TableLayoutPanel sourceSection = CreateDetailSection("原文", _sourceBox);
            sourceSection.Margin = new Padding(0, 0, 6, 0);
            TableLayoutPanel targetSection = CreateDetailSection("译文", _targetBox);
            targetSection.Margin = new Padding(6, 0, 0, 0);

            detail.Controls.Add(sourceSection, 0, 0);
            detail.Controls.Add(targetSection, 1, 0);
            root.Controls.Add(detail, 0, 2);

            // 底部清理与操作栏
            Panel footer = new Panel();
            footer.Dock = DockStyle.Fill;
            footer.Margin = new Padding(0);
            footer.Padding = new Padding(0);
            footer.BackColor = Color.Transparent;

            FlowLayoutPanel left = new FlowLayoutPanel();
            left.AutoSize = true;
            left.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            left.FlowDirection = FlowDirection.LeftToRight;
            left.WrapContents = false;
            left.Padding = new Padding(0);
            left.Margin = new Padding(0);
            left.BackColor = Color.Transparent;

            Label cleanupLabel = new Label();
            cleanupLabel.Text = "清理最早";
            cleanupLabel.AutoSize = true;
            cleanupLabel.ForeColor = Color.FromArgb(69, 82, 105);
            cleanupLabel.Font = new Font("Microsoft YaHei UI", 9F);
            cleanupLabel.Margin = new Padding(0, 8, 4, 0);

            _cleanupCount = new NumericUpDown();
            _cleanupCount.Minimum = 1;
            _cleanupCount.Maximum = 1;
            _cleanupCount.Value = 1;
            _cleanupCount.Width = 58;
            _cleanupCount.Font = new Font("Microsoft YaHei UI", 9.5F);
            _cleanupCount.TextAlign = HorizontalAlignment.Right;
            _cleanupCount.BorderStyle = BorderStyle.FixedSingle;
            _cleanupCount.Margin = new Padding(0, 3, 4, 0);

            Label unitLabel = new Label();
            unitLabel.Text = "条";
            unitLabel.AutoSize = true;
            unitLabel.ForeColor = Color.FromArgb(69, 82, 105);
            unitLabel.Font = new Font("Microsoft YaHei UI", 9F);
            unitLabel.Margin = new Padding(0, 8, 8, 0);

            _cleanupButton = CreateButton("执行清理", false, false, 84);
            _cleanupButton.Click += delegate { CleanupOldest(); };

            _clearAllButton = CreateButton("清空全部", false, true, 84);
            _clearAllButton.Click += delegate { ClearAllHistory(); };

            _deleteButton = CreateButton("删除选中", false, true, 88);
            _deleteButton.Click += delegate { DeleteSelected(); };

            left.Controls.Add(cleanupLabel);
            left.Controls.Add(_cleanupCount);
            left.Controls.Add(unitLabel);
            left.Controls.Add(_cleanupButton);
            left.Controls.Add(_clearAllButton);
            left.Controls.Add(_deleteButton);

            FlowLayoutPanel right = new FlowLayoutPanel();
            right.AutoSize = true;
            right.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            right.FlowDirection = FlowDirection.LeftToRight;
            right.WrapContents = false;
            right.Padding = new Padding(0);
            right.Margin = new Padding(0);
            right.BackColor = Color.Transparent;

            _copyButton = CreateButton("复制译文", true, false, 96);
            _copyButton.Click += delegate { CopySelectedTranslation(); };

            _closeButton = CreateButton("关闭", false, false, 72);
            _closeButton.Click += delegate { Close(); };

            right.Controls.Add(_copyButton);
            right.Controls.Add(_closeButton);

            footer.Controls.Add(left);
            footer.Controls.Add(right);
            left.BringToFront();
            right.BringToFront();
            footer.Resize += delegate { PositionFooter(footer, left, right); };
            left.SizeChanged += delegate { PositionFooter(footer, left, right); };
            right.SizeChanged += delegate { PositionFooter(footer, left, right); };
            root.Controls.Add(footer, 0, 3);

            ResumeLayout(false);
            PerformLayout();
            LayoutListColumns();
            PositionHeader();
        }

        private TextBox CreateDetailTextBox()
        {
            TextBox box = new TextBox();
            box.Multiline = true;
            box.ReadOnly = true;
            box.ScrollBars = ScrollBars.Vertical;
            box.BackColor = Color.White;
            box.ForeColor = _textColor;
            box.Font = new Font("Microsoft YaHei UI", 10F);
            box.ShortcutsEnabled = true;
            return box;
        }

        private TableLayoutPanel CreateDetailSection(string titleText, TextBox box)
        {
            TableLayoutPanel section = new TableLayoutPanel();
            section.Dock = DockStyle.Fill;
            section.ColumnCount = 1;
            section.RowCount = 2;
            section.Margin = new Padding(0);
            section.Padding = new Padding(0);
            section.BackColor = Color.Transparent;
            section.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            section.RowStyles.Add(new RowStyle(SizeType.Absolute, 24F));
            section.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            Label title = new Label();
            title.Text = titleText;
            title.AutoSize = true;
            title.ForeColor = _textColor;
            title.Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold);
            title.Margin = new Padding(0);

            Panel border = new Panel();
            border.Dock = DockStyle.Fill;
            border.BackColor = _borderColor;
            border.Padding = new Padding(1);
            border.Margin = new Padding(0);

            Panel inner = new Panel();
            inner.Dock = DockStyle.Fill;
            inner.BackColor = box.BackColor;
            inner.Padding = new Padding(8, 6, 4, 6);

            box.BorderStyle = BorderStyle.None;
            box.Dock = DockStyle.Fill;
            box.Margin = new Padding(0);
            box.Enter += delegate { border.BackColor = _accent; };
            box.Leave += delegate { border.BackColor = _borderColor; };

            inner.Controls.Add(box);
            border.Controls.Add(inner);
            section.Controls.Add(title, 0, 0);
            section.Controls.Add(border, 0, 1);
            return section;
        }

        private Button CreateButton(string text, bool primary, bool danger, int width)
        {
            Button button = new Button();
            button.Text = text;
            button.Width = width;
            button.Height = 34;
            button.FlatStyle = FlatStyle.Flat;
            button.Cursor = Cursors.Hand;
            button.UseVisualStyleBackColor = false;
            button.Font = new Font("Microsoft YaHei UI", 9F, primary ? FontStyle.Bold : FontStyle.Regular);
            button.Margin = new Padding(8, 0, 0, 0);

            if (primary)
            {
                button.BackColor = _accent;
                button.ForeColor = Color.White;
                button.FlatAppearance.BorderSize = 0;
                button.FlatAppearance.MouseOverBackColor = Color.FromArgb(30, 86, 224);
                button.FlatAppearance.MouseDownBackColor = Color.FromArgb(22, 72, 196);
            }
            else if (danger)
            {
                button.BackColor = Color.White;
                button.ForeColor = Color.FromArgb(193, 62, 62);
                button.FlatAppearance.BorderSize = 1;
                button.FlatAppearance.BorderColor = Color.FromArgb(231, 185, 185);
                button.FlatAppearance.MouseOverBackColor = Color.FromArgb(255, 242, 242);
                button.FlatAppearance.MouseDownBackColor = Color.FromArgb(252, 228, 228);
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

        private void PositionHeader()
        {
            if (_headerPanel == null || _summaryLabel == null || _pathLabel == null)
            {
                return;
            }
            _summaryLabel.Location = new Point(Math.Max(0, _headerPanel.ClientSize.Width - _summaryLabel.Width), 6);
            _pathLabel.Bounds = new Rectangle(2, 46, Math.Max(10, _headerPanel.ClientSize.Width - 2), 22);
        }

        private void LayoutListColumns()
        {
            if (_list == null || _list.Columns.Count < 4)
            {
                return;
            }
            int width = Math.Max(240, _list.ClientSize.Width - 4);
            int timeWidth = (int)(width * 0.19);
            int langWidth = (int)(width * 0.13);
            int sourceWidth = (int)(width * 0.34);
            int targetWidth = width - timeWidth - langWidth - sourceWidth;
            if (targetWidth < 80)
            {
                targetWidth = 80;
            }
            _list.Columns[0].Width = timeWidth;
            _list.Columns[1].Width = langWidth;
            _list.Columns[2].Width = sourceWidth;
            _list.Columns[3].Width = targetWidth;
        }

        private void PositionFooter(Panel footer, FlowLayoutPanel left, FlowLayoutPanel right)
        {
            if (left.Width <= 0 || right.Width <= 0)
            {
                return;
            }
            int height = Math.Max(left.Height, right.Height);
            int top = Math.Max(0, (footer.ClientSize.Height - height) / 2);
            left.Location = new Point(0, top);
            right.Location = new Point(Math.Max(left.Right + 8, footer.ClientSize.Width - right.Width), top);
        }

        private void RefreshList()
        {
            _refreshing = true;
            _list.BeginUpdate();
            _list.Items.Clear();
            List<TranslationRecord> records = _store.GetRecords();
            for (int i = records.Count - 1; i >= 0; i--)
            {
                TranslationRecord record = records[i];
                ListViewItem item = new ListViewItem(FormatTime(record.CreatedAtUtcTicks));
                item.Tag = record;
                item.SubItems.Add(FormatLanguage(record.SourceLanguage));
                item.SubItems.Add(CompactText(record.SourceText, 180));
                item.SubItems.Add(CompactText(record.TargetText, 180));
                _list.Items.Add(item);
            }
            if (_list.Items.Count > 0)
            {
                _list.Items[0].Selected = true;
                _list.Items[0].Focused = true;
            }
            _list.EndUpdate();
            _refreshing = false;

            UpdateDetail();
            UpdateSummary();
            UpdateCleanupControls();
        }

        private TranslationRecord GetSelectedRecord()
        {
            if (_list == null || _list.SelectedItems.Count != 1)
            {
                return null;
            }
            return _list.SelectedItems[0].Tag as TranslationRecord;
        }

        private void UpdateDetail()
        {
            TranslationRecord record = GetSelectedRecord();
            if (record == null)
            {
                _sourceBox.Clear();
                _targetBox.Clear();
                _copyButton.Text = "复制译文";
                _copyButton.Enabled = false;
                _deleteButton.Enabled = false;
                return;
            }
            _sourceBox.Text = record.SourceText ?? string.Empty;
            _targetBox.Text = record.TargetText ?? string.Empty;
            _copyButton.Text = "复制译文";
            _copyButton.Enabled = true;
            _deleteButton.Enabled = true;
        }

        private void UpdateSummary()
        {
            _summaryLabel.Text = "共 " + _store.Count + " 条 · 占用磁盘 " + FormatSize(_store.GetFileSizeBytes());
            PositionHeader();
        }

        private void UpdateCleanupControls()
        {
            int count = _store.Count;
            bool hasRecords = count > 0;
            _cleanupCount.Maximum = Math.Max(1, count);
            if (_cleanupCount.Value > _cleanupCount.Maximum)
            {
                _cleanupCount.Value = _cleanupCount.Maximum;
            }
            if (_cleanupCount.Value < _cleanupCount.Minimum)
            {
                _cleanupCount.Value = _cleanupCount.Minimum;
            }
            _cleanupCount.Enabled = hasRecords;
            _cleanupButton.Enabled = hasRecords;
            _clearAllButton.Enabled = hasRecords;

            bool hasSelection = GetSelectedRecord() != null;
            _copyButton.Enabled = hasSelection;
            _deleteButton.Enabled = hasSelection;
        }

        private void CleanupOldest()
        {
            int total = _store.Count;
            if (total == 0)
            {
                return;
            }
            int count = Math.Min((int)_cleanupCount.Value, total);
            string message = "确定清理最早的 " + count + " 条历史记录吗？" + Environment.NewLine
                + "清理后剩余 " + (total - count) + " 条。";
            if (MessageBox.Show(this, message, "清理历史记录", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
            {
                return;
            }

            try
            {
                _store.RemoveOldest(count);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "清理失败：" + ex.Message, "清理失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            RefreshList();
        }

        private void ClearAllHistory()
        {
            int total = _store.Count;
            if (total == 0)
            {
                return;
            }
            string message = "确定清空全部 " + total + " 条历史记录吗？" + Environment.NewLine + "此操作不可撤销。";
            if (MessageBox.Show(this, message, "清空历史记录", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            {
                return;
            }

            try
            {
                _store.Clear();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "清空失败：" + ex.Message, "清空失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            RefreshList();
        }

        private void DeleteSelected()
        {
            TranslationRecord record = GetSelectedRecord();
            if (record == null)
            {
                return;
            }
            string message = "确定删除选中的这条历史记录吗？";
            if (MessageBox.Show(this, message, "删除历史记录", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                return;
            }

            try
            {
                _store.RemoveById(record.Id);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "删除失败：" + ex.Message, "删除失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            RefreshList();
        }

        private void CopySelectedTranslation()
        {
            TranslationRecord record = GetSelectedRecord();
            if (record == null)
            {
                return;
            }
            try
            {
                Clipboard.SetText(record.TargetText ?? string.Empty);
                _copyButton.Text = "已复制";
            }
            catch (Exception)
            {
                MessageBox.Show(this, "复制失败，请稍后重试。", "复制失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                Close();
                return true;
            }
            if (keyData == Keys.Delete && _list.Focused)
            {
                DeleteSelected();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private static string FormatTime(long ticks)
        {
            try
            {
                if (ticks <= 0 || ticks > DateTime.MaxValue.Ticks)
                {
                    return "未知时间";
                }
                return new DateTime(ticks, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
            }
            catch
            {
                return "未知时间";
            }
        }

        private static string FormatLanguage(string code)
        {
            if (string.Equals(code, "ja", StringComparison.OrdinalIgnoreCase))
            {
                return "日语 → 中";
            }
            if (string.Equals(code, "en", StringComparison.OrdinalIgnoreCase))
            {
                return "英语 → 中";
            }
            return "自动 → 中";
        }

        private static string CompactText(string text, int maxLength)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }
            StringBuilder builder = new StringBuilder(Math.Min(text.Length, maxLength + 8));
            bool lastWasSpace = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\r' || c == '\n' || c == '\t')
                {
                    if (!lastWasSpace && builder.Length > 0)
                    {
                        builder.Append(' ');
                        lastWasSpace = true;
                    }
                }
                else
                {
                    builder.Append(c);
                    lastWasSpace = c == ' ';
                }
                if (builder.Length > maxLength + 4)
                {
                    break;
                }
            }
            string compact = builder.ToString().Trim();
            if (compact.Length > maxLength)
            {
                compact = compact.Substring(0, maxLength) + "…";
            }
            return compact;
        }

        private static string FormatSize(long bytes)
        {
            if (bytes < 1024)
            {
                return bytes + " B";
            }
            if (bytes < 1024L * 1024L)
            {
                return (bytes / 1024.0).ToString("0.0") + " KB";
            }
            return (bytes / (1024.0 * 1024.0)).ToString("0.00") + " MB";
        }
    }
}