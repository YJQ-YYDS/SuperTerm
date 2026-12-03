using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace SuperTerm
{
    internal static class TracertCommand
    {
        public const string Switch = "--superterm-tracert";
        private const string InvalidTimeout = "tracert 的 -w 需要正整数毫秒，例如 -w 1500。";

        public static string ValidateLine(string command)
        {
            var args = Regex.Matches(command, "\"[^\"]*\"|[^\\s\"]+").Cast<Match>()
                .Select(match => match.Value.Trim('"')).ToArray();
            if (args.Length == 0 || (!args[0].Equals("tracert", StringComparison.OrdinalIgnoreCase) &&
                !args[0].Equals("tracert.exe", StringComparison.OrdinalIgnoreCase)))
                return null;
            return Validate(args.Skip(1).ToArray());
        }

        private static string Validate(string[] args)
        {
            for (int index = 0; index < args.Length; index++)
            {
                if (!args[index].Equals("-w", StringComparison.OrdinalIgnoreCase) &&
                    !args[index].Equals("/w", StringComparison.OrdinalIgnoreCase))
                    continue;
                int wait;
                if (++index >= args.Length || !Int32.TryParse(args[index], NumberStyles.None, CultureInfo.InvariantCulture, out wait) || wait <= 0)
                    return InvalidTimeout;
            }
            return null;
        }

        public static int Run(string[] args)
        {
            if (!AttachConsole(unchecked((uint)-1))) return 1;
            using (var output = new StreamWriter(Console.OpenStandardOutput(), Console.OutputEncoding) { AutoFlush = true })
            {
                string error = Validate(args);
                if (error != null) { output.WriteLine(error); return 2; }
                try
                {
                    return RunInterruptibly(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "tracert.exe"),
                        String.Join(" ", args.Select(Quote))) { UseShellExecute = false });
                }
                catch (Exception failure) { output.WriteLine(failure.Message); return 1; }
            }
        }

        private static int RunInterruptibly(ProcessStartInfo info)
        {
            int interrupted = 0;
            ConsoleControlHandler handler = delegate(uint signal)
            {
                if (signal > 1) return false;
                Interlocked.Exchange(ref interrupted, 1);
                return true;
            };
            // start /b can pass down the console's Ctrl+C-ignore flag.
            if (!SetConsoleCtrlHandler(null, false) || !SetConsoleCtrlHandler(handler, true))
                throw new System.ComponentModel.Win32Exception();
            try
            {
                using (var process = Process.Start(info))
                {
                    while (Volatile.Read(ref interrupted) == 0 && !process.WaitForExit(50)) { }
                    if (Volatile.Read(ref interrupted) == 0) return process.ExitCode;
                    try { if (!process.HasExited) process.Kill(); }
                    catch (InvalidOperationException) { }
                    process.WaitForExit();
                    return 130;
                }
            }
            finally { SetConsoleCtrlHandler(handler, false); }
        }

        // Quote a single argv value for the Windows C runtime command-line parser.
        private static string Quote(string value)
        {
            return "\"" + Regex.Replace(value, @"(\\*)(""|$)", match =>
                match.Groups[1].Value + match.Groups[1].Value + (match.Groups[2].Value == "\"" ? "\\\"" : "")) + "\"";
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AttachConsole(uint processId);
        private delegate bool ConsoleControlHandler(uint controlType);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetConsoleCtrlHandler(ConsoleControlHandler handler, bool add);
    }
}
