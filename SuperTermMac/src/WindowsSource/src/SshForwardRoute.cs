using System;
using System.Threading;
using Renci.SshNet;

namespace SuperTerm
{
    internal sealed class SshForwardRoute : IDisposable
    {
        private readonly SshClient client;
        private readonly ForwardedPortLocal forward;
        private readonly Action release;
        private int disposed;

        public SshForwardRoute(SshClient client, string host, int port, Action release)
        {
            this.client = client;
            this.release = release;
            forward = new ForwardedPortLocal("127.0.0.1", 0, host, (uint)port);
            try
            {
                client.AddForwardedPort(forward);
                forward.Start();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public int Port { get { return (int)forward.BoundPort; } }
        public bool IsRunning { get { return client.IsConnected && forward.IsStarted; } }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            try
            {
                try { client.RemoveForwardedPort(forward); }
                catch (InvalidOperationException) { }
            }
            finally
            {
                try { forward.Dispose(); }
                finally { release(); }
            }
        }
    }
}
