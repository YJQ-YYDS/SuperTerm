using System;
using System.Collections.Generic;
using System.Linq;
using System.Drawing;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace SuperTerm
{
    internal static class QuickCommandHint
    {
        private static readonly Dictionary<string, string> Examples = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "ssh", "ssh root@192.168.1.1 22  或  ssh -p 22 root@192.168.1.1\r\n" +
                "也可输入 ssh 192.168.1.1，连接时填写用户名。省略端口时使用 22。" },
            { "telnet", "telnet 192.168.1.1 23" },
            { "sftp", "sftp user@192.168.1.1 22" },
            { "ftp", "ftp anonymous@ftp.example.com 21" },
            { "scp", "scp user@192.168.1.1 22" },
            { "rdp", "rdp user@192.168.1.1 3389" },
            { "ping", "ping 127.0.0.1  ·  ping -t 127.0.0.1\r\n测试连通性。-t 持续测试，可用 Ctrl+C 中断。" },
            { "tracert", "tracert -d -w 1500 192.168.1.1\r\n查看路由路径。-d 跳过名称解析，-w 指定每跳的等待毫秒数。" },
            { "nslookup", "nslookup example.com  ·  nslookup example.com DNS服务器地址\r\n查询域名解析结果。" },
            { "ipconfig", "ipconfig  ·  ipconfig /all\r\n查看本机 IP、网关和网卡配置。" },
            { "netstat", "netstat -ano\r\n显示连接、监听端口和进程 ID。" },
            { "pathping", "pathping -n example.com\r\n查看逐跳丢包情况。-n 跳过名称解析。" },
            { "route", "route print  ·  route print -4\r\n查看路由表。-4 只显示 IPv4 路由。" },
            { "arp", "arp -a\r\n查看本机缓存的 IPv4 地址与 MAC 地址。" },
            { "getmac", "getmac /v\r\n显示网卡名称和 MAC 地址。" },
            { "netsh", "netsh interface show interface\r\n查看网卡状态。" },
            { "curl", "curl -I https://example.com\r\n发送 HTTP HEAD 请求，查看响应头。" },
            { "dir", "dir /a  ·  dir \"C:\\Program Files\"\r\n列出本地目录中的文件。/a 包含隐藏项。" },
            { "cd", "cd  ·  cd /d \"D:\\Work\"\r\n查看或切换目录。/d 同时切换盘符。" },
            { "where", "where ping  ·  where python\r\n查找可执行文件在本机上的路径。" },
            { "hostname", "hostname\r\n查看本机计算机名。" },
            { "whoami", "whoami  ·  whoami /groups\r\n查看当前用户及所属组。" },
            { "tasklist", "tasklist  ·  tasklist /fi \"IMAGENAME eq cmd.exe\"\r\n查看本机进程，可按进程名筛选。" },
            { "systeminfo", "systeminfo\r\n查看 Windows 版本、内存和已安装的更新。" },
            { "sc", "sc query  ·  sc query w32time\r\n查看 Windows 服务和单个服务的状态。" },
            { "wevtutil", "wevtutil qe System /c:5 /rd:true /f:text\r\n从系统事件日志读取最近 5 条记录。" }
        };

        public const string Placeholder = "输入命令，例如 ssh、sftp、ping";

        public static string ForInput(string input) { return ForWindows(input, true); }

        public static string ForWindows(string input, bool builtInConnections)
        {
            string[] words = Arguments(input);
            if (words.Length == 0) return "";
            string command = words[0].ToLowerInvariant();
            bool explicitExe = command.EndsWith(".exe", StringComparison.Ordinal);
            if (explicitExe) command = command.Substring(0, command.Length - 4);
            NetworkProtocol transfer;
            if (builtInConnections && !explicitExe &&
                (SessionProfile.TryGetFileTransferProtocol(command, out transfer) || command == "rdp"))
            {
                if (!WaitingForArgument(words)) return "";
                if (words.Length == 2) return "用户名@主机（可直接输入主机）";
                if (words.Length == 3) return "可选端口，默认 " + SessionProfile.DefaultPort(command == "rdp" ? NetworkProtocol.Rdp : transfer);
                return "";
            }
            if (command == "ping" || command == "ssh" || command == "telnet")
            {
                if (!WaitingForArgument(words)) return "";
                if (command == "ping") return PingArgument(words, false);
                if (!explicitExe && builtInConnections) return ConnectionArgument(words, command == "ssh");
                if (command == "ssh") return ExampleArgument(words, command, "ssh root@192.168.1.1\r\nssh -p 22 root@192.168.1.1");
            }
            return ForExamples(words, command, Examples);
        }

        public static string ForExamples(string[] words, string command, IDictionary<string, string> examples)
        {
            string example;
            if (examples.TryGetValue(command, out example)) return WaitingForArgument(words) ? ExampleArgument(words, command, example) : "";
            if (words.Length != 1) return "";
            return String.Join(" / ", examples.Keys.Where(name => name.StartsWith(command,
                examples == Examples ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)).OrderBy(name => name).Take(3));
        }

        private static string ConnectionArgument(string[] words, bool ssh)
        {
            if (!ssh) return words.Length == 2 ? "主机名或 IP 地址" : words.Length == 3 ? "可选端口，默认 23" : "";
            if (words[1] == "-p")
            {
                if (words.Length == 3) return "端口，例如 22";
                return words.Length == 4 ? "用户名@主机（可直接输入主机）" : "";
            }
            if (words.Length == 2) return "用户名@主机（可直接输入主机）";
            if (words.Length == 3) return "可选端口，默认 22";
            return words.Length == 4 && words[2] == "-p" ? "端口，例如 22" : "";
        }

        public static string PingArgument(string[] words, bool linux)
        {
            bool hasTarget = false;
            for (int i = 1; i < words.Length - 1; i++)
            {
                string word = words[i];
                if (!word.StartsWith("-", StringComparison.Ordinal)) { hasTarget = true; continue; }
                string valueHint = word == (linux ? "-c" : "-n") ? "发送次数"
                    : word == (linux ? "-W" : "-w") ? (linux ? "超时秒数" : "超时毫秒数")
                    : linux && word == "-i" ? "间隔秒数" : "";
                if (valueHint.Length == 0) continue;
                if (++i == words.Length - 1) return valueHint;
            }
            return hasTarget ? "" : "目标主机或 IP 地址";
        }

        private static string ExampleArgument(string[] words, string command, string text)
        {
            int index = words.Length - 1;
            return String.Join(" / ", text.Split(new[] { "\r\n", "  ·  ", "  或  " }, StringSplitOptions.RemoveEmptyEntries)
                .Select(example => Arguments(example.Split('（')[0].TrimEnd()))
                .Where(parts => parts.Length > index && parts[0].Equals(command, StringComparison.OrdinalIgnoreCase))
                .Where(parts => Enumerable.Range(1, index - 1).All(i => !words[i].StartsWith("-", StringComparison.Ordinal) || words[i] == parts[i]))
                .Select(parts => parts[index])
                .Distinct().Take(2));
        }

        public static bool WaitingForArgument(string[] words) { return words.Length > 1 && words[words.Length - 1].Length == 0; }

        public static string[] Arguments(string input)
        {
            input = input.TrimStart();
            return input.Length == 0 ? new string[0] : Regex.Split(input, @"\s+");
        }

        public static string SupportedCommands(IEnumerable<string> commands)
        {
            var names = commands.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
            var lines = new List<string>();
            for (int index = 0; index < names.Length; index += 8)
                lines.Add(String.Join(" · ", names.Skip(index).Take(8)));
            return String.Join("\r\n", lines);
        }

        public static string WindowsCommands { get { return SupportedCommands(Examples.Keys); } }

        public static string CommandWord(string input)
        {
            input = input.TrimStart();
            int end = 0;
            while (end < input.Length && !Char.IsWhiteSpace(input[end])) end++;
            return input.Substring(0, end);
        }
    }

    internal sealed class CommandTextBox : TextBox
    {
        private string placeholder;
        private bool composing;

        public void SetPlaceholder(string value)
        {
            if (placeholder == value) return;
            placeholder = value;
            Invalidate();
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            Invalidate();
        }

        protected override void WndProc(ref Message message)
        {
            const int paint = 0x000f, printClient = 0x0318;
            const int startComposition = 0x010d, endComposition = 0x010e;
            if (message.Msg == startComposition || message.Msg == endComposition)
            {
                composing = message.Msg == startComposition;
                Invalidate();
            }
            base.WndProc(ref message);
            if (message.Msg != paint && message.Msg != printClient) return;
            if (composing || TextLength != 0 || String.IsNullOrEmpty(placeholder)) return;
            if (message.Msg == paint && IsHandleCreated)
            {
                using (var graphics = CreateGraphics()) DrawPlaceholder(graphics);
            }
            else if (message.Msg == printClient && message.WParam != IntPtr.Zero)
            {
                using (var graphics = Graphics.FromHdc(message.WParam)) DrawPlaceholder(graphics);
            }
        }

        private void DrawPlaceholder(Graphics graphics)
        {
            var bounds = ClientRectangle;
            bounds.X += 2;
            bounds.Width -= 2;
            if (bounds.Width > 0)
                TextRenderer.DrawText(graphics, placeholder, Font, bounds,
                    SystemInformation.HighContrast ? SystemColors.WindowText : Ui.Muted, Ui.TextFlags);
        }

        protected override bool ProcessCmdKey(ref Message message, Keys keyData)
        {
            if (keyData != (Keys.Control | Keys.Z)) return base.ProcessCmdKey(ref message, keyData);
            const long previousKeyState = 1L << 30;
            if ((message.LParam.ToInt64() & previousKeyState) == 0 && CanUndo) Undo();
            return true;
        }

    }
}
