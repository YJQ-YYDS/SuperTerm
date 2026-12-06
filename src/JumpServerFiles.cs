using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace SuperTerm
{
    internal sealed class JumpServerRouteCache
    {
        internal sealed class Route
        {
            public readonly JumpServerTarget Target;
            public readonly string Asset;
            public readonly string Root;
            public readonly long CachedAt = System.Diagnostics.Stopwatch.GetTimestamp();

            public Route(JumpServerTarget target, string asset, string root)
            {
                Target = target;
                Asset = asset;
                Root = root;
            }
        }

        private Route last;

        public Route Find(JumpServerTarget target)
        {
            var route = Volatile.Read(ref last);
            return route != null && ReferenceEquals(route.Target, target) &&
                System.Diagnostics.Stopwatch.GetTimestamp() - route.CachedAt < 30 * System.Diagnostics.Stopwatch.Frequency ? route : null;
        }

        public void Set(Route route) { Volatile.Write(ref last, route); }
        public void Invalidate(Route route) { Interlocked.CompareExchange(ref last, null, route); }
    }

    internal sealed partial class RemoteFiles
    {
        private string jumpServerRoot;
        private bool jumpServerSftp;
        private JumpDirectoryPreparation jumpPreparation;

        private sealed class JumpDirectoryPreparation
        {
            private readonly CancellationTokenSource cancellation = new CancellationTokenSource();
            private readonly object gate = new object();
            private bool finished;
            private long listedAt;
            private readonly Task<RemoteDirectory> listing;

            public JumpDirectoryPreparation(RemoteFiles files)
            {
                listing = Task.Run(() =>
                {
                    try
                    {
                        var directory = files.ReadJumpServerDirectory(null, cancellation.Token);
                        listedAt = Stopwatch.GetTimestamp();
                        return directory;
                    }
                    finally
                    {
                        lock (gate)
                        {
                            finished = true;
                            cancellation.Dispose();
                        }
                    }
                });
            }

            public RemoteDirectory Read(CancellationToken token)
            {
                using (token.Register(Cancel))
                {
                    var directory = listing.GetAwaiter().GetResult();
                    token.ThrowIfCancellationRequested();
                    return Stopwatch.GetTimestamp() - listedAt <= 2 * Stopwatch.Frequency ? directory : null;
                }
            }

            public void Abandon()
            {
                Task.Run(() =>
                {
                    Cancel();
                    try { listing.GetAwaiter().GetResult(); }
                    catch (Exception) { }
                });
            }

            private void Cancel()
            {
                lock (gate)
                    if (!finished) cancellation.Cancel();
            }
        }

        public void PrepareJumpDirectory()
        {
            jumpPreparation = new JumpDirectoryPreparation(this);
        }

        private RemoteDirectory ReadJumpServerDirectory(string directory, CancellationToken cancellation)
        {
            using (var lease = OpenSftp(cancellation))
            using (cancellation.Register(lease.Interrupt))
                return ListJumpServer(lease.Client, directory);
        }

        private RemoteDirectory ListPreparedJumpDirectory(string directory, CancellationToken cancellation)
        {
            var preparation = Interlocked.Exchange(ref jumpPreparation, null);
            if (preparation != null)
            {
                if (String.IsNullOrWhiteSpace(directory))
                {
                    var entries = preparation.Read(cancellation);
                    if (entries != null) return entries;
                }
                else preparation.Abandon();
            }
            return ReadJumpServerDirectory(directory, cancellation);
        }
        public bool IsJumpServer { get { return jumpServerSftp; } }

        public bool IsJumpUploadRoot(string directory)
        {
            return jumpServerRoot != null && String.Equals(directory, jumpServerRoot, StringComparison.Ordinal);
        }

        public RemoteFiles ReuseJumpServer(JumpServerTarget target, Func<SshTerminal> getTerminal)
        {
            jumpServerSftp = true;
            sftpCache = new SftpConnectionCache(cancellation =>
            {
                cancellation.ThrowIfCancellationRequested();
                var terminal = getTerminal();
                if (terminal == null || !terminal.Ready)
                    throw new IOException("原 JumpServer SSH 连接已断开，请重新进入目标后再打开文件传输。");
                JumpServerRouteCache routes;
                var client = terminal.OpenSftpChannel(out routes);
                try
                {
                    using (cancellation.Register(() => client.Dispose()))
                    {
                        var route = ValidateCachedRoute(client, routes, target, cancellation);
                        if (route == null)
                        {
                            string asset = FindJumpServerAsset(client, target, cancellation);
                            route = new JumpServerRouteCache.Route(target, asset, ResolveJumpServerAccount(client, target, asset));
                            routes.Set(route);
                        }
                        cancellation.ThrowIfCancellationRequested();
                        if (jumpServerRoot != null && !String.Equals(jumpServerRoot, route.Root, StringComparison.Ordinal))
                            throw new IOException("JumpServer 的资产路径已变化，请重新打开目标的文件传输。");
                        jumpServerRoot = route.Root;
                    }
                    return client;
                }
                catch
                {
                    client.Dispose();
                    throw;
                }
            });
            return this;
        }

        private RemoteDirectory ListJumpServer(SftpClient client, string directory)
        {
            string path = String.IsNullOrWhiteSpace(directory) ? jumpServerRoot : NormalizePath(directory);
            if (path != jumpServerRoot && !path.StartsWith(jumpServerRoot + "/", StringComparison.Ordinal))
                throw new IOException("当前传输窗口只能浏览已确认的 JumpServer 目标目录。");
            // Koko's absolute paths are already canonical in the gateway's virtual filesystem.
            return new RemoteDirectory(path, client.ListDirectory(path)
                .Where(item => item.Name != "." && item.Name != "..").Select(FromSftp).ToArray());
        }

        private static JumpServerRouteCache.Route ValidateCachedRoute(SftpClient client, JumpServerRouteCache routes,
            JumpServerTarget target, CancellationToken cancellation)
        {
            var route = routes.Find(target);
            if (route == null) return null;
            try
            {
                cancellation.ThrowIfCancellationRequested();
                if (String.Equals(ResolveJumpServerAccount(client, target, route.Asset), route.Root, StringComparison.Ordinal))
                    return route;
            }
            catch (SftpPathNotFoundException) { }
            catch (SftpPermissionDeniedException) { }
            catch (IOException) { }
            routes.Invalidate(route);
            return null;
        }

        private static string FindJumpServerAsset(SftpClient client, JumpServerTarget target, CancellationToken cancellation)
        {
            string hostname = target.Hostname.Replace('/', '_');
            var nodes = new Queue<string>();
            nodes.Enqueue("/");
            string assetPath = null;
            string suffixedPath = null;
            bool conflictingSuffix = false;
            const int parallelDirectories = 8;
            using (var search = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            using (search.Token.Register(() => client.Dispose()))
            {
                search.CancelAfter(TimeSpan.FromSeconds(25));
                while (nodes.Count > 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var batch = new Task<ISftpFile[]>[Math.Min(nodes.Count, parallelDirectories)];
                    for (int index = 0; index < batch.Length; index++)
                    {
                        string node = nodes.Dequeue();
                        batch[index] = Task.Run(() => client.ListDirectory(node).ToArray(), search.Token);
                    }
                    ISftpFile[][] directories;
                    try { directories = Task.WhenAll(batch).GetAwaiter().GetResult(); }
                    catch (Exception)
                    {
                        if (!search.IsCancellationRequested) throw;
                        cancellation.ThrowIfCancellationRequested();
                        throw new IOException("查找 JumpServer 资产超时，未能确认唯一目标。");
                    }
                    foreach (var entry in directories.SelectMany(entries => entries))
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (!entry.IsDirectory || entry.IsSymbolicLink || entry.Name == "." || entry.Name == ".." ||
                            entry.Name == "_Search" || entry.Name.IndexOf('/') >= 0) continue;
                        // Koko lists asset nodes as 0644 before loading system users. Grouping nodes are 0444.
                        if (!entry.OwnerCanWrite)
                        {
                            nodes.Enqueue(entry.FullName);
                            continue;
                        }
                        if (MatchesKokoName(entry.Name, hostname))
                        {
                            if (assetPath != null || !String.Equals(entry.Name, hostname, StringComparison.OrdinalIgnoreCase))
                                throw new IOException("JumpServer 中存在同名或重名编号资产，无法确认当前目标。");
                            assetPath = entry.FullName;
                        }
                        else if (entry.Name.StartsWith(hostname + "~", StringComparison.OrdinalIgnoreCase) &&
                            entry.Name.Length > hostname.Length + 1)
                        {
                            // Some inventories append an identifier to the hostname exposed by the shell.
                            if (suffixedPath != null || entry.Name.EndsWith("_", StringComparison.Ordinal)) conflictingSuffix = true;
                            suffixedPath = entry.FullName;
                        }
                    }
                }
            }
            if (assetPath == null)
            {
                if (conflictingSuffix)
                    throw new IOException("JumpServer 中有多个可能匹配的资产，请用完整资产名称登录后再打开文件传输。");
                assetPath = suffixedPath;
                if (assetPath == null)
                    throw new IOException("JumpServer 的 SFTP 目录中找不到资产 " + target.Hostname + "。请确认资产名称和文件传输授权。");
            }
            cancellation.ThrowIfCancellationRequested();
            return assetPath;
        }

        private static string ResolveJumpServerAccount(SftpClient client, JumpServerTarget target, string assetPath)
        {
            string account = target.Account.Replace('/', '_');
            // Stat loads the system users. Koko exposes multiple accounts as separate paths.
            var attributes = client.GetAttributes(assetPath);
            if (!attributes.IsDirectory || attributes.IsSymbolicLink)
                throw new IOException("JumpServer 的资产目录已变化，请重新确认目标。");
            if (attributes.OwnerCanWrite) return assetPath;
            var accounts = client.ListDirectory(assetPath).Where(item => item.IsDirectory && !item.IsSymbolicLink &&
                MatchesKokoName(item.Name, account)).ToArray();
            if (accounts.Length != 1 || accounts[0].Name != account || account == "." || account == "..")
                throw new IOException("无法确认目标资产的系统用户 " + target.Account + "，请检查 JumpServer 的账号和文件传输授权。");
            return accounts[0].FullName;
        }

        private static bool MatchesKokoName(string name, string expected)
        {
            return String.Equals(name, expected, StringComparison.OrdinalIgnoreCase) ||
                (name.StartsWith(expected, StringComparison.OrdinalIgnoreCase) && name.Length > expected.Length &&
                    name.Skip(expected.Length).All(character => character == '_'));
        }
    }
}
