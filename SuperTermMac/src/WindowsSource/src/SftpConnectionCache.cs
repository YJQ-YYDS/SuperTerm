using System;
using System.Threading;
using Renci.SshNet;

namespace SuperTerm
{
    internal sealed class SftpUse : IDisposable
    {
        private readonly Action<bool> release;
        private bool discard;
        public readonly SftpClient Client;

        public SftpUse(SftpClient client, Action<bool> release)
        {
            Client = client;
            this.release = release;
        }

        public void Interrupt()
        {
            discard = true;
            try { Client.Dispose(); }
            catch (Exception) { }
        }

        public void Dispose() { release(discard); }
    }

    internal sealed class SftpConnectionCache : IDisposable
    {
        private readonly SemaphoreSlim gate = new SemaphoreSlim(1);
        private readonly Func<CancellationToken, SftpClient> connect;
        private SftpClient client;
        private int disposed;

        public SftpConnectionCache(Func<CancellationToken, SftpClient> connect) { this.connect = connect; }

        public SftpUse Open(CancellationToken cancellation)
        {
            gate.Wait(cancellation);
            try
            {
                if (Volatile.Read(ref disposed) != 0) throw new ObjectDisposedException("SFTP");
                if (client == null || !client.IsConnected)
                {
                    ClearClient();
                    client = connect(cancellation);
                }
                return new SftpUse(client, Release);
            }
            catch
            {
                Release(false);
                throw;
            }
        }

        private void Release(bool discard)
        {
            try { if (discard || Volatile.Read(ref disposed) != 0) ClearClient(); }
            finally { gate.Release(); }
            if (Volatile.Read(ref disposed) != 0) ClearWhenIdle();
        }

        private void ClearClient()
        {
            var previous = client;
            client = null;
            if (previous != null) previous.Dispose();
        }

        public void Reset(CancellationToken cancellation)
        {
            gate.Wait(cancellation);
            try { ClearClient(); }
            finally { Release(false); }
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref disposed, 1);
            ClearWhenIdle();
        }

        private void ClearWhenIdle()
        {
            if (!gate.Wait(0)) return;
            try { ClearClient(); }
            finally { gate.Release(); }
        }
    }
}
