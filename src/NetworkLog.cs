using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Security;
using System.Text;
using System.Windows.Forms;

namespace CampusReconnect
{
    internal sealed class NetworkLog
    {
        internal const int Capacity = 500;
        private readonly string path;
        private readonly List<string> entries = new List<string>();
        private SessionState? lastState;
        private string lastDetail;
        private bool loaded;

        internal bool StorageUnavailable { get; private set; }
        internal string FilePath { get { return path; } }
        internal int Count { get { return entries.Count; } }

        internal NetworkLog(string path)
        {
            this.path = path;
            try
            {
                Load();
            }
            catch (Exception error) when (IsStorageError(error))
            {
                StorageUnavailable = true;
            }
        }

        internal string[] LatestFirst()
        {
            var lines = entries.ToArray();
            Array.Reverse(lines);
            return lines;
        }

        internal bool Record(SessionState state, string detail = null)
        {
            string normalizedDetail = string.IsNullOrWhiteSpace(detail) ? null : detail.Trim();
            if (state == SessionState.RetryPending)
                return false;
            if (state == lastState && string.Equals(normalizedDetail, lastDetail, StringComparison.Ordinal))
                return false;

            string message;
            switch (state)
            {
                case SessionState.OutsideCampus:
                    message = lastState.HasValue
                        ? "校园有线网已断开，进入待机"
                        : "未检测到校园有线网，进入待机";
                    break;
                case SessionState.PortalUnavailable:
                    message = "校园网认证页暂时无法连接";
                    break;
                case SessionState.Online:
                    message = lastState == SessionState.Reconnected ? null :
                        lastState == SessionState.ConfirmingOffline ? "复查正常，校园网在线" :
                        lastState == SessionState.OutsideCampus ? "已接入校园有线网，认证在线" :
                        lastState.HasValue ? "校园网已恢复在线" : "校园网在线";
                    break;
                case SessionState.AwaitingSetup:
                    message = "校园网需要认证，等待保存账号";
                    break;
                case SessionState.ConfirmingOffline:
                    message = "检测到校园网认证离线，正在复查";
                    break;
                case SessionState.Reconnecting:
                    message = "已确认认证离线，开始自动重连";
                    break;
                case SessionState.LoginFailed:
                    message = "自动重连暂未成功，稍后重试";
                    break;
                case SessionState.LoginDeferred:
                    message = normalizedDetail == null
                        ? "认证暂被拒绝，等待退避重试"
                        : "认证暂被拒绝（" + normalizedDetail + "），等待退避重试";
                    break;
                case SessionState.LoginRejected:
                    message = normalizedDetail == null
                        ? "校园网拒绝认证，暂停自动重试"
                        : "校园网拒绝认证（" + normalizedDetail + "），暂停自动重试";
                    break;
                case SessionState.Reconnected:
                    message = "校园网自动重连成功";
                    break;
                case SessionState.CheckFailed:
                    message = "暂时无法检查校园网状态";
                    break;
                default:
                    throw new ArgumentOutOfRangeException("state");
            }
            lastState = state;
            lastDetail = normalizedDetail;
            if (message == null)
                return false;

            entries.Add(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "    " + message);
            Trim();
            Persist();
            return true;
        }

        internal void Clear()
        {
            entries.Clear();
            lastState = null;
            lastDetail = null;
            loaded = true;
            Persist();
        }

        private void Persist()
        {
            try
            {
                Load();
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string temporary = path + ".tmp";
                File.WriteAllLines(temporary, entries, Encoding.UTF8);
                if (File.Exists(path))
                    File.Replace(temporary, path, null);
                else
                    File.Move(temporary, path);
                StorageUnavailable = false;
            }
            catch (Exception error) when (IsStorageError(error))
            {
                StorageUnavailable = true;
            }
        }

        private void Load()
        {
            if (loaded)
                return;
            try
            {
                var lines = File.ReadAllLines(path, Encoding.UTF8);
                int insertAt = 0;
                foreach (string line in lines)
                {
                    if (!string.IsNullOrWhiteSpace(line))
                        entries.Insert(insertAt++, line);
                }
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            Trim();
            loaded = true;
        }

        private void Trim()
        {
            if (entries.Count > Capacity)
                entries.RemoveRange(0, entries.Count - Capacity);
        }

        private static bool IsStorageError(Exception error)
        {
            return error is IOException || error is UnauthorizedAccessException || error is SecurityException;
        }
    }

    internal sealed class NetworkLogForm : Form
    {
        private readonly TextBox history;
        private readonly Label summary;
        private readonly Label feedback;
        private NetworkLog currentLog;

        internal NetworkLogForm()
        {
            Text = "联网日志";
            Font = new Font("Microsoft YaHei UI", 9.5f);
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(640, 400);
            MinimumSize = new Size(520, 290);
            BackColor = Color.FromArgb(248, 250, 252);
            ForeColor = Color.FromArgb(30, 41, 59);

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(18, 14, 18, 14),
                ColumnCount = 1,
                RowCount = 3
            };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));

            var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            summary = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = Color.FromArgb(71, 85, 105),
                Margin = Padding.Empty
            };
            feedback = new Label
            {
                AutoSize = true,
                Anchor = AnchorStyles.Right,
                TextAlign = ContentAlignment.MiddleRight,
                ForeColor = Color.FromArgb(22, 101, 52),
                Margin = new Padding(8, 6, 0, 0)
            };
            header.Controls.Add(summary, 0, 0);
            header.Controls.Add(feedback, 1, 0);

            history = new TextBox
            {
                AccessibleName = "校园网历史事件",
                Multiline = true,
                ReadOnly = true,
                WordWrap = false,
                ScrollBars = ScrollBars.Both,
                Dock = DockStyle.Fill,
                BackColor = Color.White,
                ForeColor = Color.FromArgb(30, 41, 59),
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Microsoft YaHei UI", 9.5f),
                Margin = new Padding(0, 4, 0, 8)
            };

            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            var actions = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = Padding.Empty,
                Padding = new Padding(0, 4, 0, 0)
            };
            var refreshButton = MakeButton("刷新", 68);
            var copyButton = MakeButton("复制全部", 86);
            var openDirButton = MakeButton("打开目录", 86);
            var clearButton = MakeButton("清空日志", 86);
            actions.Controls.AddRange(new Control[] { refreshButton, copyButton, openDirButton, clearButton });

            var close = MakeButton("关闭", 84);
            close.Margin = new Padding(8, 4, 0, 0);

            refreshButton.Click += (sender, args) =>
            {
                if (currentLog != null)
                {
                    RefreshEntries(currentLog);
                    feedback.Text = "已刷新";
                }
            };
            copyButton.Click += (sender, args) =>
            {
                if (history.TextLength == 0)
                    return;
                try
                {
                    Clipboard.SetText(history.Text);
                    feedback.Text = "已复制到剪贴板";
                }
                catch (Exception)
                {
                    feedback.Text = "复制失败";
                }
            };
            openDirButton.Click += (sender, args) =>
            {
                if (currentLog == null)
                    return;
                try
                {
                    string directory = Path.GetDirectoryName(currentLog.FilePath);
                    if (!string.IsNullOrEmpty(directory))
                    {
                        Directory.CreateDirectory(directory);
                        Process.Start("explorer.exe", directory);
                    }
                }
                catch (Exception)
                {
                    feedback.Text = "无法打开日志目录";
                }
            };
            clearButton.Click += (sender, args) =>
            {
                if (currentLog == null || currentLog.Count == 0)
                    return;
                var answer = MessageBox.Show(this, "确定要清空所有联网日志记录吗？此操作不可撤销。", "清空日志",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
                if (answer == DialogResult.Yes)
                {
                    currentLog.Clear();
                    RefreshEntries(currentLog);
                    feedback.Text = "日志已清空";
                }
            };
            close.Click += (sender, args) => Close();

            footer.Controls.Add(actions, 0, 0);
            footer.Controls.Add(close, 1, 0);

            layout.Controls.Add(header, 0, 0);
            layout.Controls.Add(history, 0, 1);
            layout.Controls.Add(footer, 0, 2);
            Controls.Add(layout);
            CancelButton = close;
        }

        private static Button MakeButton(string text, int minWidth)
        {
            return new Button
            {
                Text = text,
                AutoSize = true,
                MinimumSize = new Size(minWidth, 30),
                Margin = new Padding(0, 0, 8, 0),
                UseVisualStyleBackColor = true,
                FlatStyle = FlatStyle.System
            };
        }

        internal void RefreshEntries(NetworkLog log)
        {
            currentLog = log;
            feedback.Text = "";
            if (log.StorageUnavailable)
            {
                summary.Text = "日志文件暂时无法读写 · 当前记录仍可查看（共 " + log.Count + " 条）";
                summary.ForeColor = Color.FromArgb(180, 83, 9);
            }
            else
            {
                summary.Text = "共 " + log.Count + " 条记录 · 最多保留 " + NetworkLog.Capacity + " 条 · 最新在上";
                summary.ForeColor = Color.FromArgb(71, 85, 105);
            }
            string[] lines = log.LatestFirst();
            history.Lines = lines.Length == 0 ? new[] { "暂无联网记录。" } : lines;
            history.SelectionStart = 0;
            history.ScrollToCaret();
        }
    }
}
