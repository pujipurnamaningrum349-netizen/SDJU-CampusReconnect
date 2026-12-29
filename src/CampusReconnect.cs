using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace CampusReconnect
{
    internal sealed class Settings
    {
        public string Account { get; set; }
        public string Password { get; set; }
        public int Carrier { get; set; }
        public bool Rejected { get; set; }
    }

    internal enum StatusTone
    {
        Idle,
        Online,
        Warning,
        Error
    }

    internal static class SettingsStore
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValue = "CampusReconnect.Drcom";
        internal static readonly string DirectoryPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CampusReconnect");
        private static readonly string FilePath = Path.Combine(DirectoryPath, "settings.bin");

        internal static Settings Load()
        {
            if (!File.Exists(FilePath))
                return null;
            byte[] data = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), null, DataProtectionScope.CurrentUser);
            try
            {
                return new JavaScriptSerializer().Deserialize<Settings>(Encoding.UTF8.GetString(data));
            }
            finally
            {
                Array.Clear(data, 0, data.Length);
            }
        }

        internal static void Save(Settings settings)
        {
            byte[] data = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(settings));
            try
            {
                Directory.CreateDirectory(DirectoryPath);
                string temporaryPath = FilePath + ".tmp";
                byte[] protectedData = ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser);
                File.WriteAllBytes(temporaryPath, protectedData);
                if (File.Exists(FilePath))
                    File.Replace(temporaryPath, FilePath, null);
                else
                    File.Move(temporaryPath, FilePath);
            }
            finally
            {
                Array.Clear(data, 0, data.Length);
            }
        }

        internal static bool StartsWithWindows()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
            {
                string value = key == null ? null : key.GetValue(RunValue) as string;
                return !string.IsNullOrEmpty(value);
            }
        }

        internal static bool StartupPointsToCurrentExecutable()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
            {
                string value = key == null ? null : key.GetValue(RunValue) as string;
                if (string.IsNullOrEmpty(value))
                    return false;
                string expected = "\"" + Application.ExecutablePath + "\" --background";
                return string.Equals(value.Trim(), expected, StringComparison.OrdinalIgnoreCase);
            }
        }

        internal static void SetStartup(bool enabled)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled)
                    key.SetValue(RunValue, "\"" + Application.ExecutablePath + "\" --background", RegistryValueKind.String);
                else
                    key.DeleteValue(RunValue, false);
            }
        }
    }

    internal static class TrayIconFactory
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr handle);

        internal static Icon CreateBadgedIcon(Icon baseIcon, Color dotColor)
        {
            const int size = 32;
            using (var bitmap = new Bitmap(size, size))
            {
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    graphics.Clear(Color.Transparent);
                    graphics.DrawIcon(baseIcon, new Rectangle(0, 0, size, size));

                    var outer = new Rectangle(size - 13, size - 13, 12, 12);
                    var inner = new Rectangle(size - 11, size - 11, 8, 8);
                    using (var border = new SolidBrush(Color.White))
                    using (var fill = new SolidBrush(dotColor))
                    {
                        graphics.FillEllipse(border, outer);
                        graphics.FillEllipse(fill, inner);
                    }
                }
                IntPtr handle = bitmap.GetHicon();
                try
                {
                    using (var temp = Icon.FromHandle(handle))
                        return (Icon)temp.Clone();
                }
                finally
                {
                    DestroyIcon(handle);
                }
            }
        }
    }

    internal static class Program
    {
        internal const string Title = "校园网自动重连";
        internal static readonly Uri PortalAddress = new Uri("http://10.100.10.130/");

        [STAThread]
        private static void Main(string[] args)
        {
            bool background = Array.IndexOf(args, "--background") >= 0;
            string identifier = @"Local\CampusReconnect." + WindowsIdentity.GetCurrent().User.Value;
            using (var openWindow = new EventWaitHandle(false, EventResetMode.AutoReset, identifier + ".Show"))
            {
                bool ownsInstance;
                using (var instance = new Mutex(true, identifier, out ownsInstance))
                {
                    if (!ownsInstance)
                    {
                        if (!background)
                            openWindow.Set();
                        return;
                    }
                    try
                    {
                        Application.EnableVisualStyles();
                        Application.SetCompatibleTextRenderingDefault(false);
                        using (var app = new TrayApp(openWindow, background))
                            Application.Run(app);
                    }
                    finally
                    {
                        instance.ReleaseMutex();
                    }
                }
            }
        }
    }

    internal sealed class TrayApp : ApplicationContext
    {
        private const int TrayTextLimit = 63;
        private const int PortalOutageThresholdChecks = 3;
        private const int PortalOutageThresholdMs = 1500;

        private sealed class ProgressAdapter : IProgress<SessionState>
        {
            private readonly Action<SessionState> report;

            internal ProgressAdapter(Action<SessionState> report)
            {
                this.report = report;
            }

            public void Report(SessionState value)
            {
                report(value);
            }
        }

        private readonly RegisteredWaitHandle activation;
        private readonly SynchronizationContext ui;
        private readonly SessionMonitor monitor = new SessionMonitor(
            new CampusPortal(Program.PortalAddress), CampusLink.Find);
        private readonly NetworkLog networkLog = new NetworkLog(Path.Combine(SettingsStore.DirectoryPath, "network.log"));
        private readonly System.Windows.Forms.Timer timer;
        private readonly Icon appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath)
            ?? (Icon)SystemIcons.Application.Clone();
        private readonly Icon onlineIcon;
        private readonly Icon warningIcon;
        private readonly Icon errorIcon;
        private readonly Icon idleIcon;
        private readonly NotifyIcon tray;
        private readonly ToolStripMenuItem stateItem;
        private readonly ToolStripMenuItem metaItem;
        private readonly ToolStripMenuItem pauseItem;
        private readonly ToolStripMenuItem checkItem;
        private readonly ProgressAdapter progressReporter;

        private Settings settings;
        private SettingsForm window;
        private NetworkLogForm logWindow;
        private CancellationTokenSource pending;
        private CancellationTokenSource activeProgressToken;
        private bool refreshLink;
        private DateTime lastOnlineCheck;
        private DateTime portalOutageSince;
        private bool portalOutageReported;
        private string lastDeferredReason;
        private string status = "正在检查校园网";
        private string detail = "";
        private StatusTone tone = StatusTone.Idle;
        private bool paused;
        private bool resetNeeded;
        private bool closing;
        private bool disposed;

        internal TrayApp(EventWaitHandle openWindow, bool background)
        {
            onlineIcon = TrayIconFactory.CreateBadgedIcon(appIcon, Color.FromArgb(22, 163, 74));
            warningIcon = TrayIconFactory.CreateBadgedIcon(appIcon, Color.FromArgb(217, 119, 6));
            errorIcon = TrayIconFactory.CreateBadgedIcon(appIcon, Color.FromArgb(220, 38, 38));
            idleIcon = TrayIconFactory.CreateBadgedIcon(appIcon, Color.FromArgb(100, 116, 139));

            try
            {
                settings = SettingsStore.Load();
            }
            catch (Exception)
            {
                status = "请重新保存校园网账号";
                detail = "无法读取本机保存的设置。";
                tone = StatusTone.Error;
            }

            var menu = new ContextMenuStrip();
            stateItem = new ToolStripMenuItem(status) { Enabled = false };
            metaItem = new ToolStripMenuItem("正在初始化…") { Enabled = false, Visible = false };
            checkItem = new ToolStripMenuItem("立即检查", null, (sender, args) => CheckNow());
            pauseItem = new ToolStripMenuItem("暂停守护", null, (sender, args) => TogglePause());
            menu.Items.AddRange(new ToolStripItem[] {
                stateItem,
                metaItem,
                new ToolStripSeparator(),
                new ToolStripMenuItem("设置", null, (sender, args) => ShowSettings()),
                new ToolStripMenuItem("联网日志", null, (sender, args) => ShowLog()),
                new ToolStripMenuItem("打开认证网页", null, (sender, args) => OpenPortalPage()),
                checkItem,
                pauseItem,
                new ToolStripSeparator(),
                new ToolStripMenuItem("退出程序", null, (sender, args) => ExitThread())
            });
            tray = new NotifyIcon
            {
                Icon = IconForTone(tone),
                Text = TruncateTrayText(Program.Title + " · " + status),
                ContextMenuStrip = menu,
                Visible = true
            };
            tray.DoubleClick += (sender, args) => ShowSettings();
            ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            progressReporter = new ProgressAdapter(state =>
            {
                var tokenSource = activeProgressToken;
                ui.Post(_ =>
                {
                    if (!closing && tokenSource != null && pending == tokenSource && !tokenSource.IsCancellationRequested)
                        ShowResult(state, settings);
                }, null);
            });
            activation = ThreadPool.RegisterWaitForSingleObject(openWindow, (state, timedOut) =>
                ui.Post(_ => { if (!closing) ShowSettings(); }, null), null, Timeout.Infinite, false);
            NetworkChange.NetworkAddressChanged += AddressChanged;
            SystemEvents.PowerModeChanged += PowerChanged;
            timer = new System.Windows.Forms.Timer();
            timer.Tick += (sender, args) =>
            {
                // Leave the regular heartbeat running. Other intervals are one-shot.
                if (timer.Interval != SessionMonitor.OnlineInterval)
                    timer.Stop();
                if (!closing && !paused && pending == null)
                    RunCheck();
            };
            Schedule(1);
            if (!background || settings == null)
                ShowSettings();
        }

        private void OpenPortalPage()
        {
            try
            {
                Process.Start(new ProcessStartInfo(Program.PortalAddress.AbsoluteUri) { UseShellExecute = true });
            }
            catch (Exception)
            {
                tray.ShowBalloonTip(4000, Program.Title, "无法打开默认浏览器，请手动访问 " + Program.PortalAddress.AbsoluteUri, ToolTipIcon.Warning);
            }
        }

        private void Schedule(int delay)
        {
            if (timer.Enabled && delay == SessionMonitor.OnlineInterval && timer.Interval == delay)
                return;
            timer.Stop();
            timer.Interval = Math.Max(1, delay);
            timer.Start();
        }

        private void PowerChanged(object sender, PowerModeChangedEventArgs args)
        {
            if (args.Mode == PowerModes.Resume)
                AddressChanged(sender, EventArgs.Empty);
        }

        private void AddressChanged(object sender, EventArgs args)
        {
            ui.Post(_ =>
            {
                // Coalesce event bursts without interrupting an in-flight login.
                if (closing || paused || refreshLink)
                    return;
                refreshLink = true;
                if (pending == null)
                    Schedule(100);
            }, null);
        }

        private void ShowSettings()
        {
            if (window == null || window.IsDisposed)
            {
                var form = new SettingsForm(settings, ApplySettings,
                    SettingsStore.StartsWithWindows, SettingsStore.SetStartup, ShowLog,
                    SettingsStore.StartupPointsToCurrentExecutable) { Icon = appIcon };
                form.FormClosed += (sender, args) =>
                {
                    window = null;
                    if (!closing && !form.KeepRunningOnClose)
                        ExitThread();
                };
                window = form;
            }
            string displayDetail = lastOnlineCheck == default(DateTime) ? detail : BuildOnlineDetail();
            window.SetStatus(status, displayDetail, tone);
            window.Show();
            window.WindowState = FormWindowState.Normal;
            window.Activate();
        }

        private void ShowLog()
        {
            if (logWindow == null || logWindow.IsDisposed)
            {
                logWindow = new NetworkLogForm { Icon = appIcon };
                logWindow.RefreshEntries(networkLog);
            }
            logWindow.Show();
            logWindow.WindowState = FormWindowState.Normal;
            logWindow.Activate();
        }

        private string ApplySettings(Settings updated)
        {
            try
            {
                SettingsStore.Save(updated);
            }
            catch (Exception)
            {
                return "无法保存到本机，请检查当前 Windows 用户的写入权限。";
            }

            settings = updated;
            paused = false;
            lastDeferredReason = null;
            portalOutageSince = default(DateTime);
            portalOutageReported = false;
            pauseItem.Text = "暂停守护";
            checkItem.Enabled = true;
            resetNeeded = true;
            if (pending != null)
                pending.Cancel();
            SetStatus("已保存，正在检查校园网", "", StatusTone.Warning);
            CheckNow();

            return null;
        }

        private void CheckNow()
        {
            if (!paused && pending == null)
            {
                refreshLink = true;
                Schedule(1);
            }
        }

        private void TogglePause()
        {
            paused = !paused;
            pauseItem.Text = paused ? "恢复守护" : "暂停守护";
            checkItem.Enabled = !paused;
            if (paused)
            {
                timer.Stop();
                if (pending != null)
                    pending.Cancel();
                portalOutageSince = default(DateTime);
                portalOutageReported = false;
                SetStatus("守护已暂停", "可从任务栏托盘恢复。", StatusTone.Idle);
            }
            else
            {
                resetNeeded = true;
                lastDeferredReason = null;
                SetStatus("正在检查校园网", "", StatusTone.Warning);
                CheckNow();
            }
        }

        private async void RunCheck()
        {
            var work = new CancellationTokenSource();
            pending = work;
            activeProgressToken = work;
            var current = settings;
            int delay = 30000;
            if (resetNeeded)
            {
                monitor.Reset();
                resetNeeded = false;
            }
            else if (refreshLink)
                monitor.InvalidateLink();
            refreshLink = false;
            try
            {
                var result = await Task.Run(() => monitor.Check(current, work.Token, progressReporter));
                if (closing || work.IsCancellationRequested)
                    return;
                delay = monitor.MillisecondsUntilCheck;
                ShowResult(result, current);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception)
            {
                if (!closing && !work.IsCancellationRequested)
                    ShowResult(SessionState.CheckFailed, current);
            }
            finally
            {
                if (pending == work)
                    pending = null;
                if (activeProgressToken == work)
                    activeProgressToken = null;
                work.Dispose();
                if (!closing && !paused)
                    Schedule(resetNeeded || refreshLink ? 1 : delay);
            }
        }

        private void ShowResult(SessionState state, Settings current)
        {
            if (state == SessionState.PortalUnavailable)
            {
                if (portalOutageSince == default(DateTime))
                    portalOutageSince = DateTime.Now;
                bool sustained = monitor.ConsecutivePortalFailures >= PortalOutageThresholdChecks
                    || (DateTime.Now - portalOutageSince).TotalMilliseconds >= PortalOutageThresholdMs;
                // Ignore brief single-probe hiccups so periodic Dr.COM jitter does not flood the log.
                if (!sustained && !portalOutageReported)
                    return;
                portalOutageReported = true;
            }
            else
            {
                portalOutageSince = default(DateTime);
                portalOutageReported = false;
            }

            // Retain the exact check time without formatting strings or updating hidden controls.
            if (state == SessionState.Online && lastOnlineCheck != default(DateTime)
                && (window == null || !window.Visible))
            {
                lastOnlineCheck = DateTime.Now;
                return;
            }

            string logDetail = (state == SessionState.LoginDeferred || state == SessionState.LoginRejected)
                ? monitor.LastRejectReason : null;
            if (networkLog.Record(state, logDetail) && logWindow != null && !logWindow.IsDisposed)
                logWindow.RefreshEntries(networkLog);

            string checkedAt = "检查于 " + DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            switch (state)
            {
                case SessionState.OutsideCampus:
                    lastDeferredReason = null;
                    SetStatus("未检测到校园有线网 · 待机", "接回校园有线网后自动恢复守护。", StatusTone.Idle);
                    break;
                case SessionState.PortalUnavailable:
                    SetStatus("暂时无法连接认证页", "认证页恢复响应后会继续检查。", StatusTone.Warning);
                    break;
                case SessionState.AwaitingSetup:
                    SetStatus("校园网需要登录", "保存账号后即可自动重连。", StatusTone.Warning);
                    break;
                case SessionState.Online:
                    lastDeferredReason = null;
                    if (current == null)
                    {
                        SetStatus("校园网已认证", "保存账号后开始守护。", StatusTone.Online);
                    }
                    else if (current.Rejected)
                    {
                        SetStatus("校园网在线（自动重试已暂停）", "上次认证被拒绝，请重新保存设置。", StatusTone.Warning);
                    }
                    else
                    {
                        lastOnlineCheck = DateTime.Now;
                        SetStatus("校园网在线 · 守护中", BuildOnlineDetail(), StatusTone.Online, true);
                    }
                    break;
                case SessionState.ConfirmingOffline:
                    SetStatus("校园网认证疑似掉线", "正在复查，确认后自动重连。", StatusTone.Warning);
                    break;
                case SessionState.Reconnecting:
                    SetStatus("正在自动重连", "等待校园网确认登录结果。", StatusTone.Warning);
                    break;
                case SessionState.LoginFailed:
                case SessionState.RetryPending:
                    if (!string.IsNullOrEmpty(monitor.LastRejectReason))
                    {
                        string retryHint = monitor.NextRetryAt.HasValue
                            ? " · " + monitor.NextRetryAt.Value.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " 重试"
                            : "";
                        SetStatus("认证暂被拒绝 · 等待重试", monitor.LastRejectReason + retryHint, StatusTone.Warning);
                    }
                    else
                    {
                        string retryHint = monitor.NextRetryAt.HasValue
                            ? "将于 " + monitor.NextRetryAt.Value.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " 自动重试。"
                            : "重试间隔会逐步延长，最长约 5 分钟。";
                        SetStatus("等待重试认证", retryHint, StatusTone.Warning);
                    }
                    break;
                case SessionState.LoginDeferred:
                    string reason = monitor.LastRejectReason ?? "认证服务器暂未允许登录";
                    string nextTry = monitor.NextRetryAt.HasValue
                        ? " · " + monitor.NextRetryAt.Value.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " 自动重试"
                        : " · 将自动退避重试";
                    SetStatus("认证暂被拒绝 · 等待重试", reason + nextTry, StatusTone.Warning);
                    if (!string.Equals(lastDeferredReason, reason, StringComparison.Ordinal))
                    {
                        lastDeferredReason = reason;
                        tray.ShowBalloonTip(4000, Program.Title, "暂未登录：" + reason + "，程序会在后台自动退避重试。", ToolTipIcon.Info);
                    }
                    break;
                case SessionState.LoginRejected:
                    string rejectReason = monitor.LastRejectReason ?? "请检查账号、密码和运营商。";
                    if (current != null && !current.Rejected)
                    {
                        current.Rejected = true;
                        try { SettingsStore.Save(current); }
                        catch (Exception) { }
                        tray.ShowBalloonTip(5000, Program.Title, "校园网拒绝登录：" + rejectReason, ToolTipIcon.Warning);
                    }
                    SetStatus("认证被拒绝 · 已暂停重试", rejectReason, StatusTone.Error);
                    break;
                case SessionState.Reconnected:
                    lastDeferredReason = null;
                    lastOnlineCheck = DateTime.Now;
                    SetStatus("校园网已自动重连", BuildOnlineDetail() + "（" + checkedAt + "）", StatusTone.Online, true);
                    break;
                case SessionState.CheckFailed:
                    SetStatus("暂时无法检查校园网状态", "30 秒后自动重试。", StatusTone.Error);
                    break;
            }
        }

        private string BuildOnlineDetail()
        {
            var session = monitor.LastSession;
            var builder = new StringBuilder();
            if (session != null)
            {
                if (!string.IsNullOrEmpty(session.ClientIp))
                    builder.Append("IP ").Append(session.ClientIp);
                if (session.SessionSeconds >= 0)
                {
                    if (builder.Length > 0) builder.Append(" · ");
                    builder.Append("在线 ").Append(FormatDuration(session.SessionSeconds));
                }
                if (session.HasBalance)
                {
                    if (builder.Length > 0) builder.Append(" · ");
                    builder.Append("余额 ¥").Append(session.BalanceYuan.ToString("0.00", CultureInfo.InvariantCulture));
                }
            }
            if (monitor.ReconnectCount > 0)
            {
                if (builder.Length > 0) builder.Append(" · ");
                builder.Append("已重连 ").Append(monitor.ReconnectCount).Append(" 次");
            }
            if (builder.Length == 0)
                builder.Append("检查于 ").Append((lastOnlineCheck == default(DateTime) ? DateTime.Now : lastOnlineCheck).ToString("HH:mm:ss", CultureInfo.InvariantCulture));
            return builder.ToString();
        }

        private static string FormatDuration(long seconds)
        {
            if (seconds < 60)
                return seconds.ToString(CultureInfo.InvariantCulture) + " 秒";
            long minutes = seconds / 60;
            if (minutes < 60)
                return minutes.ToString(CultureInfo.InvariantCulture) + " 分钟";
            long hours = minutes / 60;
            long remMinutes = minutes % 60;
            if (remMinutes == 0)
                return hours.ToString(CultureInfo.InvariantCulture) + " 小时";
            return hours.ToString(CultureInfo.InvariantCulture) + " 小时 " + remMinutes.ToString(CultureInfo.InvariantCulture) + " 分";
        }

        private Icon IconForTone(StatusTone value)
        {
            switch (value)
            {
                case StatusTone.Online:
                    return onlineIcon;
                case StatusTone.Warning:
                    return warningIcon;
                case StatusTone.Error:
                    return errorIcon;
                default:
                    return idleIcon;
            }
        }

        private static string TruncateTrayText(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= TrayTextLimit)
                return text ?? "";
            return text.Substring(0, TrayTextLimit - 1) + "…";
        }

        private void SetStatus(string value, string description, StatusTone newTone, bool preserveOnlineTimestamp = false)
        {
            if (!preserveOnlineTimestamp)
                lastOnlineCheck = default(DateTime);
            bool statusChanged = status != value || stateItem.Text != value;
            bool toneChanged = tone != newTone;
            status = value;
            detail = description;
            tone = newTone;

            if (statusChanged)
            {
                stateItem.Text = value;
                tray.Text = TruncateTrayText(Program.Title + " · " + value);
            }
            if (toneChanged)
                tray.Icon = IconForTone(newTone);

            if (!string.IsNullOrEmpty(description))
            {
                metaItem.Text = description;
                metaItem.Visible = true;
            }
            else
            {
                metaItem.Visible = false;
            }

            if (window != null && !window.IsDisposed)
                window.SetStatus(value, description, newTone);
        }

        protected override void ExitThreadCore()
        {
            closing = true;
            timer.Stop();
            if (pending != null)
                pending.Cancel();
            if (window != null && !window.IsDisposed)
                window.Close();
            if (logWindow != null && !logWindow.IsDisposed)
                logWindow.Close();
            tray.Visible = false;
            base.ExitThreadCore();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !disposed)
            {
                closing = true;
                disposed = true;
                NetworkChange.NetworkAddressChanged -= AddressChanged;
                SystemEvents.PowerModeChanged -= PowerChanged;
                activation.Unregister(null);
                timer.Dispose();
                tray.ContextMenuStrip.Dispose();
                tray.Dispose();
                onlineIcon.Dispose();
                warningIcon.Dispose();
                errorIcon.Dispose();
                idleIcon.Dispose();
                appIcon.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class SettingsForm : Form
    {
        private static readonly Color PageBackground = Color.FromArgb(248, 250, 252);
        private static readonly Color CardBorder = Color.FromArgb(226, 232, 240);
        private static readonly Color PrimaryBlue = Color.FromArgb(30, 102, 208);
        private static readonly Color PrimaryBlueHover = Color.FromArgb(21, 82, 174);
        private static readonly Color TextPrimary = Color.FromArgb(15, 23, 42);
        private static readonly Color TextSecondary = Color.FromArgb(100, 116, 139);

        private readonly Panel statusCard;
        private readonly Panel statusAccent;
        private readonly Label status;
        private readonly Label detail;
        private readonly Label feedback;
        private readonly TextBox account;
        private readonly TextBox password;
        private readonly Button passwordVisibility;
        private readonly ComboBox carrier;
        private readonly Label startupState;
        private readonly Button startupToggle;
        private readonly Func<Settings, string> save;
        private readonly Action<bool> setStartup;
        private readonly Func<bool> startupPathValid;
        private readonly string savedPassword;
        private bool startsWithWindows;

        internal bool KeepRunningOnClose { get; private set; }

        internal SettingsForm(Settings settings, Func<Settings, string> save,
            Func<bool> readStartup, Action<bool> setStartup, Action showLog,
            Func<bool> startupPathValid = null)
        {
            this.save = save;
            this.setStartup = setStartup;
            this.startupPathValid = startupPathValid;
            savedPassword = settings == null ? "" : settings.Password;
            Text = Program.Title;
            Font = new Font("Microsoft YaHei UI", 9.5f);
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(544, 476);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            BackColor = PageBackground;
            ForeColor = TextPrimary;

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 6,
                Padding = new Padding(22, 18, 22, 16)
            };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 58)); // Header
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 74)); // Status card
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 212)); // Form card
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26)); // Feedback
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26)); // Close hint
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42)); // Footer buttons
            Controls.Add(layout);

            // Header
            var header = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 6) };
            var subtitle = new Label
            {
                Text = "上海电机学院专用  ·  认证地址 " + Program.PortalAddress.Host + "  ·  校园有线网络",
                Dock = DockStyle.Bottom,
                Height = 22,
                ForeColor = TextSecondary,
                TextAlign = ContentAlignment.MiddleLeft
            };
            var heading = new Label
            {
                Text = Program.Title,
                Font = new Font(Font.FontFamily, 16.5f, FontStyle.Bold),
                Dock = DockStyle.Fill,
                ForeColor = TextPrimary,
                TextAlign = ContentAlignment.MiddleLeft
            };
            header.Controls.Add(heading);
            header.Controls.Add(subtitle);
            layout.Controls.Add(header, 0, 0);

            // Status card with semantic left accent bar
            statusCard = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(241, 245, 249),
                Margin = new Padding(0, 0, 0, 10)
            };
            statusCard.Paint += DrawCardBorder;
            statusAccent = new Panel
            {
                Dock = DockStyle.Left,
                Width = 4,
                BackColor = TextSecondary
            };
            var statusContent = new Panel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(14, 9, 12, 8)
            };
            detail = new Label
            {
                Text = "",
                Dock = DockStyle.Bottom,
                Height = 22,
                ForeColor = Color.FromArgb(71, 85, 105),
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true
            };
            status = new Label
            {
                Text = "",
                Font = new Font(Font.FontFamily, 10.5f, FontStyle.Bold),
                Dock = DockStyle.Fill,
                ForeColor = TextPrimary,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true
            };
            statusContent.Controls.Add(status);
            statusContent.Controls.Add(detail);
            statusCard.Controls.Add(statusContent);
            statusCard.Controls.Add(statusAccent);
            layout.Controls.Add(statusCard, 0, 1);

            // Form card
            var formCard = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = Color.White,
                Margin = new Padding(0, 0, 0, 6),
                Padding = new Padding(16, 12, 16, 10)
            };
            formCard.Paint += DrawCardBorder;

            var fields = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 5,
                Margin = Padding.Empty
            };
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 94));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int height in new[] { 40, 40, 40, 38, 26 })
                fields.RowStyles.Add(new RowStyle(SizeType.Absolute, height));

            account = new TextBox { AccessibleName = "校园网账号", MaxLength = 128 };
            account.Text = settings == null ? "" : settings.Account;
            password = new TextBox
            {
                AccessibleName = "校园网密码",
                UseSystemPasswordChar = true,
                MaxLength = 128,
                Text = savedPassword
            };
            passwordVisibility = new Button
            {
                Text = "显示",
                AccessibleName = "显示密码",
                UseVisualStyleBackColor = true,
                FlatStyle = FlatStyle.System
            };
            passwordVisibility.Click += (sender, args) =>
            {
                bool reveal = password.UseSystemPasswordChar;
                password.UseSystemPasswordChar = !reveal;
                passwordVisibility.Text = reveal ? "隐藏" : "显示";
                passwordVisibility.AccessibleName = reveal ? "隐藏密码" : "显示密码";
            };
            carrier = new ComboBox { AccessibleName = "运营商", DropDownStyle = ComboBoxStyle.DropDownList };
            carrier.Items.AddRange(new object[] { "校园内网", "中国联通", "中国移动" });
            carrier.SelectedIndex = settings != null && settings.Carrier >= 0 && settings.Carrier <= 2 ? settings.Carrier : -1;

            AddField(fields, "账号 (&A)", account, 0);
            AddFieldWithButton(fields, "密码 (&P)", password, passwordVisibility, 1, 74);
            AddField(fields, "运营商 (&N)", carrier, 2);

            startupState = TextLabel("");
            startupState.AccessibleName = "开机自启状态";
            startupState.ForeColor = Color.FromArgb(51, 65, 85);
            startupToggle = new Button
            {
                UseVisualStyleBackColor = true,
                AccessibleName = "开机自启开关",
                FlatStyle = FlatStyle.System
            };
            AddFieldWithButton(fields, "开机自启 (&S)", startupState, startupToggle, 3, 100);
            try
            {
                bool enabled = readStartup();
                bool pathMismatch = enabled && startupPathValid != null && !startupPathValid();
                SetStartupState(enabled, pathMismatch);
            }
            catch (Exception)
            {
                startupState.Text = "无法读取 Windows 自启设置";
                startupToggle.Text = "自启不可用";
                startupToggle.Enabled = false;
            }
            startupToggle.Click += (sender, args) => ToggleStartup();

            var securityNote = TextLabel(settings == null
                ? "密码由当前 Windows 用户 DPAPI 加密保存，不会明文落盘。"
                : "密码留空会沿用已保存的密码，修改后点击保存并运行。");
            securityNote.ForeColor = TextSecondary;
            securityNote.Font = new Font(Font.FontFamily, 8.75f);
            fields.Controls.Add(securityNote, 0, 4);
            fields.SetColumnSpan(securityNote, 2);

            formCard.Controls.Add(fields);
            layout.Controls.Add(formCard, 0, 2);

            // Feedback row
            feedback = TextLabel("");
            feedback.AccessibleName = "设置反馈";
            feedback.ForeColor = Color.FromArgb(220, 38, 38);
            layout.Controls.Add(feedback, 0, 3);

            // Hint row
            var hint = TextLabel("收起到托盘后继续后台守护；关闭窗口会退出程序。");
            hint.ForeColor = TextSecondary;
            hint.Font = new Font(Font.FontFamily, 8.75f);
            layout.Controls.Add(hint, 0, 4);

            // Footer buttons
            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft,
                Margin = Padding.Empty,
                Padding = new Padding(0, 4, 0, 0)
            };
            var log = new Button
            {
                Text = "联网日志",
                AutoSize = true,
                MinimumSize = new Size(92, 32),
                Margin = new Padding(0, 4, 0, 0),
                UseVisualStyleBackColor = true,
                FlatStyle = FlatStyle.System
            };
            var apply = new Button
            {
                Text = "保存并运行",
                AutoSize = true,
                MinimumSize = new Size(108, 32),
                Margin = Padding.Empty,
                FlatStyle = FlatStyle.Flat,
                BackColor = PrimaryBlue,
                ForeColor = Color.White,
                Cursor = Cursors.Hand
            };
            apply.FlatAppearance.BorderSize = 0;
            apply.FlatAppearance.MouseOverBackColor = PrimaryBlueHover;
            var minimize = new Button
            {
                Text = "收起到托盘",
                AutoSize = true,
                MinimumSize = new Size(104, 32),
                Margin = new Padding(0, 0, 8, 0),
                UseVisualStyleBackColor = true,
                FlatStyle = FlatStyle.System
            };
            var close = new Button
            {
                Text = "关闭并退出",
                AutoSize = true,
                MinimumSize = new Size(100, 32),
                Margin = new Padding(0, 0, 8, 0),
                UseVisualStyleBackColor = true,
                FlatStyle = FlatStyle.System
            };
            log.Click += (sender, args) => showLog();
            apply.Click += (sender, args) => SaveInput();
            minimize.Click += (sender, args) =>
            {
                if (!password.UseSystemPasswordChar)
                    passwordVisibility.PerformClick();
                Hide();
            };
            close.Click += (sender, args) => Close();
            buttons.Controls.Add(apply);
            buttons.Controls.Add(minimize);
            buttons.Controls.Add(close);
            footer.Controls.Add(log, 0, 0);
            footer.Controls.Add(buttons, 1, 0);
            layout.Controls.Add(footer, 0, 5);

            AcceptButton = apply;
            CancelButton = minimize;
        }

        private static void DrawCardBorder(object sender, PaintEventArgs e)
        {
            var panel = (Panel)sender;
            using (var pen = new Pen(CardBorder, 1))
                e.Graphics.DrawRectangle(pen, 0, 0, panel.Width - 1, panel.Height - 1);
        }

        internal void SetStatus(string title, string description)
        {
            SetStatus(title, description, StatusTone.Idle);
        }

        internal void SetStatus(string title, string description, StatusTone tone)
        {
            status.Text = title;
            detail.Text = description;
            switch (tone)
            {
                case StatusTone.Online:
                    statusCard.BackColor = Color.FromArgb(240, 253, 244);
                    statusAccent.BackColor = Color.FromArgb(22, 163, 74);
                    status.ForeColor = Color.FromArgb(20, 83, 45);
                    break;
                case StatusTone.Warning:
                    statusCard.BackColor = Color.FromArgb(255, 251, 235);
                    statusAccent.BackColor = Color.FromArgb(217, 119, 6);
                    status.ForeColor = Color.FromArgb(120, 53, 15);
                    break;
                case StatusTone.Error:
                    statusCard.BackColor = Color.FromArgb(254, 242, 242);
                    statusAccent.BackColor = Color.FromArgb(220, 38, 38);
                    status.ForeColor = Color.FromArgb(127, 29, 29);
                    break;
                default:
                    statusCard.BackColor = Color.FromArgb(241, 245, 249);
                    statusAccent.BackColor = Color.FromArgb(100, 116, 139);
                    status.ForeColor = TextPrimary;
                    break;
            }
            statusCard.Invalidate();
        }

        private void SetStartupState(bool enabled, bool pathMismatch = false)
        {
            startsWithWindows = enabled;
            if (!enabled)
            {
                startupState.Text = "已关闭";
                startupState.ForeColor = Color.FromArgb(51, 65, 85);
                startupToggle.Text = "开启自启";
            }
            else if (pathMismatch)
            {
                startupState.Text = "已开启 · 但启动路径已过期";
                startupState.ForeColor = Color.FromArgb(180, 83, 9);
                startupToggle.Text = "更新路径";
            }
            else
            {
                startupState.Text = "已开启 · 登录 Windows 后运行";
                startupState.ForeColor = Color.FromArgb(22, 101, 52);
                startupToggle.Text = "关闭自启";
            }
        }

        private void ToggleStartup()
        {
            feedback.Text = "";
            try
            {
                if (startsWithWindows && startupPathValid != null && !startupPathValid())
                {
                    setStartup(true);
                    SetStartupState(true, false);
                    return;
                }
                bool enabled = !startsWithWindows;
                setStartup(enabled);
                SetStartupState(enabled, false);
            }
            catch (Exception)
            {
                feedback.Text = "Windows 未允许修改开机自启。";
            }
        }

        private void SaveInput()
        {
            string name = account.Text.Trim();
            string secret = password.Text.Length > 0 ? password.Text : savedPassword;
            feedback.Text = "";
            if (name.Length == 0)
            {
                feedback.Text = "请输入校园网账号。";
                account.Focus();
                return;
            }
            if (string.IsNullOrEmpty(secret))
            {
                feedback.Text = "请输入校园网密码。";
                password.Focus();
                return;
            }
            if (carrier.SelectedIndex < 0)
            {
                feedback.Text = "请选择登录网页上使用的运营商。";
                carrier.Focus();
                return;
            }

            string failure = save(new Settings { Account = name, Password = secret, Carrier = carrier.SelectedIndex });
            if (failure != null)
            {
                feedback.Text = failure;
                return;
            }
            KeepRunningOnClose = true;
            Close();
        }

        private static Label TextLabel(string text)
        {
            return new Label
            {
                Text = text,
                TextAlign = ContentAlignment.MiddleLeft,
                Dock = DockStyle.Fill,
                Margin = Padding.Empty
            };
        }

        private static void AddField(TableLayoutPanel layout, string name, Control control, int row)
        {
            layout.Controls.Add(TextLabel(name), 0, row);
            control.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            control.Margin = new Padding(0);
            layout.Controls.Add(control, 1, row);
        }

        private static void AddFieldWithButton(TableLayoutPanel layout, string name,
            Control control, Button button, int row, int buttonWidth)
        {
            var field = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                Margin = Padding.Empty
            };
            field.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            field.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, buttonWidth));
            if (control.Dock == DockStyle.None)
                control.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            control.Margin = Padding.Empty;
            control.TabIndex = 0;
            button.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            button.Height = 28;
            button.Margin = new Padding(8, 0, 0, 0);
            button.TabIndex = 1;
            field.Controls.Add(control, 0, 0);
            field.Controls.Add(button, 1, 0);
            layout.Controls.Add(TextLabel(name), 0, row);
            layout.Controls.Add(field, 1, row);
        }
    }
}
