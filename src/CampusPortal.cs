using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Cache;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace CampusReconnect
{
    internal sealed class CampusLink
    {
        // The gateway of the campus Ethernet network verified during setup.
        private static readonly IPAddress Gateway = IPAddress.Parse("172.29.255.254");

        internal static IPAddress Find()
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                switch (adapter.NetworkInterfaceType)
                {
                    case NetworkInterfaceType.Ethernet:
                    case NetworkInterfaceType.FastEthernetFx:
                    case NetworkInterfaceType.FastEthernetT:
                    case NetworkInterfaceType.GigabitEthernet:
                        break;
                    default:
                        continue;
                }
                if (adapter.OperationalStatus != OperationalStatus.Up)
                    continue;

                var properties = adapter.GetIPProperties();
                if (!properties.GatewayAddresses.Any(gateway => gateway.Address.Equals(Gateway)))
                    continue;

                var link = properties.UnicastAddresses.FirstOrDefault(candidate =>
                    candidate.Address.AddressFamily == AddressFamily.InterNetwork
                    && candidate.DuplicateAddressDetectionState == DuplicateAddressDetectionState.Preferred
                    && candidate.IPv4Mask != null
                    && InSameSubnet(candidate.Address, Gateway, candidate.IPv4Mask));
                if (link != null)
                    return link.Address;
            }
            return null;
        }

        private static bool InSameSubnet(IPAddress address, IPAddress gateway, IPAddress mask)
        {
            byte[] source = address.GetAddressBytes();
            byte[] target = gateway.GetAddressBytes();
            byte[] subnet = mask.GetAddressBytes();
            for (int index = 0; index < subnet.Length; index++)
            {
                if ((source[index] & subnet[index]) != (target[index] & subnet[index]))
                    return false;
            }
            return true;
        }
    }

    internal sealed class PortalSessionInfo
    {
        internal string ClientIp { get; set; }
        internal long SessionSeconds { get; set; } = -1;
        internal long TotalFlowKB { get; set; } = -1;
        internal long TotalMinutes { get; set; } = -1;
        internal bool HasBalance { get; set; }
        internal decimal BalanceYuan { get; set; }
    }

    internal sealed class StatusCheckResult
    {
        internal bool Online { get; set; }
        internal PortalSessionInfo Session { get; set; }
    }

    internal enum LoginOutcomeKind
    {
        Success,
        CredentialRejected,
        TemporaryRejected,
        UnknownRejected
    }

    internal sealed class LoginOutcome
    {
        internal LoginOutcomeKind Kind { get; set; }
        internal string Reason { get; set; }
    }

    internal sealed class CampusPortal
    {
        private const string CallbackName = "campusStatus";
        private static readonly Regex Jsonp = new Regex(
            @"\A\s*campusStatus\s*\(\s*(\{.*\})\s*\)\s*;?\s*\z",
            RegexOptions.Singleline | RegexOptions.Compiled);
        private static readonly Encoding GbkEncoding = Encoding.GetEncoding(936);
        private static readonly RequestCachePolicy NoCache = new RequestCachePolicy(RequestCacheLevel.NoCacheNoStore);
        private static readonly string[] TemporaryKeywords = {
            "时间", "时段", "禁止", "断网", "宵禁", "休息", "休眠", "稍后", "繁忙", "系统忙",
            "超时", "缓存", "已在线", "正在使用", "busy", "timeout", "radius", "cache",
            "time", "period", "already online", "in use", "later", "limit time", "not allow time"
        };
        private static readonly string[] CredentialKeywords = {
            "密码", "账号", "帐号", "password", "passwd", "invalid user", "no such user",
            "user not exist", "err(1)", "err(2)", "超支", "欠费", "余额不足", "暂停使用", "销户", "冻结"
        };
        private readonly Uri root;
        private readonly string statusPrefix;
        // SessionMonitor serializes all calls, including checks requested by Windows.
        private readonly char[] buffer = new char[16385];
        private readonly JavaScriptSerializer serializer = new JavaScriptSerializer();
        private IPAddress cachedGroupAddress;
        private string cachedGroupName;

        internal CampusPortal(Uri root)
        {
            this.root = root;
            this.statusPrefix = new Uri(root, "/drcom/chkstatus?callback=" + CallbackName + "&lang=zh&jsVersion=4.X&v=").AbsoluteUri;
        }

        internal bool IsOnline(IPAddress source, CancellationToken token, int timeout = 2000)
        {
            return CheckStatus(source, token, timeout).Online;
        }

        internal StatusCheckResult CheckStatus(IPAddress source, CancellationToken token, int timeout = 2000)
        {
            var response = GetStatus(source, token, timeout);
            bool online = ReadResult(response, false);
            return new StatusCheckResult
            {
                Online = online,
                Session = online ? ParseSessionInfo(response) : null
            };
        }

        internal bool LogIn(IPAddress source, Settings info, CancellationToken token)
        {
            return LogInDetailed(source, info, token).Kind == LoginOutcomeKind.Success;
        }

        internal LoginOutcome LogInDetailed(IPAddress source, Settings info, CancellationToken token)
        {
            // This campus uses the desktop portal's local authentication and R3 carrier codes.
            var fields = new Dictionary<string, string>
            {
                { "DDDDD", info.Account }, { "upass", info.Password }, { "0MKKey", "123456" },
                { "R1", "0" }, { "R2", "" },
                { "R3", info.Carrier.ToString(CultureInfo.InvariantCulture) }, { "R6", "0" },
                { "para", "00" }, { "v4ip", source.ToString() }, { "v6ip", "" },
                { "terminal_type", "1" }
            };
            var response = Get("/drcom/login", source, token, 5000, fields, false);
            if (ReadResult(response, true))
                return new LoginOutcome { Kind = LoginOutcomeKind.Success };
            return ClassifyRejection(response);
        }

        private Dictionary<string, object> GetStatus(IPAddress source, CancellationToken token, int timeoutMilliseconds)
        {
            try
            {
                return Get("/drcom/chkstatus", source, token, timeoutMilliseconds, null, true);
            }
            catch (WebException error) when (!token.IsCancellationRequested && IsStaleKeepAliveError(error))
            {
                // Dr.COM may close idle keep-alive sockets without warning; retry once on a fresh connection.
                return Get("/drcom/chkstatus", source, token, timeoutMilliseconds, null, false);
            }
        }

        private static bool IsStaleKeepAliveError(WebException error)
        {
            return error.Status == WebExceptionStatus.ConnectionClosed
                || error.Status == WebExceptionStatus.KeepAliveFailure
                || error.Status == WebExceptionStatus.ReceiveFailure;
        }

        private string GetGroupName(IPAddress source)
        {
            if (!Equals(source, cachedGroupAddress))
            {
                cachedGroupAddress = source;
                cachedGroupName = source.ToString();
            }
            return cachedGroupName;
        }

        private Dictionary<string, object> Get(string path, IPAddress source,
            CancellationToken token, int timeoutMilliseconds, Dictionary<string, string> fields, bool keepAlive)
        {
            token.ThrowIfCancellationRequested();
            int version = 500 + (Environment.TickCount & 0x7fffffff) % 10000;
            Uri target;
            if (fields == null)
            {
                target = new Uri(statusPrefix + version.ToString(CultureInfo.InvariantCulture));
            }
            else
            {
                var query = new StringBuilder("?callback=" + CallbackName + "&lang=zh&jsVersion=4.X&v=");
                query.Append(version.ToString(CultureInfo.InvariantCulture));
                foreach (var pair in fields)
                {
                    query.Append('&');
                    query.Append(Uri.EscapeDataString(pair.Key));
                    query.Append('=');
                    query.Append(Uri.EscapeDataString(pair.Value));
                }
                target = new Uri(root, path + query.ToString());
            }

            var request = (HttpWebRequest)WebRequest.Create(target);
            // The only remote destination is the configured private campus portal.
            request.Proxy = null;
            request.AllowAutoRedirect = false;
            // Only pool status requests, and never across local IP addresses.
            request.KeepAlive = keepAlive;
            if (keepAlive)
                request.ConnectionGroupName = GetGroupName(source);
            request.Timeout = timeoutMilliseconds;
            request.ReadWriteTimeout = timeoutMilliseconds;
            request.CachePolicy = NoCache;
            request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            request.Referer = root.AbsoluteUri;
            var servicePoint = request.ServicePoint;
            servicePoint.MaxIdleTime = 30000;
            servicePoint.ConnectionLeaseTimeout = 120000;
            servicePoint.BindIPEndPointDelegate = (point, address, retry) =>
            {
                if (retry > 0)
                    throw new IOException("The campus network address could not be bound.");
                return new IPEndPoint(source, 0);
            };

            using (token.Register(request.Abort))
            using (var response = (HttpWebResponse)request.GetResponse())
            {
                if (response.StatusCode != HttpStatusCode.OK ||
                    !(response.Server ?? "").StartsWith("DrcomServer", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Unexpected portal response.");

                using (var reader = new StreamReader(response.GetResponseStream(), GbkEncoding))
                {
                    int length = reader.ReadBlock(buffer, 0, buffer.Length);
                    if (length == buffer.Length)
                        throw new InvalidDataException("Portal response is too large.");
                    var match = Jsonp.Match(new string(buffer, 0, length));
                    if (!match.Success)
                        throw new InvalidDataException("The portal response is not JSONP.");
                    return serializer.Deserialize<Dictionary<string, object>>(match.Groups[1].Value);
                }
            }
        }

        private static bool ReadResult(Dictionary<string, object> response, bool login)
        {
            object raw;
            if (response == null || !response.TryGetValue("result", out raw))
                throw new InvalidDataException("Missing portal status.");
            string result = Convert.ToString(raw, CultureInfo.InvariantCulture);
            if (result == "1" || (login && result == "ok"))
                return true;
            if (result == "0")
                return false;
            throw new InvalidDataException("Unrecognized portal status.");
        }

        private static PortalSessionInfo ParseSessionInfo(Dictionary<string, object> response)
        {
            var info = new PortalSessionInfo
            {
                ClientIp = ReadString(response, "ss5") ?? ReadString(response, "v4ip"),
                SessionSeconds = ReadNonNegativeLong(response, "actt"),
                TotalFlowKB = ReadNonNegativeLong(response, "flow"),
                TotalMinutes = ReadNonNegativeLong(response, "time")
            };
            long fsele = ReadNonNegativeLong(response, "fsele");
            long fee = ReadNonNegativeLong(response, "fee");
            if (fsele == 1 && fee >= 0)
            {
                info.HasBalance = true;
                info.BalanceYuan = (fee - (fee % 100)) / 10000m;
            }
            return info;
        }

        private static LoginOutcome ClassifyRejection(Dictionary<string, object> response)
        {
            string msgRaw = ReadString(response, "msg");
            string msgaRaw = ReadString(response, "msga");
            string retCodeRaw = ReadString(response, "ret_code");
            string promptZh = ReadString(response, "error_prompt_zh");

            int msgCode;
            bool hasMsgCode = int.TryParse(msgRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out msgCode);
            int retCode;
            bool hasRetCode = int.TryParse(retCodeRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out retCode);

            // Preserve compatibility with bare {"result":"0"} responses from legacy or mock portals.
            if (string.IsNullOrEmpty(msgRaw) && string.IsNullOrEmpty(msgaRaw)
                && string.IsNullOrEmpty(retCodeRaw) && string.IsNullOrEmpty(promptZh))
            {
                return new LoginOutcome
                {
                    Kind = LoginOutcomeKind.CredentialRejected,
                    Reason = "账号或密码不正确，或运营商不匹配"
                };
            }

            string detailText = !string.IsNullOrEmpty(promptZh) ? promptZh :
                !string.IsNullOrEmpty(msgaRaw) ? msgaRaw :
                (hasMsgCode ? null : msgRaw);

            if (hasRetCode)
            {
                switch (retCode)
                {
                    case 2:
                        return new LoginOutcome { Kind = LoginOutcomeKind.TemporaryRejected, Reason = "终端 IP 已在线" };
                    case 3:
                        return new LoginOutcome { Kind = LoginOutcomeKind.TemporaryRejected, Reason = "认证系统繁忙，请稍后再试" };
                    case 5:
                    case 6:
                        return new LoginOutcome { Kind = LoginOutcomeKind.TemporaryRejected, Reason = "AC 认证响应超时" };
                    case 7:
                    case 8:
                    case 9:
                    case 10:
                        return new LoginOutcome { Kind = LoginOutcomeKind.TemporaryRejected, Reason = "Radius 认证暂未通过或超时" };
                    case 11:
                        return new LoginOutcome { Kind = LoginOutcomeKind.TemporaryRejected, Reason = "认证服务器临时错误" };
                    case 998:
                        return new LoginOutcome { Kind = LoginOutcomeKind.TemporaryRejected, Reason = "Portal 协议参数不完整" };
                    case 1:
                    case 4:
                        if (!string.IsNullOrEmpty(detailText))
                            return ClassifyByText(detailText);
                        if (retCode == 1)
                            return new LoginOutcome { Kind = LoginOutcomeKind.CredentialRejected, Reason = "账号或密码不正确" };
                        return new LoginOutcome { Kind = LoginOutcomeKind.TemporaryRejected, Reason = "认证服务器返回未知错误" };
                }
            }

            if (hasMsgCode)
            {
                switch (msgCode)
                {
                    case 0:
                    case 1:
                        if (string.IsNullOrEmpty(msgaRaw) && string.IsNullOrEmpty(promptZh))
                            return new LoginOutcome { Kind = LoginOutcomeKind.CredentialRejected, Reason = "账号或密码不正确" };
                        return ClassifyByText(detailText ?? msgaRaw);
                    case 2:
                        return new LoginOutcome { Kind = LoginOutcomeKind.TemporaryRejected, Reason = "该账号正在使用中，稍后重试" };
                    case 3:
                    case 11:
                        return new LoginOutcome { Kind = LoginOutcomeKind.CredentialRejected, Reason = "本账号只能在指定地址使用" };
                    case 4:
                        return new LoginOutcome { Kind = LoginOutcomeKind.CredentialRejected, Reason = "账号费用超支或流量/时长已达上限" };
                    case 5:
                        return new LoginOutcome { Kind = LoginOutcomeKind.CredentialRejected, Reason = "本账号已被暂停使用" };
                    case 6:
                        return new LoginOutcome { Kind = LoginOutcomeKind.TemporaryRejected, Reason = "认证系统缓存已满，稍后重试" };
                    default:
                        if (!string.IsNullOrEmpty(detailText))
                            return ClassifyByText(detailText);
                        return new LoginOutcome { Kind = LoginOutcomeKind.UnknownRejected, Reason = "认证被拒绝（代码 " + msgRaw + "）" };
                }
            }

            if (!string.IsNullOrEmpty(detailText))
                return ClassifyByText(detailText);

            return new LoginOutcome { Kind = LoginOutcomeKind.UnknownRejected, Reason = "认证暂被拒绝" };
        }

        private static LoginOutcome ClassifyByText(string text)
        {
            string normalized = (text ?? "").Trim();
            string lower = normalized.ToLowerInvariant();
            if (normalized == "error0")
                return new LoginOutcome { Kind = LoginOutcomeKind.CredentialRejected, Reason = "本 IP 不允许 Web 方式登录" };
            if (normalized == "error1")
                return new LoginOutcome { Kind = LoginOutcomeKind.CredentialRejected, Reason = "本账号不允许 Web 方式登录" };

            if (TemporaryKeywords.Any(keyword => lower.Contains(keyword)))
                return new LoginOutcome { Kind = LoginOutcomeKind.TemporaryRejected, Reason = SanitizeReason(normalized) };
            if (CredentialKeywords.Any(keyword => lower.Contains(keyword)))
                return new LoginOutcome { Kind = LoginOutcomeKind.CredentialRejected, Reason = SanitizeReason(normalized) };

            return new LoginOutcome
            {
                Kind = LoginOutcomeKind.UnknownRejected,
                Reason = SanitizeReason(normalized)
            };
        }

        private static string SanitizeReason(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return "认证暂被拒绝";
            string singleLine = Regex.Replace(text.Trim(), @"\s+", " ");
            return singleLine.Length > 80 ? singleLine.Substring(0, 80) + "…" : singleLine;
        }

        private static string ReadString(Dictionary<string, object> response, string key)
        {
            object raw;
            if (response == null || !response.TryGetValue(key, out raw) || raw == null)
                return null;
            string value = Convert.ToString(raw, CultureInfo.InvariantCulture);
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        private static long ReadNonNegativeLong(Dictionary<string, object> response, string key)
        {
            object raw;
            if (response == null || !response.TryGetValue(key, out raw) || raw == null)
                return -1;
            long value;
            if (long.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture),
                NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value >= 0)
                return value;
            return -1;
        }
    }

    internal enum SessionState
    {
        OutsideCampus, PortalUnavailable, Online, AwaitingSetup, ConfirmingOffline,
        Reconnecting, RetryPending, LoginFailed, LoginDeferred, LoginRejected, Reconnected, CheckFailed
    }

    internal sealed class SessionMonitor
    {
        internal const int OnlineInterval = 500;
        private const int ConfirmDelay = 55;
        private static readonly int[] PortalRetry = { 80, 350, 750, 1500, 3000, 6000, 10000 };
        private static readonly int[] VerifyDelay = { 0, 70, 150, 480, 1300 };
        private static readonly int[] DeferredRetrySeconds = { 30, 60, 120, 300, 600 };
        private readonly CampusPortal portal;
        private readonly Func<IPAddress> findLink;
        private readonly Stopwatch linkAge = new Stopwatch();
        private IPAddress lastSource;
        private int portalFailures;
        private int linkMisses;
        private bool sawOffline;
        private int failures;
        private DateTime retryAfter;

        internal int MillisecondsUntilCheck { get; private set; }
        internal PortalSessionInfo LastSession { get; private set; }
        internal string LastRejectReason { get; private set; }
        internal int ConsecutivePortalFailures { get { return portalFailures; } }
        internal DateTime? NextRetryAt
        {
            get { return retryAfter > DateTime.UtcNow ? retryAfter.ToLocalTime() : (DateTime?)null; }
        }
        internal int ReconnectCount { get; private set; }

        internal SessionMonitor(CampusPortal portal, Func<IPAddress> findLink)
        {
            this.portal = portal;
            this.findLink = findLink;
        }

        internal void Reset()
        {
            InvalidateLink();
            failures = 0;
            retryAfter = DateTime.MinValue;
            LastRejectReason = null;
        }

        internal void InvalidateLink()
        {
            linkAge.Reset();
            sawOffline = false;
            portalFailures = 0;
            linkMisses = 0;
        }

        internal SessionState Check(Settings settings, CancellationToken token,
            IProgress<SessionState> progress = null)
        {
            var state = Probe(settings, token, progress);
            if (state != SessionState.ConfirmingOffline)
                return state;

            // Keep confirmation on the worker so UI dispatch and log writes cannot delay login.
            if (progress != null)
                progress.Report(state);
            if (token.WaitHandle.WaitOne(ConfirmDelay))
                token.ThrowIfCancellationRequested();
            return Probe(settings, token, progress);
        }

        private SessionState Probe(Settings settings, CancellationToken token, IProgress<SessionState> progress)
        {
            token.ThrowIfCancellationRequested();
            bool armed = settings != null && !settings.Rejected;
            MillisecondsUntilCheck = armed ? OnlineInterval : 10000;
            // Cache only healthy checks. Always verify the gateway again before login.
            bool cached = lastSource != null && linkAge.IsRunning && linkAge.ElapsedMilliseconds < 30000
                && !sawOffline && portalFailures == 0;
            IPAddress source = cached ? lastSource : findLink();
            if (!Equals(source, lastSource))
            {
                Reset();
                LastSession = null;
                lastSource = source;
            }
            if (source == null)
            {
                LastSession = null;
                // Windows can report a network change before DHCP has supplied the gateway.
                MillisecondsUntilCheck = linkMisses == 0 ? 400 : linkMisses == 1 ? 1500 : 10000;
                linkMisses = Math.Min(2, linkMisses + 1);
                return SessionState.OutsideCampus;
            }
            if (!cached)
                linkAge.Restart();

            try
            {
                int timeout = portalFailures == 0 ? 300 : portalFailures == 1 ? 700 : 2000;
                var check = portal.CheckStatus(source, token, timeout);
                portalFailures = 0;
                if (check.Online)
                {
                    if (check.Session != null && string.IsNullOrEmpty(check.Session.ClientIp))
                        check.Session.ClientIp = source.ToString();
                    LastSession = check.Session;
                    sawOffline = false;
                    failures = 0;
                    retryAfter = DateTime.MinValue;
                    LastRejectReason = null;
                    return SessionState.Online;
                }
                LastSession = null;
            }
            catch (Exception error) when (IsPortalError(error))
            {
                token.ThrowIfCancellationRequested();
                sawOffline = false;
                MillisecondsUntilCheck = PortalRetry[portalFailures];
                portalFailures = Math.Min(portalFailures + 1, PortalRetry.Length - 1);
                return SessionState.PortalUnavailable;
            }

            if (settings == null)
                return SessionState.AwaitingSetup;
            if (settings.Rejected)
                return SessionState.LoginRejected;
            if (!sawOffline)
            {
                sawOffline = true;
                MillisecondsUntilCheck = ConfirmDelay;
                return SessionState.ConfirmingOffline;
            }
            var remaining = retryAfter - DateTime.UtcNow;
            if (remaining > TimeSpan.Zero)
            {
                MillisecondsUntilCheck = (int)Math.Min(10000, Math.Ceiling(remaining.TotalMilliseconds));
                return SessionState.RetryPending;
            }

            try
            {
                if (progress != null)
                    progress.Report(SessionState.Reconnecting);
                // Use the address just checked and wait for the server to confirm the new session.
                var outcome = portal.LogInDetailed(source, settings, token);
                if (outcome.Kind == LoginOutcomeKind.CredentialRejected)
                {
                    LastRejectReason = outcome.Reason;
                    return SessionState.LoginRejected;
                }
                if (outcome.Kind == LoginOutcomeKind.TemporaryRejected || outcome.Kind == LoginOutcomeKind.UnknownRejected)
                {
                    LastRejectReason = outcome.Reason;
                    int index = Math.Min(failures, DeferredRetrySeconds.Length - 1);
                    int waitSeconds = DeferredRetrySeconds[index];
                    failures = Math.Min(failures + 1, DeferredRetrySeconds.Length);
                    retryAfter = DateTime.UtcNow.AddSeconds(waitSeconds);
                    MillisecondsUntilCheck = Math.Min(10000, waitSeconds * 1000);
                    return SessionState.LoginDeferred;
                }
                foreach (int delay in VerifyDelay)
                {
                    if (delay > 0 && token.WaitHandle.WaitOne(delay))
                        token.ThrowIfCancellationRequested();
                    var verify = portal.CheckStatus(source, token);
                    if (verify.Online)
                    {
                        if (verify.Session != null && string.IsNullOrEmpty(verify.Session.ClientIp))
                            verify.Session.ClientIp = source.ToString();
                        LastSession = verify.Session;
                        ReconnectCount++;
                        Reset();
                        return SessionState.Reconnected;
                    }
                }
            }
            catch (Exception error) when (IsPortalError(error))
            {
                token.ThrowIfCancellationRequested();
            }
            failures = Math.Min(failures + 1, 7);
            retryAfter = DateTime.UtcNow.AddSeconds(Math.Min(300, 5 << (failures - 1)));
            return SessionState.LoginFailed;
        }

        private static bool IsPortalError(Exception error)
        {
            return error is WebException || error is IOException || error is InvalidDataException ||
                error is ArgumentException || error is InvalidOperationException;
        }
    }
}
