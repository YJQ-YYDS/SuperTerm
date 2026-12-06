using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Messages.Transport;

namespace SuperTerm
{
    internal abstract class InteractiveSession
    {
        private readonly ConcurrentQueue<byte[]> pending = new ConcurrentQueue<byte[]>();
        private readonly object gate = new object();
        private readonly StringBuilder output = new StringBuilder();
        private int size, queued;
        private volatile bool stop;
        public volatile bool Ready, Finished, WasReady;
        public string Error { get; private set; }
        public bool TransportLost { get; protected set; }
        public bool CanRetryConnection { get; protected set; }
        protected bool Stopping { get { return stop; } }
        protected virtual Encoding InputEncoding { get { return Encoding.UTF8; } }

        protected InteractiveSession() { CanRetryConnection = true; }

        public void Start(Size dimensions)
        {
            Resize(dimensions);
            OnStarting();
            new Thread(delegate()
            {
                try { Run(); }
                catch (Exception error) { if (!Stopping) Error = ExplainError(error); }
                finally { Ready = false; Finished = true; }
            }) { IsBackground = true, Name = "SuperTerm session" }.Start();
        }

        public void Resize(Size dimensions)
        {
            Volatile.Write(ref size, (dimensions.Width << 16) | dimensions.Height);
        }

        protected Size Dimensions
        {
            get
            {
                int current = Volatile.Read(ref size);
                return new Size(current >> 16, current & 0xffff);
            }
        }

        public bool Send(string text)
        {
            if (Stopping || Finished || text.Length > 131072)
                return false;
            byte[] data = InputEncoding.GetBytes(text);
            if (Interlocked.Add(ref queued, data.Length) > 524288)
            {
                Interlocked.Add(ref queued, -data.Length);
                return false;
            }
            pending.Enqueue(data);
            return true;
        }

        protected void WritePending(Stream stream)
        {
            byte[] data;
            if (!pending.TryDequeue(out data))
                return;
            Interlocked.Add(ref queued, -data.Length);
            stream.Write(data, 0, data.Length);
            stream.Flush();
        }

        protected void Append(char[] characters, int count)
        {
            lock (gate)
            {
                if (output.Length >= 524288)
                {
                    output.Clear();
                    output.Append("\u001b[0m\r\n[输出过多，已跳过部分内容]\r\n");
                }
                output.Append(characters, 0, count);
            }
        }

        public string TakeOutput()
        {
            lock (gate)
            {
                string result = output.ToString();
                output.Clear();
                return result;
            }
        }

        public virtual void Stop() { stop = true; }
        protected virtual void OnStarting() { }
        protected virtual string ExplainError(Exception error) { return error.Message; }
        protected abstract void Run();
    }

    internal sealed class SshAccess : IDisposable
    {
        private sealed class LoginPassword : PasswordAuthenticationMethod
        {
            public bool Attempted { get; private set; }
            public bool Rejected { get; private set; }

            public LoginPassword(string username, string password) : base(username, password) { }

            public override AuthenticationResult Authenticate(Session session)
            {
                Attempted = true;
                var result = base.Authenticate(session);
                Rejected = result == AuthenticationResult.Failure;
                return result;
            }
        }

        private sealed class InteractiveAuthentication : KeyboardInteractiveAuthenticationMethod
        {
            private static readonly Regex LoginPrompt = new Regex(
                @"\A(?:(?:enter\s+)?(?:(?:your|login)\s+)?password|密码|(?:请)?输入(?:登录)?密码)\s*[:：]?\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            private static readonly Regex OtpPrompt = new Regex(
                @"\A(?:(?:(?:please\s+)?(?:enter|input|type|provide)\s+)?(?:your\s+)?(?:(?:6|8)[ -]?digit\s+)?(?:(?:mfa|2fa|otp|totp)(?:\s+(?:code|verification code|token))?|(?:verification|authenticator|one[ -]time)\s+(?:code|password|token))|(?:请\s*)?(?:输入\s*)?(?:动态验证码|验证码|动态口令|一次性密码|一次性口令|(?:MFA|2FA|OTP|TOTP)\s*验证码))\s*[:：?.。？]?\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            private const string OtpDigitRequest = @"(?:please\s+)?enter\s+(?<digits>[68])\s+digits?\s*[.:：]?";
            private static readonly Regex MfaAuthPrompt = new Regex(
                @"\A(?:" + OtpDigitRequest + @"\s+)?(?:\[mfa\s+auth\]|mfa\s+auth)\s*[:：]?\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            private static readonly Regex OtpDigitInstruction = new Regex(
                @"\A" + OtpDigitRequest + @"\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            private readonly SshAccess access;
            private readonly CancellationToken cancellationToken;
            private readonly bool retryMfaManually;
            private CancellationToken promptToken;
            private bool challengeReceived;
            private bool extraChallenge;
            public string LoginResponse { get; private set; }
            public bool PasswordRejected { get; private set; }
            public bool UsedAutomaticMfa { get; private set; }
            public bool ChallengedForMfa { get; private set; }
            public bool AskedManuallyAfterAutomaticMfa { get; private set; }
            public bool CancelledChallenge { get; private set; }

            public InteractiveAuthentication(SshAccess access, LoginPassword password, string secret, CancellationToken cancellationToken,
                bool retryMfaManually)
                : base(access.profile.User)
            {
                this.access = access;
                this.cancellationToken = cancellationToken;
                this.retryMfaManually = retryMfaManually;
                AuthenticationPrompt += delegate(object sender, AuthenticationPromptEventArgs challenge)
                {
                    if (promptToken.IsCancellationRequested) throw new SshAuthenticationException("已取消 SSH 交互认证。");
                    if (challenge.Prompts.Count == 0) return;
                    bool firstChallenge = !challengeReceived;
                    challengeReceived = true;
                    var question = challenge.Prompts.Count == 1 ? challenge.Prompts.First() : null;
                    bool asksPassword = IsLoginPrompt(question);
                    if (asksPassword && ((password != null && password.Rejected) || (!extraChallenge && LoginResponse != null)))
                    {
                        PasswordRejected = true;
                        throw new SshAuthenticationException("SSH 登录密码未通过验证。");
                    }
                    if (asksPassword && firstChallenge && password != null && !password.Attempted && !String.IsNullOrEmpty(secret))
                    {
                        question.Response = LoginResponse = secret;
                        return;
                    }
                    if (!asksPassword || !firstChallenge) extraChallenge = true;
                    string notice;
                    AuthenticationPrompt combinedPassword;
                    if (TryAnswerMfa(challenge, password, secret, out notice, out combinedPassword)) return;
                    var questionProfile = notice == null ? access.profile : access.profile.Copy();
                    if (notice != null) questionProfile.MfaPromptNotice = notice;
                    AskedManuallyAfterAutomaticMfa |= UsedAutomaticMfa;
                    if (access.prompt == null || !access.prompt(questionProfile, challenge, promptToken))
                    {
                        CancelledChallenge = true;
                        throw new SshAuthenticationException("已取消 SSH 交互认证。");
                    }
                    var login = asksPassword && firstChallenge ? question : combinedPassword;
                    if (login != null) LoginResponse = login.Response;
                };
            }

            private static bool IsLoginPrompt(AuthenticationPrompt question)
            {
                return question != null && !question.IsEchoed && LoginPrompt.IsMatch(question.Request.Trim());
            }

            private bool TryAnswerMfa(AuthenticationPromptEventArgs challenge, LoginPassword password, string secret,
                out string notice, out AuthenticationPrompt combinedPassword)
            {
                notice = null;
                combinedPassword = null;
                if (access.profile.MfaAccountId == Guid.Empty) return false;
                const string retryNotice = "服务器未接受自动填写的验证码，请使用当前验证码手动认证。";
                var factors = challenge.Prompts.Where(item =>
                    OtpPrompt.IsMatch(item.Request.Trim()) || MfaAuthPrompt.IsMatch(item.Request.Trim())).ToArray();
                if (factors.Length == 0)
                {
                    if (retryMfaManually || UsedAutomaticMfa) notice = retryNotice;
                    else if (!challenge.Prompts.All(IsLoginPrompt))
                        notice = "无法识别服务器的验证码提示，请按服务器要求手动填写。";
                    return false;
                }
                ChallengedForMfa = true;
                var other = challenge.Prompts.Except(factors).ToArray();
                if (factors.Length == 1 && other.Length == 1 && IsLoginPrompt(other[0]))
                    combinedPassword = other[0];
                if (retryMfaManually || UsedAutomaticMfa)
                {
                    notice = retryNotice;
                    return false;
                }
                if (factors.Length != 1 || (other.Length != 0 &&
                    (combinedPassword == null ||
                        password == null || password.Rejected || String.IsNullOrEmpty(secret))))
                {
                    notice = "服务器同时要求其他认证信息，请手动填写本次认证。";
                    return false;
                }
                string code = new MfaStore(ProfileStore.DataDirectory).ReadCurrentCode(access.profile.MfaAccountId, promptToken, out notice);
                if (code == null) return false;
                var digits = MfaAuthPrompt.Match(factors[0].Request.Trim()).Groups["digits"];
                if (!digits.Success)
                    digits = OtpDigitInstruction.Match((challenge.Instruction ?? "").Trim()).Groups["digits"];
                if (digits.Success && digits.Value[0] - '0' != code.Length)
                {
                    notice = "所绑定账号的验证码位数与服务器要求不同，请核对 MFA 账号或手动输入。";
                    return false;
                }
                if (combinedPassword != null) combinedPassword.Response = LoginResponse = secret;
                factors[0].Response = code;
                UsedAutomaticMfa = true;
                return true;
            }

            public override AuthenticationResult Authenticate(Session session)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using (var promptDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    promptDeadline.CancelAfter(TimeSpan.FromSeconds(115));
                    promptToken = promptDeadline.Token;
                    TimeSpan previous = session.ConnectionInfo.Timeout;
                    Interlocked.Increment(ref access.activeChallenges);
                    try
                    {
                        session.ConnectionInfo.Timeout = TimeSpan.FromMinutes(2);
                        var result = base.Authenticate(session);
                        PasswordRejected = result == AuthenticationResult.Failure && LoginResponse != null && !extraChallenge;
                        return result;
                    }
                    finally
                    {
                        session.ConnectionInfo.Timeout = previous;
                        promptDeadline.Cancel();
                        Interlocked.Decrement(ref access.activeChallenges);
                    }
                }
            }
        }

        private readonly SessionProfile profile;
        private readonly Func<string, string, bool> confirm;
        private readonly Func<SessionProfile, AuthenticationPromptEventArgs, CancellationToken, bool> prompt;
        private readonly Func<SessionProfile, int, CancellationToken, string> retryPassword;
        private readonly PrivateKeyFile key;
        private readonly Func<SshTerminal> jumpGateway;
        private SshForwardRoute route;
        private SshTerminal routeTerminal;
        private string secret;
        private readonly object gate = new object();
        private string accepted;
        private int references = 1;
        private int activeChallenges;

        public bool AwaitingAuthentication { get { return Volatile.Read(ref activeChallenges) != 0; } }
        public string VerifiedPassword { get { return Volatile.Read(ref secret) ?? ""; } }

        public SshAccess(SessionProfile profile, string secret, Func<string, string, bool> confirm)
            : this(profile, secret, confirm, null, null) { }

        public SshAccess(SessionProfile profile, string secret, Func<string, string, bool> confirm,
            Func<SessionProfile, AuthenticationPromptEventArgs, CancellationToken, bool> prompt,
            Func<SessionProfile, int, CancellationToken, string> retryPassword)
            : this(profile, secret, confirm, prompt, retryPassword, null) { }

        public SshAccess(SessionProfile profile, string secret, Func<string, string, bool> confirm,
            Func<SessionProfile, AuthenticationPromptEventArgs, CancellationToken, bool> prompt,
            Func<SessionProfile, int, CancellationToken, string> retryPassword, Func<SshTerminal> jumpGateway)
        {
            this.profile = profile.Copy();
            this.confirm = confirm;
            this.prompt = prompt;
            this.retryPassword = retryPassword;
            this.jumpGateway = jumpGateway;
            if (String.IsNullOrEmpty(profile.KeyPath))
                this.secret = secret;
            else
                key = PrivateKeyStore.Open(profile.KeyPath, secret);
        }

        private T ConnectWithAuthentication<T>(Func<ConnectionInfo, T> create, CancellationToken cancellationToken) where T : BaseClient
        {
            const int maxAttempts = 3;
            string initial = Volatile.Read(ref secret);
            string candidate = initial;
            int attempt = 1;
            bool retryMfaManually = false;
            while (true)
            {
                var password = key == null ? new LoginPassword(profile.User, candidate) : null;
                AuthenticationMethod method = (AuthenticationMethod)password ?? new PrivateKeyAuthenticationMethod(profile.User, key);
                var interactive = new InteractiveAuthentication(this, password, candidate, cancellationToken, retryMfaManually);
                AuthenticationMethod[] methods = profile.KeyboardInteractive ? new AuthenticationMethod[] { interactive } : new[] { method, interactive };
                cancellationToken.ThrowIfCancellationRequested();
                var info = new ConnectionInfo(jumpGateway == null ? profile.Host : "127.0.0.1",
                    jumpGateway == null ? profile.Port : ForwardPort(), profile.User, methods) { Timeout = TimeSpan.FromSeconds(12) };
                try
                {
                    var client = Connect(create(info), cancellationToken);
                    if (password != null)
                        Interlocked.CompareExchange(ref secret, interactive.LoginResponse ?? candidate, initial);
                    return client;
                }
                catch (SshAuthenticationException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (interactive.UsedAutomaticMfa && !interactive.AskedManuallyAfterAutomaticMfa && !retryMfaManually && prompt != null)
                    {
                        candidate = interactive.LoginResponse ?? candidate;
                        retryMfaManually = true;
                        continue;
                    }
                    if ((interactive.ChallengedForMfa || retryMfaManually) && !interactive.CancelledChallenge)
                        throw new SshAuthenticationException("SSH 交互认证未通过，请检查 MFA 账号、当前验证码和设备时间。");
                    if (interactive.CancelledChallenge) throw;
                    if (retryPassword == null || password == null || !(password.Rejected || interactive.PasswordRejected)) throw;
                    if (attempt >= maxAttempts) throw new SshAuthenticationException("密码认证已失败 3 次。");
                    Interlocked.Increment(ref activeChallenges);
                    try { candidate = retryPassword(profile, maxAttempts - attempt, cancellationToken); }
                    finally { Interlocked.Decrement(ref activeChallenges); }
                    if (candidate == null || cancellationToken.IsCancellationRequested)
                        throw new SshAuthenticationException("已取消 SSH 密码认证。");
                    attempt++;
                }
            }
        }

        private int ForwardPort()
        {
            lock (gate)
            {
                var terminal = jumpGateway();
                if (terminal == null || !terminal.Ready)
                    throw new SshConnectionException("跳板 SSH 连接不可用，请先恢复首台服务器的连接。");
                if (terminal == routeTerminal && route != null && route.IsRunning) return route.Port;
                if (route != null) route.Dispose();
                route = null;
                route = terminal.Forward(profile.Host, profile.Port);
                routeTerminal = terminal;
                return route.Port;
            }
        }

        private void Verify(object sender, HostKeyEventArgs args)
        {
            string fingerprint = "SHA256:" + args.FingerPrintSHA256;
            lock (gate)
            {
                if (accepted == null)
                {
                    if (profile.MfaAccountId != Guid.Empty)
                    {
                        string trusted = ReadMfaHost();
                        if (trusted != null && trusted != fingerprint)
                            throw new SshConnectionException("已绑定 MFA 的服务器指纹发生变化。请核实服务器身份后，在会话设置中更新主机指纹。");
                        if (trusted == fingerprint || confirm(profile.Host + ":" + profile.Port, fingerprint))
                        {
                            if (trusted == null) RememberMfaHost(fingerprint);
                            accepted = fingerprint;
                        }
                    }
                    else if (profile.SkipHostKeyPrompt || confirm(profile.Host + ":" + profile.Port, fingerprint))
                        accepted = fingerprint;
                }
                args.CanTrust = accepted == fingerprint;
            }
        }

        internal static bool SameMfaBinding(SessionProfile first, SessionProfile second) =>
            first.Id == second.Id && first.MfaAccountId != Guid.Empty && first.MfaAccountId == second.MfaAccountId &&
            first.Port == second.Port && first.User == second.User &&
            String.Equals(first.Host, second.Host, StringComparison.OrdinalIgnoreCase);

        internal static string NormalizeHostFingerprint(string value)
        {
            const string prefix = "SHA256:";
            if (String.IsNullOrWhiteSpace(value)) return null;
            string fingerprint = value.Trim();
            if (!Regex.IsMatch(fingerprint, @"\ASHA256:[A-Za-z0-9+/]{43}=?\z"))
                throw new InvalidDataException("请输入完整的 SSH SHA256 主机指纹。");
            string hash = fingerprint.Substring(prefix.Length).TrimEnd('=');
            return prefix + Convert.ToBase64String(Convert.FromBase64String(hash + "=")).TrimEnd('=');
        }

        private string ReadMfaHost()
        {
            try
            {
                var saved = new SessionCatalogStore(ProfileStore.DataDirectory).Load().Sessions
                    .Find(item => SameMfaBinding(item, profile));
                return (saved == null ? profile.MfaHostFingerprint : saved.MfaHostFingerprint)?.TrimEnd('=');
            }
            catch (Exception error) when (MfaStore.IsReadError(error))
            {
                return profile.MfaHostFingerprint?.TrimEnd('=');
            }
        }

        private void RememberMfaHost(string fingerprint)
        {
            try
            {
                var store = new SessionCatalogStore(ProfileStore.DataDirectory);
                store.Update(catalog =>
                {
                    var saved = catalog.Sessions.Find(item => item.Id == profile.Id);
                    if (saved == null) throw new InvalidOperationException("会话未保存。");
                    if (!SameMfaBinding(saved, profile))
                        throw new SshConnectionException("会话的 MFA 设置已变更，请重新打开该会话。");
                    if (saved.MfaHostFingerprint != null && saved.MfaHostFingerprint.TrimEnd('=') != fingerprint)
                        throw new SshConnectionException("会话已保存不同的服务器指纹，请核实服务器身份后重连。");
                    saved.MfaHostFingerprint = fingerprint;
                });
            }
            catch (Exception error)
            {
                if (!MfaStore.IsReadError(error) && !(error is InvalidOperationException)) throw;
                // The current connection still uses the fingerprint the user just confirmed.
            }
        }

        public SshClient OpenShell()
        {
            return OpenShell(CancellationToken.None);
        }

        public SshClient OpenShell(CancellationToken cancellationToken)
        {
            return ConnectWithAuthentication(info => new SshClient(info), cancellationToken);
        }

        public SftpClient OpenSftp()
        {
            return OpenSftp(CancellationToken.None);
        }

        public SftpClient OpenSftp(CancellationToken cancellationToken)
        {
            return ConnectWithAuthentication(info => new SftpClient(info) { OperationTimeout = TimeSpan.FromSeconds(30) }, cancellationToken);
        }

        public ScpClient OpenScp()
        {
            return OpenScp(CancellationToken.None);
        }

        public ScpClient OpenScp(CancellationToken cancellationToken)
        {
            return ConnectWithAuthentication(info => new ScpClient(info, RemotePathTransformation.ShellQuote)
                { OperationTimeout = TimeSpan.FromSeconds(30) }, cancellationToken);
        }

        private T Connect<T>(T client, CancellationToken cancellationToken) where T : BaseClient
        {
            client.HostKeyReceived += delegate(object sender, HostKeyEventArgs args)
            {
                args.CanTrust = false;
                if (!cancellationToken.IsCancellationRequested) Verify(sender, args);
            };
            try
            {
                if (cancellationToken.CanBeCanceled) client.ConnectAsync(cancellationToken).GetAwaiter().GetResult();
                else client.Connect();
                return client;
            }
            catch { client.Dispose(); throw; }
        }

        public SshAccess Retain()
        {
            Interlocked.Increment(ref references);
            return this;
        }

        public void Dispose()
        {
            if (Interlocked.Decrement(ref references) != 0) return;
            try { if (key != null) key.Dispose(); }
            finally { if (route != null) route.Dispose(); }
        }
    }

    internal sealed class SshTerminal : InteractiveSession
    {
        private sealed class Transport
        {
            private readonly object gate = new object();
            private int references = 1;
            public readonly SshClient Client;
            public readonly JumpServerRouteCache JumpRoutes = new JumpServerRouteCache();
            public volatile bool Interrupted;

            public Transport(SshClient client)
            {
                Client = client;
                Client.ErrorOccurred += delegate { Interrupted = true; };
                Client.KeepAliveInterval = TimeSpan.FromSeconds(8);
            }

            public bool TryRetain()
            {
                lock (gate)
                {
                    // SSH.NET waits for a free channel when its local session limit is reached.
                    if (references == 0 || references >= Client.ConnectionInfo.MaxSessions || !Client.IsConnected)
                        return false;
                    references++;
                    return true;
                }
            }

            public void Release()
            {
                lock (gate)
                    if (--references != 0) return;
                Client.Dispose();
            }
        }

        private readonly SshAccess access;
        private Transport preferredTransport;
        private readonly CancellationTokenSource cancellation = new CancellationTokenSource();
        private readonly object cancellationGate = new object();
        private volatile Transport currentTransport;
        private volatile ZmodemRequest zmodem;
        private volatile int connectionStarted;
        private volatile bool closed;
        public volatile bool Authenticated;
        public bool AuthenticationRejected { get; private set; }
        public bool AwaitingAuthentication { get { return access.AwaitingAuthentication; } }
        public ZmodemRequest Zmodem { get { return zmodem; } }
        public int ConnectionElapsed { get { return unchecked(Environment.TickCount - connectionStarted); } }

        public SshTerminal(SshAccess access) : this(access, null) { }

        private SshTerminal(SshAccess access, Transport preferredTransport)
        {
            this.access = access;
            this.preferredTransport = preferredTransport;
        }

        public SshTerminal Duplicate() { return new SshTerminal(access, currentTransport); }

        public SftpClient OpenSftpChannel()
        {
            JumpServerRouteCache routes;
            return OpenSftpChannel(out routes);
        }

        public SftpClient OpenSftpChannel(out JumpServerRouteCache routes)
        {
            var transport = currentTransport;
            if (!Ready || Stopping || transport == null || !transport.TryRetain())
                throw new IOException("原 SSH 连接不可用，无法打开 SFTP 通道。");
            routes = transport.JumpRoutes;
            return new SharedSftpClient(transport.Client, transport.Release);
        }

        public SshForwardRoute Forward(string host, int port)
        {
            var transport = currentTransport;
            if (!Ready || Stopping || transport == null || !transport.TryRetain())
                throw new IOException("跳板 SSH 连接已不可用。");
            return new SshForwardRoute(transport.Client, host, port, transport.Release);
        }

        public bool CancelZmodem()
        {
            var transfer = zmodem;
            if (transfer == null) return false;
            transfer.Cancelled = true;
            return true;
        }

        protected override void OnStarting()
        {
            access.Retain();
            connectionStarted = Environment.TickCount;
        }

        public override void Stop()
        {
            if (Stopping) return;
            base.Stop();
            ThreadPool.QueueUserWorkItem(delegate
            {
                lock (cancellationGate)
                {
                    try { cancellation.Cancel(); }
                    catch (ObjectDisposedException) { }
                }
            });
        }

        protected override string ExplainError(Exception error)
        {
            if (error is OperationCanceledException || error is SshOperationTimeoutException) return "SSH 连接超时。";
            if (error is SshAuthenticationException)
            {
                CanRetryConnection = false;
                AuthenticationRejected = true;
                return "SSH 认证失败。" + error.Message;
            }
            var socket = error as SocketException ?? error.InnerException as SocketException;
            var connection = error as SshConnectionException;
            if (connection != null && (connection.DisconnectReason == DisconnectReason.HostKeyNotVerifiable ||
                connection.DisconnectReason == DisconnectReason.KeyExchangeFailed)) CanRetryConnection = false;
            if (WasReady && (socket != null || error is IOException ||
                (connection != null && connection.DisconnectReason == DisconnectReason.ConnectionLost))) TransportLost = true;
            if (socket != null && socket.SocketErrorCode == SocketError.ConnectionRefused)
                return "服务器拒绝连接。请检查端口和 SSH 服务。";
            if (!WasReady && (error is ObjectDisposedException || error.InnerException is ObjectDisposedException))
                return ConnectionElapsed >= 11000
                    ? "SSH 连接超时，服务器未完成握手。" : "SSH 握手期间连接已关闭。";
            return error.Message;
        }

        protected override void Run()
        {
            try { RunConnection(); }
            finally
            {
                lock (cancellationGate) cancellation.Dispose();
                access.Dispose();
            }
        }

        private void RunConnection()
        {
            var shared = preferredTransport;
            preferredTransport = null;
            if (shared != null && !Stopping)
            {
                if (RunSharedShell(shared) || Stopping) return;
                connectionStarted = Environment.TickCount;
                char[] notice = "[原 SSH 连接无法打开新终端，正在建立独立连接。]\r\n".ToCharArray();
                Append(notice, notice.Length);
            }
            if (Stopping) return;
            var client = access.OpenShell(cancellation.Token);
            Transport transport = null;
            try
            {
                if (Stopping) return;
                transport = new Transport(client);
                Size size = Dimensions;
                RunShell(transport, OpenChannel(client, size), size);
            }
            finally
            {
                if (transport == null) client.Dispose();
                else transport.Release();
            }
        }

        private bool RunSharedShell(Transport transport)
        {
            if (!transport.TryRetain()) return false;
            try
            {
                if (Stopping) return false;
                Size size = Dimensions;
                ShellStream shell;
                try { shell = OpenChannel(transport.Client, size); }
                catch (Exception error)
                {
                    if (!(error is SshException || error is IOException || error is SocketException ||
                        error is InvalidOperationException)) throw;
                    return false;
                }
                RunShell(transport, shell, size);
                return true;
            }
            finally { transport.Release(); }
        }

        private static ShellStream OpenChannel(SshClient client, Size size)
        {
            return client.CreateShellStream("xterm-256color", (uint)size.Width, (uint)size.Height, 0, 0, 65536);
        }

        private void RunShell(Transport transport, ShellStream shell, Size applied)
        {
            using (shell)
            {
                if (Stopping) return;
                var client = transport.Client;
                int orderly = 0;
                shell.Closed += delegate
                {
                    if (!transport.Interrupted && client.IsConnected) Interlocked.Exchange(ref orderly, 1);
                    closed = true;
                };
                currentTransport = transport;
                Authenticated = true;
                WasReady = Ready = true;
                var chars = new char[Encoding.UTF8.GetMaxCharCount(16384)];
                Decoder decoder = Encoding.UTF8.GetDecoder();
                var wire = new ZmodemWire(shell, () => shell.DataAvailable, () => closed || !client.IsConnected, () => Stopping);
                Action<byte[], int, int> text = (bytes, offset, count) =>
                    Append(chars, decoder.GetChars(bytes, offset, count, chars, 0));
                while (!Stopping)
                {
                    ZHeader header;
                    if (wire.ReadTerminal(text, out header))
                    {
                        RunZmodem(wire, header);
                        decoder.Reset();
                        continue;
                    }
                    if ((closed || !client.IsConnected) && !shell.DataAvailable) break;
                    if (!closed && client.IsConnected)
                    {
                        WritePending(shell);
                        Size current = Dimensions;
                        if (applied != current)
                        {
                            shell.ChangeWindowSize((uint)current.Width, (uint)current.Height, 0, 0);
                            applied = current;
                        }
                    }
                    if (!shell.DataAvailable) Thread.Sleep(10);
                }
                if (!Stopping && Volatile.Read(ref orderly) == 0 &&
                    (transport.Interrupted || !client.IsConnected)) TransportLost = true;
            }
        }

        private void RunZmodem(ZmodemWire wire, ZHeader header)
        {
            var request = new ZmodemRequest(header.Frame == ZFrame.Ready);
            zmodem = request;
            wire.Cancelled = () => request.Cancelled;
            try
            {
                int started = Environment.TickCount;
                while (request.Selection == null)
                {
                    wire.CheckCancellation();
                    if (unchecked(Environment.TickCount - started) >= 45000)
                        throw new IOException("等待选择传输文件超时。");
                    Thread.Sleep(30);
                }
                wire.Begin();
                var transfer = new ZmodemTransfer(wire, WriteTransferStatus);
                if (request.Upload) transfer.Upload(request.Selection, header);
                else transfer.Download(request.Selection[0]);
            }
            catch (OperationCanceledException)
            {
                wire.Abort();
                if (!Stopping) WriteTransferStatus("[ZMODEM 传输已取消]");
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is InvalidDataException || error is UnauthorizedAccessException ||
                    error is ArgumentException || error is NotSupportedException ||
                    error is System.Security.SecurityException)) throw;
                wire.Abort();
                WriteTransferStatus("[ZMODEM 传输失败] " + error.Message);
            }
            finally
            {
                wire.Cancelled = null;
                zmodem = null;
            }
        }

        private void WriteTransferStatus(string message)
        {
            var text = ("\r\n" + message + "\r\n").ToCharArray();
            Append(text, text.Length);
        }
    }
}
