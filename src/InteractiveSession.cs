using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.IO;
using System.Net.Sockets;
using System.Text;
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
        private readonly SessionProfile profile;
        private readonly Func<string, string, bool> confirm;
        private readonly PrivateKeyFile key;
        private readonly string secret;
        private readonly object gate = new object();
        private string accepted;
        private int references = 1;

        public SshAccess(SessionProfile profile, string secret, Func<string, string, bool> confirm)
        {
            this.profile = profile.Copy();
            this.confirm = confirm;
            if (String.IsNullOrEmpty(profile.KeyPath))
                this.secret = secret;
            else
                key = PrivateKeyStore.Open(profile.KeyPath, secret);
        }

        private ConnectionInfo Connection()
        {
            AuthenticationMethod method = key == null
                ? (AuthenticationMethod)new PasswordAuthenticationMethod(profile.User, secret)
                : new PrivateKeyAuthenticationMethod(profile.User, key);
            return new ConnectionInfo(profile.Host, profile.Port, profile.User, method) { Timeout = TimeSpan.FromSeconds(12) };
        }

        private void Verify(object sender, HostKeyEventArgs args)
        {
            string fingerprint = "SHA256:" + args.FingerPrintSHA256;
            lock (gate)
            {
                if (accepted == null && (profile.SkipHostKeyPrompt || confirm(profile.Host + ":" + profile.Port, fingerprint)))
                    accepted = fingerprint;
                args.CanTrust = accepted == fingerprint;
            }
        }

        public SshClient OpenShell()
        {
            var client = new SshClient(Connection());
            client.HostKeyReceived += Verify;
            try { client.Connect(); return client; }
            catch { client.Dispose(); throw; }
        }

        public SshClient OpenShell(CancellationToken cancellationToken)
        {
            var client = new SshClient(Connection());
            client.HostKeyReceived += delegate(object sender, HostKeyEventArgs args)
            {
                if (!cancellationToken.IsCancellationRequested) Verify(sender, args);
            };
            try { client.ConnectAsync(cancellationToken).GetAwaiter().GetResult(); return client; }
            catch { client.Dispose(); throw; }
        }

        public SftpClient OpenSftp()
        {
            return OpenSftp(CancellationToken.None);
        }

        public SftpClient OpenSftp(CancellationToken cancellationToken)
        {
            var client = new SftpClient(Connection()) { OperationTimeout = TimeSpan.FromSeconds(30) };
            return ConnectTransfer(client, cancellationToken);
        }

        public ScpClient OpenScp()
        {
            return OpenScp(CancellationToken.None);
        }

        public ScpClient OpenScp(CancellationToken cancellationToken)
        {
            var client = new ScpClient(Connection(), RemotePathTransformation.ShellQuote) { OperationTimeout = TimeSpan.FromSeconds(30) };
            return ConnectTransfer(client, cancellationToken);
        }

        private T ConnectTransfer<T>(T client, CancellationToken cancellationToken) where T : BaseClient
        {
            client.HostKeyReceived += delegate(object sender, HostKeyEventArgs args)
            {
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
            if (Interlocked.Decrement(ref references) == 0 && key != null)
                key.Dispose();
        }
    }

    internal sealed class SshTerminal : InteractiveSession
    {
        private readonly SshAccess access;
        private readonly CancellationTokenSource cancellation = new CancellationTokenSource();
        private readonly object cancellationGate = new object();
        private int connectionStarted;
        private volatile bool closed;
        public volatile bool Authenticated;
        public bool AuthenticationRejected { get; private set; }

        public SshTerminal(SshAccess access) { this.access = access; }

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
                return unchecked(Environment.TickCount - connectionStarted) >= 11000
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
            using (var client = access.OpenShell(cancellation.Token))
            {
                if (Stopping) return;
                client.KeepAliveInterval = TimeSpan.FromSeconds(8);
                int interrupted = 0, orderly = 0;
                client.ErrorOccurred += delegate { Interlocked.Exchange(ref interrupted, 1); };
                Size applied = Dimensions;
                using (var shell = client.CreateShellStream("xterm-256color", (uint)applied.Width, (uint)applied.Height, 0, 0, 65536))
                {
                    shell.Closed += delegate
                    {
                        if (Volatile.Read(ref interrupted) == 0 && client.IsConnected) Interlocked.Exchange(ref orderly, 1);
                        closed = true;
                    };
                    Authenticated = true;
                    WasReady = Ready = true;
                    var bytes = new byte[8192];
                    var chars = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length)];
                    Decoder decoder = Encoding.UTF8.GetDecoder();
                    while (!Stopping && ((!closed && client.IsConnected) || shell.DataAvailable))
                    {
                        if (shell.DataAvailable)
                        {
                            int count = shell.Read(bytes, 0, bytes.Length);
                            if (count == 0) break;
                            Append(chars, decoder.GetChars(bytes, 0, count, chars, 0));
                        }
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
                        (Volatile.Read(ref interrupted) != 0 || !client.IsConnected)) TransportLost = true;
                }
            }
        }
    }
}
