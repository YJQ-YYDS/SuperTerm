using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace SuperTerm
{
    internal enum LocalShell { Cmd, WindowsPowerShell, PowerShell, Wsl }

    internal sealed class LocalTerminal : InteractiveSession
    {
        private readonly bool useSuperTermPrompt;
        private volatile LocalConnectionRequests connectionRequests;
        private volatile uint processId;
        public LocalTerminal() : this(false) { }
        public LocalTerminal(bool useSuperTermPrompt) { this.useSuperTermPrompt = useSuperTermPrompt; }
        public LocalTerminal(LocalShell shell) { Shell = shell; }
        public LocalShell Shell { get; private set; }

        public LocalShell ActiveShell()
        {
            uint root = processId;
            if (root == 0 || !Ready || Stopping || Shell == LocalShell.Wsl) return Shell;
            var children = CaptureProcessTree();
            return children == null ? Shell : ActiveShell(children, root);
        }

        public static Dictionary<LocalTerminal, LocalShell> ActiveShells(LocalTerminal[] terminals)
        {
            var children = CaptureProcessTree();
            var result = new Dictionary<LocalTerminal, LocalShell>();
            if (children == null) return result;
            foreach (var terminal in terminals)
            {
                uint root = terminal.processId;
                if (root != 0 && terminal.Ready && !terminal.Stopping)
                    result.Add(terminal, terminal.ActiveShell(children, root));
            }
            return result;
        }

        private static Dictionary<uint, List<ProcessEntry>> CaptureProcessTree()
        {
            using (var snapshot = CreateToolhelp32Snapshot(2, 0))
            {
                if (snapshot.IsInvalid) return null;
                var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf(typeof(ProcessEntry)) };
                if (!Process32First(snapshot, ref entry)) return null;
                var children = new Dictionary<uint, List<ProcessEntry>>();
                do
                {
                    List<ProcessEntry> siblings;
                    if (!children.TryGetValue(entry.ParentId, out siblings))
                        children.Add(entry.ParentId, siblings = new List<ProcessEntry>());
                    siblings.Add(entry);
                } while (Process32Next(snapshot, ref entry));
                return children;
            }
        }

        private LocalShell ActiveShell(Dictionary<uint, List<ProcessEntry>> children, uint root)
        {
            var pending = new Queue<KeyValuePair<uint, int>>();
            var visited = new HashSet<uint> { root };
            pending.Enqueue(new KeyValuePair<uint, int>(root, 0));
            LocalShell result = Shell;
            int deepest = 0;
            uint selected = root;
            while (pending.Count != 0)
            {
                var parent = pending.Dequeue();
                List<ProcessEntry> descendants;
                if (!children.TryGetValue(parent.Key, out descendants)) continue;
                int depth = parent.Value + 1;
                foreach (var child in descendants)
                {
                    if (!visited.Add(child.Id)) continue;
                    pending.Enqueue(new KeyValuePair<uint, int>(child.Id, depth));
                    LocalShell shell;
                    if (!TryShell(child.Executable, out shell) || depth < deepest ||
                        (depth == deepest && child.Id <= selected)) continue;
                    result = shell;
                    deepest = depth;
                    selected = child.Id;
                }
            }
            return processId == root ? result : Shell;
        }

        private static bool TryShell(string executable, out LocalShell shell)
        {
            switch (executable.ToLowerInvariant())
            {
                case "cmd.exe": shell = LocalShell.Cmd; return true;
                case "powershell.exe": shell = LocalShell.WindowsPowerShell; return true;
                case "pwsh.exe": shell = LocalShell.PowerShell; return true;
                default: shell = LocalShell.Cmd; return false;
            }
        }

        public static string ShellName(LocalShell shell)
        {
            switch (shell)
            {
                case LocalShell.WindowsPowerShell: return "Windows PowerShell";
                case LocalShell.PowerShell: return "PowerShell 7";
                case LocalShell.Wsl: return "WSL";
                default: return "CMD";
            }
        }

        private static string ShellExecutable(LocalShell shell)
        {
            switch (shell)
            {
                case LocalShell.WindowsPowerShell:
                    return Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
                case LocalShell.PowerShell:
                    string installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"PowerShell\7\pwsh.exe");
                    if (File.Exists(installed)) return installed;
                    foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
                    {
                        string path = directory.Trim().Trim('"');
                        if (!Path.IsPathRooted(path)) continue;
                        string candidate = Path.Combine(path, "pwsh.exe");
                        if (File.Exists(candidate)) return candidate;
                    }
                    throw new FileNotFoundException("找不到 PowerShell 7（pwsh.exe）。");
                case LocalShell.Wsl:
                    string wsl = Path.Combine(Environment.SystemDirectory, "wsl.exe");
                    if (!File.Exists(wsl))
                        throw new FileNotFoundException("找不到 wsl.exe。请在 Windows 中启用 WSL 并配置 Linux 发行版。");
                    using (var distributions = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss"))
                    {
                        if (distributions == null || !(distributions.GetValue("DefaultDistribution") is string))
                            throw new InvalidOperationException("当前 Windows 用户还未设置默认 WSL 发行版。");
                    }
                    return wsl;
                default: return Path.Combine(Environment.SystemDirectory, "cmd.exe");
            }
        }

        public string TakeConnectionRequest()
        {
            var requests = connectionRequests;
            return requests == null ? null : requests.Take();
        }

        protected override void Run()
        {
            IntPtr console = IntPtr.Zero, attributes = IntPtr.Zero, job = IntPtr.Zero, environment = IntPtr.Zero;
            string commandDirectory = null;
            var process = new ProcessInfo();
            SafeFileHandle inputRead = null, inputWrite = null, outputRead = null, outputWrite = null;
            FileStream input = null;
            Thread reader = null, writer = null;
            bool initialized = false;
            try
            {
                string shell = ShellExecutable(Shell);
                if (!CreatePipe(out inputRead, out inputWrite, IntPtr.Zero, 0) ||
                    !CreatePipe(out outputRead, out outputWrite, IntPtr.Zero, 0))
                    throw new Win32Exception();
                Size applied = Dimensions;
                try { Marshal.ThrowExceptionForHR(CreatePseudoConsole(new Coordinate(applied), inputRead, outputWrite, 0, out console)); }
                catch (EntryPointNotFoundException) { throw new PlatformNotSupportedException("本地交互终端需要 Windows 10 1809 或更新版本。"); }
                inputRead.Dispose();
                outputWrite.Dispose();

                IntPtr bytes = IntPtr.Zero;
                InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref bytes);
                attributes = Marshal.AllocHGlobal(bytes);
                if (!InitializeProcThreadAttributeList(attributes, 1, 0, ref bytes))
                    throw new Win32Exception();
                initialized = true;
                if (!UpdateProcThreadAttribute(attributes, 0, new IntPtr(0x00020016), console,
                    new IntPtr(IntPtr.Size), IntPtr.Zero, IntPtr.Zero))
                    throw new Win32Exception();
                var startup = new StartupEx { Info = new Startup { Size = Marshal.SizeOf(typeof(StartupEx)) }, Attributes = attributes };
                string doskey = "\"" + Path.Combine(Environment.SystemDirectory, "doskey.exe") + "\"";
                string entry = typeof(Program).Assembly.Location;
                var command = new StringBuilder("\"" + shell + "\"");
                if (Shell == LocalShell.Cmd)
                    command.Append(" /d /q /s /k \"").Append(doskey).Append(" tracert=start \"\" /b /wait \"")
                        .Append(entry).Append("\" ").Append(TracertCommand.Switch).Append(" $*");
                else if (Shell != LocalShell.Wsl)
                    command.Append(" -NoLogo");
                if (useSuperTermPrompt)
                {
                    connectionRequests = new LocalConnectionRequests();
                    commandDirectory = Path.Combine(Path.GetTempPath(), "SuperTerm-" + connectionRequests.Id);
                    Directory.CreateDirectory(commandDirectory);
                    // CMD skips DOSKEY expansion for a line starting with a space. Keep those commands on the same connection path.
                    foreach (string protocol in new[] { "ssh", "telnet" })
                    {
                        command.Append(" & ").Append(doskey).Append(' ').Append(protocol).Append("=start \"\" /b /wait \"").Append(entry).Append("\" ")
                            .Append(LocalConnectionRequests.Switch).Append(' ').Append(connectionRequests.Id).Append(' ').Append(protocol).Append(" $*");
                        File.WriteAllText(Path.Combine(commandDirectory, protocol + ".cmd"),
                            "@start \"\" /b /wait \"%SUPERTERM_CONNECT_EXE%\" " + LocalConnectionRequests.Switch +
                            " %SUPERTERM_CONNECT_ID% " + protocol + " %*\r\n", Encoding.ASCII);
                    }
                    environment = ConnectionEnvironment(commandDirectory, entry, connectionRequests.Id);
                    command.Append(" & prompt SuperTerm$G$S");
                }
                if (Shell == LocalShell.Cmd) command.Append('"');
                var preferences = AppPreferences.Load();
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                string customDirectory;
                bool unavailable = !AppPreferences.TryLocalTerminalDirectory(preferences.LocalTerminalDirectory, out customDirectory);
                string workingDirectory = customDirectory.Length == 0 ? home : customDirectory;
                string commandLine = command.ToString();
                if (!CreateProcess(shell, command, IntPtr.Zero, IntPtr.Zero, false, 0x00080404,
                    environment, workingDirectory, ref startup, out process))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (customDirectory.Length == 0 || (error != 3 && error != 5 && error != 267))
                        throw new Win32Exception(error);
                    if (!CreateProcess(shell, new StringBuilder(commandLine), IntPtr.Zero, IntPtr.Zero, false, 0x00080404,
                        environment, home, ref startup, out process))
                        throw new Win32Exception();
                    unavailable = true;
                }
                if (unavailable)
                {
                    char[] notice = "[默认目录无法访问，已使用 Windows 用户目录]\r\n\r\n".ToCharArray();
                    Append(notice, notice.Length);
                }
                job = CreateJobObject(IntPtr.Zero, null);
                if (job != IntPtr.Zero && !AssignProcessToJobObject(job, process.Handle))
                {
                    CloseHandle(job);
                    job = IntPtr.Zero;
                }
                if (ResumeThread(process.Thread) == UInt32.MaxValue)
                    throw new Win32Exception();

                input = new FileStream(inputWrite, FileAccess.Write);
                reader = new Thread(delegate()
                {
                    try
                    {
                        using (var stream = new FileStream(outputRead, FileAccess.Read))
                        using (var text = new StreamReader(stream, new UTF8Encoding(false)))
                        {
                            var buffer = new char[4096];
                            int count;
                            while ((count = text.Read(buffer, 0, buffer.Length)) != 0) Append(buffer, count);
                        }
                    }
                    catch (IOException) { }
                    catch (ObjectDisposedException) { }
                }) { IsBackground = true };
                reader.Start();
                writer = new Thread(delegate()
                {
                    try
                    {
                        while (!Stopping && WaitForSingleObject(process.Handle, 10) == 258)
                            WritePending(input);
                    }
                    catch (IOException) { }
                    catch (ObjectDisposedException) { }
                }) { IsBackground = true };
                writer.Start();
                processId = process.Id;
                Ready = true;
                while (!Stopping && WaitForSingleObject(process.Handle, 15) == 258)
                {
                    Size current = Dimensions;
                    if (applied != current)
                    {
                        if (ResizePseudoConsole(console, new Coordinate(current)) >= 0)
                            applied = current;
                    }
                }
                uint exitCode;
                if (Shell == LocalShell.Wsl && !Stopping && GetExitCodeProcess(process.Handle, out exitCode) && exitCode != 0)
                    throw new InvalidOperationException("WSL 启动或运行失败。请查看上方输出并确认 Windows 已配置默认 Linux 发行版。");
            }
            finally
            {
                processId = 0;
                if (connectionRequests != null) connectionRequests.Dispose();
                bool jobTerminated = job != IntPtr.Zero && TerminateJobObject(job, 0);
                if (job != IntPtr.Zero) CloseHandle(job);
                if (!jobTerminated && process.Handle != IntPtr.Zero && WaitForSingleObject(process.Handle, 0) == 258)
                    TerminateProcess(process.Handle, 0);
                if (console != IntPtr.Zero) ClosePseudoConsole(console);
                if (writer != null) writer.Join(1000);
                if (input != null) input.Dispose();
                if (reader != null) reader.Join(1000);
                if (process.Handle != IntPtr.Zero) CloseHandle(process.Handle);
                if (process.Thread != IntPtr.Zero) CloseHandle(process.Thread);
                if (initialized) DeleteProcThreadAttributeList(attributes);
                if (attributes != IntPtr.Zero) Marshal.FreeHGlobal(attributes);
                if (inputRead != null) inputRead.Dispose();
                if (inputWrite != null) inputWrite.Dispose();
                if (outputRead != null) outputRead.Dispose();
                if (outputWrite != null) outputWrite.Dispose();
                if (environment != IntPtr.Zero) Marshal.FreeHGlobal(environment);
                if (commandDirectory != null)
                {
                    try
                    {
                        File.Delete(Path.Combine(commandDirectory, "ssh.cmd"));
                        File.Delete(Path.Combine(commandDirectory, "telnet.cmd"));
                        Directory.Delete(commandDirectory);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        private static IntPtr ConnectionEnvironment(string directory, string entry, string requestId)
        {
            var variables = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (DictionaryEntry variable in Environment.GetEnvironmentVariables())
                variables[(string)variable.Key] = (string)variable.Value;
            variables["PATH"] = directory + ";" + Environment.GetEnvironmentVariable("PATH");
            variables["SUPERTERM_CONNECT_EXE"] = entry;
            variables["SUPERTERM_CONNECT_ID"] = requestId;
            var block = new StringBuilder();
            foreach (var variable in variables)
                block.Append(variable.Key).Append('=').Append(variable.Value).Append('\0');
            block.Append('\0');
            return Marshal.StringToHGlobalUni(block.ToString());
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Coordinate
        {
            public short Width, Height;
            public Coordinate(Size size) { Width = (short)size.Width; Height = (short)size.Height; }
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Startup
        {
            public int Size;
            public string Reserved, Desktop, Title;
            public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
            public short Show, ReservedBytes;
            public IntPtr ReservedPointer, Input, Output, Error;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct StartupEx { public Startup Info; public IntPtr Attributes; }
        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInfo { public IntPtr Handle, Thread; public uint Id, ThreadId; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ProcessEntry
        {
            public uint Size, Usage, Id;
            public UIntPtr HeapId;
            public uint ModuleId, ThreadCount, ParentId;
            public int Priority;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Executable;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint processId);
        [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", CharSet = CharSet.Unicode)]
        private static extern bool Process32First(SafeFileHandle snapshot, ref ProcessEntry entry);
        [DllImport("kernel32.dll", EntryPoint = "Process32NextW", CharSet = CharSet.Unicode)]
        private static extern bool Process32Next(SafeFileHandle snapshot, ref ProcessEntry entry);

        [DllImport("kernel32.dll")]
        private static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, IntPtr attributes, int size);
        [DllImport("kernel32.dll")]
        private static extern int CreatePseudoConsole(Coordinate size, SafeFileHandle input, SafeFileHandle output, uint flags, out IntPtr console);
        [DllImport("kernel32.dll")]
        private static extern int ResizePseudoConsole(IntPtr console, Coordinate size);
        [DllImport("kernel32.dll")]
        private static extern void ClosePseudoConsole(IntPtr console);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr old, IntPtr oldSize);
        [DllImport("kernel32.dll")]
        private static extern void DeleteProcThreadAttributeList(IntPtr list);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcess(string application, StringBuilder command, IntPtr processAttributes, IntPtr threadAttributes,
            bool inherit, uint flags, IntPtr environment, string directory, ref StartupEx startup, out ProcessInfo process);
        [DllImport("kernel32.dll")]
        private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
        [DllImport("kernel32.dll")]
        private static extern bool TerminateProcess(IntPtr handle, uint code);
        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll")]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll")]
        private static extern bool TerminateJobObject(IntPtr job, uint exitCode);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint ResumeThread(IntPtr thread);
    }
}
