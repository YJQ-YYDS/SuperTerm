using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace SuperTerm
{
    internal static class SshAuthenticationDiscovery
    {
        public const string Interactive = "交互认证";

        private sealed class AdvertisedMethod : AuthenticationMethod
        {
            private readonly string name;
            public override string Name { get { return name; } }
            public bool Offered { get; private set; }

            public AdvertisedMethod(string username, string name) : base(username) { this.name = name; }

            public override AuthenticationResult Authenticate(Session session)
            {
                // SSH.NET calls only methods offered in reply to its initial "none" request.
                // Record the offer without sending any password, key, or additional request.
                Offered = true;
                return AuthenticationResult.Failure;
            }
        }

        public static async Task<string[]> Detect(string host, int port, string user, CancellationToken cancellationToken)
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            using (var password = new AdvertisedMethod(user, "password"))
            using (var key = new AdvertisedMethod(user, "publickey"))
            using (var interactive = new AdvertisedMethod(user, "keyboard-interactive"))
            using (var client = new SshClient(new ConnectionInfo(host, port, user, password, key, interactive)
                { Timeout = TimeSpan.FromSeconds(3) }))
            {
                timeout.CancelAfter(3000);
                // The probe sends only the username. The real connection verifies the host key independently.
                client.HostKeyReceived += delegate(object sender, HostKeyEventArgs args) { args.CanTrust = true; };
                try { await client.ConnectAsync(timeout.Token).ConfigureAwait(false); }
                catch (SshAuthenticationException)
                {
                    var offered = new List<string>();
                    if (password.Offered) offered.Add("密码");
                    if (key.Offered) offered.Add("私钥");
                    if (interactive.Offered) offered.Add(Interactive);
                    return offered.ToArray();
                }
                catch (OperationCanceledException) { }
                catch (ObjectDisposedException) { } // The .NET Framework socket can close while cancellation unwinds.
                catch (SshException) { }
                catch (IOException) { }
                catch (SocketException) { }
                return null;
            }
        }
    }
}
