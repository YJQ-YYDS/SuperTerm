using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace SuperTerm
{
    internal sealed class LocalConnectionRequests : IDisposable
    {
        public const string Switch = "--local-connect-request";
        private const int MaxBytes = 4096;
        private readonly NamedPipeServerStream server;
        private volatile bool disposed;
        private string request;
        public readonly string Id = Guid.NewGuid().ToString("N");

        public LocalConnectionRequests()
        {
            var access = new PipeSecurity();
            using (var user = WindowsIdentity.GetCurrent())
                access.AddAccessRule(new PipeAccessRule(user.User, PipeAccessRights.FullControl, AccessControlType.Allow));
            server = new NamedPipeServerStream(PipeName(Id), PipeDirection.In, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, MaxBytes, 0, access);
            try { Listen(); }
            catch { server.Dispose(); throw; }
        }

        public string Take() { return Interlocked.Exchange(ref request, null); }

        private static string PipeName(string id) { return "SuperTerm.LocalConnect." + id; }

        private void Listen() { server.BeginWaitForConnection(Receive, null); }

        private void Receive(IAsyncResult pending)
        {
            try
            {
                server.EndWaitForConnection(pending);
                var buffer = new byte[MaxBytes + 1];
                int length = 0;
                while (length < buffer.Length)
                {
                    int count = server.Read(buffer, length, buffer.Length - length);
                    if (count == 0) break;
                    length += count;
                }
                if (length <= MaxBytes)
                {
                    string command = Encoding.UTF8.GetString(buffer, 0, length);
                    if (IsConnectionCommand(QuickCommandHint.CommandWord(command)) && !command.Any(Char.IsControl))
                        Interlocked.CompareExchange(ref request, command, null);
                }
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            finally
            {
                if (!disposed)
                {
                    try { if (server.IsConnected) server.Disconnect(); Listen(); }
                    catch (IOException) { }
                    catch (ObjectDisposedException) { }
                }
            }
        }

        public static int Send(string[] args)
        {
            Guid id;
            if (args.Length < 3 || !Guid.TryParseExact(args[1], "N", out id) || !IsConnectionCommand(args[2])) return 2;
            byte[] line = Encoding.UTF8.GetBytes(String.Join(" ", args.Skip(2)));
            if (line.Length > MaxBytes) return 2;
            try
            {
                using (var client = new NamedPipeClientStream(".", PipeName(id.ToString("N")), PipeDirection.Out))
                {
                    client.Connect(1500);
                    client.Write(line, 0, line.Length);
                }
                return 0;
            }
            catch (IOException) { return 1; }
            catch (TimeoutException) { return 1; }
        }

        private static bool IsConnectionCommand(string word) { return word == "ssh" || word == "telnet"; }

        public void Dispose() { disposed = true; server.Dispose(); }
    }
}
