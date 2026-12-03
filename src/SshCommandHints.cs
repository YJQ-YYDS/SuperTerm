using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed class SshCommandHints : TableLayoutPanel
    {
        private static readonly Dictionary<string, string> Examples = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "ping", "ping -c 4 example.com  （发送 4 个数据包）\r\nping -i 2 -W 3 example.com  （间隔 2 秒，每次等待 3 秒）" },
            { "traceroute", "traceroute -n -m 20 example.com  （数字地址，最多 20 跳）\r\ntracepath example.com  （查看路径和路径 MTU）" },
            { "iperf3", "iperf3 -s  （在测试服务端监听）\r\niperf3 -c SERVER -t 10 -P 4  （运行 10 秒，4 路 TCP 流）\r\niperf3 -c SERVER -R -p 5201  （反向测试，指定端口）" },
            { "ip", "ip -br addr  （简要显示接口和地址）\r\nip route show  （显示路由表）" },
            { "ss", "ss -lnt  （显示监听的 TCP 端口）\r\nss -lnu  （显示监听的 UDP 端口）" },
            { "ls", "ls -lah  （详细列表，含隐藏文件，可读大小）\r\nls -lt  （按修改时间排序）" },
            { "df", "df -h  （可读的磁盘容量）\r\ndf -i  （查看 inode 使用量）" },
            { "top", "top  （实时查看进程）\r\n在 top 内按 P 按 CPU 排序，M 按内存排序，q 退出。" },
            { "htop", "htop  （交互查看进程）\r\nF3 搜索，F6 选择排序字段，q 退出。" },
            { "dig", "dig example.com A  （查 IPv4 地址）\r\ndig +short example.com AAAA  （仅显示 IPv6 查询结果）" },
            { "nslookup", "nslookup example.com  （查询域名）\r\nnslookup -type=MX example.com  （查询邮件交换记录）" },
            { "host", "host example.com  （解析地址）\r\nhost -t TXT example.com  （查询 TXT 记录）" },
            { "mtr", "mtr -n -r -c 5 example.com\r\n使用数字地址，执行 5 轮并输出逐跳统计。" },
            { "curl", "curl -I https://example.com  （查看响应头）\r\ncurl --connect-timeout 5 https://example.com  （连接超时 5 秒）" },
            { "wget", "wget --spider https://example.com  （检查资源是否存在）\r\nwget -O page.html https://example.com  （保存到指定文件）" },
            { "tcpdump", "tcpdump -D  （列出可抓包的接口）\r\ntcpdump -i INTERFACE -nn -c 10  （抓取 10 个包，使用数字地址）" },
            { "ethtool", "ethtool INTERFACE  （查看速率、双工与连接状态）\r\nethtool -i INTERFACE  （查看网卡驱动）" },
            { "hostname", "hostname  （查看主机名）\r\nhostname -f  （查看完整域名）" },
            { "uname", "uname -a  （查看内核及架构信息）\r\nuname -r  （查看内核版本）" },
            { "uptime", "uptime  （查看运行时长及负载）\r\nuptime -p  （显示可读的运行时长）" },
            { "free", "free -h  （查看内存和交换空间）\r\nfree -m  （以 MiB 显示）" },
            { "ps", "ps aux  （查看全部进程）\r\nps -p PID -o pid,user,%cpu,%mem,cmd  （查看指定进程）" },
            { "du", "du -sh .  （当前目录总大小）\r\ndu -h --max-depth=1 .  （查看各一级子目录大小）" },
            { "lsblk", "lsblk -f  （列出块设备和文件系统）\r\nlsblk -o NAME,SIZE,TYPE,MOUNTPOINT  （选择输出列）" },
            { "find", "find . -type f -name '*.log'  （查找日志文件）\r\nfind . -type d -maxdepth 2  （列出两层以内的目录）" },
            { "grep", "grep -in 'error' app.log  （忽略大小写并显示行号）\r\ngrep -r 'error' ./logs  （递归搜索目录）" },
            { "tail", "tail -n 50 app.log  （读取最后 50 行）\r\ntail -f app.log  （持续显示追加内容）" },
            { "dmesg", "dmesg -T  （以可读时间显示内核消息）\r\ndmesg --level=err,warn  （查看错误和警告）" },
            { "systemctl", "systemctl status SERVICE  （查看服务状态）\r\nsystemctl --failed  （列出失败的单元）" },
            { "journalctl", "journalctl -u SERVICE -n 50  （读取服务最近 50 条日志）\r\njournalctl -b -p warning  （查看本次启动的警告及更高级别日志）" },
            { "whoami", "whoami  （查看当前用户名）\r\nid  （查看 UID、GID 和用户组）" },
            { "id", "id  （查看 UID、GID 和用户组）\r\nid -un  （查看当前用户名）" },
            { "chmod", "chmod u+x script.sh  （给文件所有者增加执行权限）\r\nchmod go-rwx private.txt  （移除组成员和其他人的权限）" },
            { "tar", "tar -czf archive.tar.gz directory/  （打包并压缩）\r\ntar -tzf archive.tar.gz  （列出归档内容）" }
        };
        private static readonly string[] Aliases = { "tracert", "tracepath" };
        public static string LinuxCommands { get { return QuickCommandHint.SupportedCommands(Examples.Keys.Concat(Aliases)); } }

        public static string ForTerminalInput(string input)
        {
            string[] words = QuickCommandHint.Arguments(input);
            if (words.Length == 0) return "";
            if (words[0] == "ping") return QuickCommandHint.WaitingForArgument(words) ? QuickCommandHint.PingArgument(words, true) : "";
            if (Aliases.Contains(words[0])) return words.Length == 2 && QuickCommandHint.WaitingForArgument(words) ? "目标主机或 IP 地址" : "";
            return QuickCommandHint.ForExamples(words, words[0], Examples);
        }

        private readonly TextBox command = new TextBox { AccessibleName = "查询 Linux 命令参数", MaxLength = 256,
            Anchor = AnchorStyles.Left | AnchorStyles.Right };
        private readonly TextBox examples = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
            AccessibleName = "Linux 命令参数示例", BackColor = Ui.Field, ForeColor = Ui.Ink, Dock = DockStyle.Fill };

        public SshCommandHints(Action close)
        {
            Dock = DockStyle.Top;
            Height = 122;
            BackColor = Ui.Shell;
            Padding = new Padding(6, 1, 6, 4);
            ColumnCount = 3;
            RowCount = 2;
            ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 82));
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 31));
            RowStyles.Add(new RowStyle(SizeType.Absolute, 33));
            RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var title = Ui.Label("Linux 命令", Ui.Ink);
            title.Anchor = AnchorStyles.Left;
            var dismiss = Ui.Button("", ButtonKind.Caption, Glyph.Close);
            dismiss.AccessibleName = "关闭命令提示";
            dismiss.Dock = DockStyle.Fill;
            dismiss.Click += delegate { close(); };
            Controls.Add(title, 0, 0);
            Controls.Add(command, 1, 0);
            Controls.Add(dismiss, 2, 0);
            Controls.Add(examples, 0, 1);
            SetColumnSpan(examples, 3);
            command.TextChanged += delegate { examples.Text = ForInput(command.Text); };
            examples.Text = ForInput("");
        }

        public void FocusQuery() { command.Focus(); command.SelectAll(); }

        private static string ForInput(string input)
        {
            string name = QuickCommandHint.CommandWord(input);
            if (name.Length == 0)
                return "输入命令查看常用参数。\r\n" + LinuxCommands;
            if (name == "tracert" || name == "tracepath") name = "traceroute";
            string example;
            if (Examples.TryGetValue(name, out example)) return example;
            var matches = Examples.Keys.Concat(Aliases).Where(key => key.StartsWith(name, StringComparison.Ordinal))
                .OrderBy(key => key).ToArray();
            if (matches.Length == 1) return ForInput(matches[0]);
            if (matches.Length != 0) return "匹配命令  " + String.Join("、", matches);
            return "暂无该命令的内置示例。可在远端查看命令的 --help 或 man 手册。";
        }
    }
}
