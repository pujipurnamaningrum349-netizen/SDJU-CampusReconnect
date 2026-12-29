using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using CampusReconnect;

internal static class SmokeTest
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            Run(args);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.GetType().FullName);
            try { Console.Error.WriteLine(error.Message); } catch { }
            if (error.InnerException != null)
                Console.Error.WriteLine(error.InnerException.GetType().FullName);
            return 1;
        }
    }

    private static void Run(string[] args)
    {
        if (args[0] == "--live")
        {
            IPAddress link = CampusLink.Find();
            if (link == null)
                throw new Exception("Campus Ethernet adapter not detected.");
            Console.WriteLine(new CampusPortal(Program.PortalAddress).IsOnline(link, CancellationToken.None)
                ? "Live campus status: online" : "Live campus status: offline");
            return;
        }
        if (args[0] == "--render")
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var sample = new Settings { Account = "用户", Password = "dummy_password", Carrier = 1 };
            bool startsWithWindows = false;
            int saves = 0;
            int logOpens = 0;
            using (var appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath))
            using (var form = new SettingsForm(sample, settings => { saves++; return null; },
                () => startsWithWindows, enabled => startsWithWindows = enabled, () => logOpens++))
            {
                if (appIcon == null)
                    throw new Exception("The executable icon could not be extracted.");
                form.Icon = appIcon;
                form.SetStatus("校园网在线 · 守护中", "IP 172.29.223.123 · 在线 28 分钟", StatusTone.Online);
                form.Show();
                Application.DoEvents();
                var password = FindControl<TextBox>(form, "校园网密码");
                var button = FindControl<Button>(form, "显示密码");
                if (password == null || button == null || !password.UseSystemPasswordChar
                    || password.Text != sample.Password || password.Bounds.Right > button.Bounds.Left)
                    throw new Exception("Saved password must start masked in a separate field.");
                button.PerformClick();
                if (password.UseSystemPasswordChar || password.Text != sample.Password || button.AccessibleName != "隐藏密码")
                    throw new Exception("The password could not be revealed.");
                button.PerformClick();
                if (!password.UseSystemPasswordChar || button.AccessibleName != "显示密码")
                    throw new Exception("The password could not be masked again.");
                var startupButton = FindControl<Button>(form, "开机自启开关");
                var startupState = FindControl<Label>(form, "开机自启状态");
                if (startupButton == null || startupState == null || startupButton.Text != "开启自启")
                    throw new Exception("The startup control must reflect its initial state.");
                startupButton.PerformClick();
                if (!startsWithWindows || !startupState.Text.StartsWith("已开启") || startupButton.Text != "关闭自启")
                    throw new Exception("The startup control did not enable startup.");
                startupButton.PerformClick();
                if (startsWithWindows || startupState.Text != "已关闭" || saves != 0)
                    throw new Exception("The startup control must toggle independently of account settings.");
                var account = FindControl<TextBox>(form, "校园网账号");
                if (account != null)
                {
                    account.SelectionLength = 0;
                    account.SelectionStart = account.TextLength;
                }
                form.ActiveControl = null;
                Application.DoEvents();
                using (var image = new Bitmap(form.Width, form.Height))
                {
                    form.DrawToBitmap(image, new Rectangle(0, 0, image.Width, image.Height));
                    image.Save(args[1]);
                }
                FindButton(form, "联网日志").PerformClick();
                if (logOpens != 1)
                    throw new Exception("The network log button did not open the log.");
                button.PerformClick();
                FindButton(form, "收起到托盘").PerformClick();
                if (form.Visible || form.IsDisposed || !password.UseSystemPasswordChar)
                    throw new Exception("Minimizing must hide the settings window and remask the password.");
                form.Show();
                FindButton(form, "关闭并退出").PerformClick();
                if (!form.IsDisposed || form.KeepRunningOnClose || saves != 0)
                    throw new Exception("Closing settings must exit without saving.");
            }
            using (var form = new SettingsForm(sample, settings => { saves++; return null; },
                () => startsWithWindows, enabled => startsWithWindows = enabled, () => { }))
            {
                form.Show();
                FindButton(form, "保存并运行").PerformClick();
                if (!form.IsDisposed || !form.KeepRunningOnClose || saves != 1)
                    throw new Exception("Saving must apply settings and leave the tray app running.");
            }
            using (var appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath))
                TestLog(args[2], appIcon);
            Console.WriteLine("Settings actions and persistent network log passed.");
            return;
        }

        IPAddress source = null;
        int scans = 0;
        var monitor = new SessionMonitor(new CampusPortal(new Uri(args[0])), () => { scans++; return source; });
        var config = new Settings { Account = "demo+name@example", Password = "test&+=#%汉", Carrier = 2 };
        var serializer = new JavaScriptSerializer();
        byte[] plain = Encoding.UTF8.GetBytes(serializer.Serialize(config));
        byte[] protectedData = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
        config = serializer.Deserialize<Settings>(Encoding.UTF8.GetString(
            ProtectedData.Unprotect(protectedData, null, DataProtectionScope.CurrentUser)));
        if (config.Carrier != 2 || config.Password != "test&+=#%汉")
            throw new Exception("Local protection round-trip failed.");

        Expect(monitor, config, SessionState.OutsideCampus);
        if (monitor.MillisecondsUntilCheck != 400)
            throw new Exception("Allow time for DHCP after a link change.");
        Expect(monitor, config, SessionState.OutsideCampus);
        Expect(monitor, config, SessionState.OutsideCampus);
        if (monitor.MillisecondsUntilCheck < 5000)
            throw new Exception("Idle fallback should be infrequent.");
        Expect(monitor, config, SessionState.OutsideCampus);
        source = IPAddress.Loopback;
        Expect(monitor, null, SessionState.AwaitingSetup);
        Expect(monitor, config, SessionState.Online);
        if (monitor.MillisecondsUntilCheck != 500)
            throw new Exception("Unexpected online interval.");
        int beforeDrop = scans;
        Thread.Sleep(monitor.MillisecondsUntilCheck);
        Expect(monitor, config, SessionState.Reconnected, true);
        if (scans != beforeDrop + 1)
            throw new Exception("The campus adapter must be checked again before authentication.");
        source = null;
        monitor.InvalidateLink();
        Expect(monitor, config, SessionState.OutsideCampus);
        source = IPAddress.Loopback;
        Expect(monitor, config, SessionState.Reconnected, true);
        Expect(monitor, config, SessionState.Online, true);
        Expect(monitor, config, SessionState.PortalUnavailable);
        if (monitor.MillisecondsUntilCheck != 80)
            throw new Exception("The first portal failure should trigger a prompt recheck.");
        Expect(monitor, config, SessionState.LoginRejected, true);
        config.Rejected = true;
        Expect(monitor, config, SessionState.LoginRejected);
        Expect(monitor, config, SessionState.Online);
        config.Rejected = false;
        Expect(monitor, config, SessionState.LoginFailed, true);
        Expect(monitor, config, SessionState.RetryPending);
        monitor.InvalidateLink();
        Expect(monitor, config, SessionState.RetryPending, true);
        Thread.Sleep(5100);
        Expect(monitor, config, SessionState.Reconnected);
        Expect(monitor, config, SessionState.LoginFailed, true);
        source = null;
        Expect(monitor, config, SessionState.OutsideCampus);
        Expect(monitor, config, SessionState.OutsideCampus);
        source = IPAddress.Loopback;
        Expect(monitor, config, SessionState.Reconnected, true);
        foreach (int delay in new[] { 80, 350, 750, 1500, 3000, 6000, 10000, 10000 })
        {
            Expect(monitor, config, SessionState.PortalUnavailable);
            if (monitor.MillisecondsUntilCheck != delay)
                throw new Exception("Portal backoff incorrect.");
        }
        Expect(monitor, config, SessionState.Online);
        var timeout = System.Diagnostics.Stopwatch.StartNew();
        Expect(monitor, config, SessionState.PortalUnavailable);
        if (timeout.ElapsedMilliseconds > 600 || monitor.MillisecondsUntilCheck != 80)
            throw new Exception("Backoff must reset when the portal recovers.");
        Console.WriteLine("Unresponsive portal detected after {0} ms.", timeout.ElapsedMilliseconds);
        Expect(monitor, config, SessionState.Online);
        using (var cancelOnDrop = new CancellationTokenSource())
        {
            var progress = new LoginProgress { CancelOnDrop = cancelOnDrop };
            try { monitor.Check(config, cancelOnDrop.Token, progress); throw new Exception("Cancellation ignored."); }
            catch (OperationCanceledException) { }
            if (progress.Attempts != 0 || progress.Confirmations != 1)
                throw new Exception("Pause during confirmation must block login.");
            monitor.Reset();
        }
        TestReconnectTime(monitor, config);
        TestRejectionClassification(monitor, config);
        using (var stop = new CancellationTokenSource())
        {
            stop.Cancel();
            try { monitor.Check(config, stop.Token); throw new Exception("Cancellation ignored."); }
            catch (OperationCanceledException) { }
        }
        Console.WriteLine("Mock portal state transitions and local encryption passed.");
    }

    private static void TestReconnectTime(SessionMonitor monitor, Settings config)
    {
        var samples = new long[10];
        for (int i = 0; i < samples.Length; i++)
        {
            Expect(monitor, config, SessionState.Online);
            // Drop immediately after a good check, so the entire polling interval counts.
            var watch = System.Diagnostics.Stopwatch.StartNew();
            using (var timer = new System.Windows.Forms.Timer { Interval = monitor.MillisecondsUntilCheck })
            {
                timer.Tick += (sender, args) => { timer.Stop(); Application.ExitThread(); };
                timer.Start();
                Application.Run();
            }
            System.Threading.Tasks.Task.Run(() => Expect(monitor, config, SessionState.Reconnected, true))
                .GetAwaiter().GetResult();
            samples[i] = watch.ElapsedMilliseconds;
        }
        Console.WriteLine("Delayed portal, ms: {0}; mean {1:F0}, max {2}",
            string.Join(", ", samples), samples.Average(), samples.Max());
        if (samples.Max() >= 1000)
            throw new Exception("Delayed portal missed the sub-second target.");
    }

    private static void TestRejectionClassification(SessionMonitor monitor, Settings config)
    {
        // Rich online session info parsing.
        monitor.Reset();
        Expect(monitor, config, SessionState.Online);
        if (monitor.LastSession == null || monitor.LastSession.ClientIp != "172.29.223.123"
            || monitor.LastSession.SessionSeconds != 1718)
            throw new Exception("Online session metadata was not parsed correctly.");

        // Curfew / time-window rejection must defer instead of permanently locking settings.
        var deferred = monitor.Check(config, CancellationToken.None);
        if (deferred != SessionState.LoginDeferred || string.IsNullOrEmpty(monitor.LastRejectReason)
            || !monitor.LastRejectReason.Contains("时间"))
            throw new Exception("Expected LoginDeferred with Chinese reason, got " + deferred + " (" + monitor.LastRejectReason + ")");

        // Busy system (ret_code = 3) must defer as well.
        monitor.Reset();
        Expect(monitor, config, SessionState.Online);
        var busy = monitor.Check(config, CancellationToken.None);
        if (busy != SessionState.LoginDeferred || !monitor.NextRetryAt.HasValue)
            throw new Exception("Expected LoginDeferred for ret_code=3, got " + busy);

        // Explicit credential error (msg=1, msga="") must still reject.
        monitor.Reset();
        Expect(monitor, config, SessionState.Online);
        var rejected = monitor.Check(config, CancellationToken.None);
        if (rejected != SessionState.LoginRejected)
            throw new Exception("Expected LoginRejected for msg=1 empty msga, got " + rejected);

        // Brief recovery resets rejection state cleanly.
        monitor.Reset();
        Expect(monitor, config, SessionState.Online);
        if (monitor.LastRejectReason != null)
            throw new Exception("LastRejectReason was not cleared after recovery.");
        Console.WriteLine("Session metadata parsing and rejection classification passed.");
    }

    private static void Expect(SessionMonitor monitor, Settings config, SessionState expected, bool confirm = false)
    {
        var progress = new LoginProgress();
        var actual = monitor.Check(config, CancellationToken.None, progress);
        if (actual != expected)
            throw new InvalidOperationException("Expected " + expected + ", got " + actual);
        if (progress.Confirmations != (confirm ? 1 : 0))
            throw new InvalidOperationException("Unexpected offline confirmation count.");
        if ((expected == SessionState.Reconnected || expected == SessionState.LoginFailed) && progress.Attempts != 1)
            throw new InvalidOperationException("The login attempt was not reported.");
        if (expected == SessionState.OutsideCampus && progress.Attempts != 0)
            throw new InvalidOperationException("Authentication attempted outside campus.");
    }

    private sealed class LoginProgress : IProgress<SessionState>
    {
        internal int Attempts;
        internal int Confirmations;
        internal CancellationTokenSource CancelOnDrop;

        public void Report(SessionState state)
        {
            if (state == SessionState.ConfirmingOffline)
            {
                Confirmations++;
                if (CancelOnDrop != null)
                    CancelOnDrop.Cancel();
            }
            if (state == SessionState.Reconnecting)
                Attempts++;
        }
    }

    private static void TestLog(string preview, Icon appIcon)
    {
        string directory = Path.Combine(Path.GetDirectoryName(preview), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string file = Path.Combine(directory, "network.log");
        var log = new NetworkLog(file);
        foreach (SessionState state in new[] {
            SessionState.OutsideCampus, SessionState.OutsideCampus, SessionState.Online,
            SessionState.ConfirmingOffline, SessionState.Reconnecting, SessionState.LoginFailed,
            SessionState.RetryPending, SessionState.RetryPending, SessionState.Reconnecting,
            SessionState.Reconnected, SessionState.Online, SessionState.Online, SessionState.PortalUnavailable,
            SessionState.PortalUnavailable, SessionState.Online, SessionState.OutsideCampus })
            log.Record(state);
        log.Record(SessionState.LoginDeferred, "当前时间禁止上网");
        string[] lines = new NetworkLog(file).LatestFirst();
        if (log.StorageUnavailable || lines.Length != 11 || !lines.SequenceEqual(log.LatestFirst()) ||
            !lines[0].Contains("当前时间禁止上网") || !lines[1].Contains("进入待机") ||
            !lines[4].Contains("自动重连成功") || !lines[7].Contains("开始自动重连") ||
            !lines.All(line => line.Length >= 24 && line[10] == ' ' && line[13] == ':'))
            throw new Exception("Log changed across restart, contained duplicates, or missed a transition.");
        using (var form = new NetworkLogForm { Icon = appIcon })
        {
            form.RefreshEntries(log);
            form.Show();
            Application.DoEvents();
            using (var image = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(image, new Rectangle(0, 0, image.Width, image.Height));
                image.Save(preview);
            }
        }
        log.Clear();
        if (new NetworkLog(file).Count != 0)
            throw new Exception("Clearing the log did not persist.");
        File.WriteAllLines(file, Enumerable.Repeat("older record", NetworkLog.Capacity + 1));
        log = new NetworkLog(file);
        log.Record(SessionState.Online);
        if (new NetworkLog(file).LatestFirst().Length != NetworkLog.Capacity)
            throw new Exception("The event history exceeded its retention limit.");
        File.Delete(file);
        Directory.Delete(directory);
    }

    private static Button FindButton(Control parent, string text)
    {
        if (parent is Button && parent.Text == text)
            return (Button)parent;
        return parent.Controls.Cast<Control>().Select(control => FindButton(control, text))
            .FirstOrDefault(control => control != null);
    }

    private static T FindControl<T>(Control parent, string name) where T : Control
    {
        if (parent is T && parent.AccessibleName == name)
            return (T)parent;
        return parent.Controls.Cast<Control>().Select(control => FindControl<T>(control, name))
            .FirstOrDefault(control => control != null);
    }
}
