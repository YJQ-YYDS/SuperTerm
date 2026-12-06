
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace SuperTerm;

internal sealed partial class MainWindow
{
    private static readonly Dictionary<string, string> LinuxExamples = new(StringComparer.OrdinalIgnoreCase)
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

    private static readonly Dictionary<string, string> ConnectionExamples = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SSH"] = "ssh user@example.com 22\nssh -p 22 user@example.com",
        ["Telnet"] = "telnet example.com 23",
        ["SFTP"] = "sftp user@example.com 22",
        ["FTP"] = "ftp anonymous@ftp.example.com 21",
        ["SCP"] = "scp user@example.com 22",
        ["RDP"] = "rdp user@example.com 3389"
    };

    private void ShowCommandHelp(bool linux)
    {
        var entries = linux ? LinuxExamples : ConnectionExamples;
        var search = new TextBox { Watermark = "搜索命令" };
        var preview = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap };
        var dialog = Dialog(linux ? "Linux 命令提示" : "连接命令示例", search,
            new ScrollViewer { Content = preview, Height = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        dialog.Width = 540;
        void Refresh()
        {
            string text = search.Text?.Trim() ?? "";
            preview.Text = string.Join("\n\n", entries.Where(entry => entry.Key.Contains(text, StringComparison.OrdinalIgnoreCase))
                .Select(entry => entry.Value));
        }
        search.TextChanged += (_, _) => Refresh();
        Refresh();
        dialog.Show(this);
        search.Focus();
    }

    private string ConnectionHint()
    {
        string selected = protocol.SelectedItem as string ?? "";
        if (protocol.SelectedIndex == 6) selected = QuickCommandHint.CommandWord(target.Text ?? "");
        if (!ConnectionExamples.TryGetValue(selected, out var hint)) return "";
        return hint;
    }
}

