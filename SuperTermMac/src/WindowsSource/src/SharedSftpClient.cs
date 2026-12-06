using System;
using System.IO;
using System.Reflection;
using Renci.SshNet;

namespace SuperTerm
{
    // SSH.NET 2026.0.1 exposes session channels internally. The SSH terminal owns the session.
    internal sealed class SharedSftpClient : SftpClient
    {
        private static readonly PropertyInfo SessionProperty = typeof(BaseClient).GetProperty("Session",
            BindingFlags.Instance | BindingFlags.NonPublic);
        private Action releaseTransport;

        public SharedSftpClient(SshClient source, Action releaseTransport) : base(source.ConnectionInfo)
        {
            this.releaseTransport = releaseTransport;
            OperationTimeout = TimeSpan.FromSeconds(30);
            try
            {
                object session = SessionProperty == null ? null : SessionProperty.GetValue(source, null);
                if (session == null) throw new IOException("原 SSH 连接已断开，无法打开文件传输。");
                SessionProperty.SetValue(this, session, null);
                base.OnConnected();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (!disposing) { base.Dispose(false); return; }
            var release = System.Threading.Interlocked.Exchange(ref releaseTransport, null);
            if (release == null) return;
            try
            {
                // BaseClient owns any session still attached when it is disposed.
                if (SessionProperty != null) SessionProperty.SetValue(this, null, null);
                base.Dispose(true);
            }
            finally { release(); }
        }
    }
}
