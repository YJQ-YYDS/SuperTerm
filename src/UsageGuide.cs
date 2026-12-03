using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed class UsageGuide : TableLayoutPanel
    {
        private static readonly string[] Topics = {
            "本地终端、SuperTerm> 与远端终端", "会话、标签与分屏", "终端外观与工具栏", "快捷命令与键盘操作",
            "SSH、Telnet 与串口", "文件传输", "Windows、便携运行与数据迁移",
            "键盘快捷键", "鼠标操作"
        };

        private static readonly string[][] Instructions = {
            new[] {
                "本地标签显示 Windows CMD 提示符，例如 C:\\>。这里运行本机的 ping、tracert、nslookup 等命令。直接在 CMD 里输入 ssh 时，Windows 会查找系统的 SSH 客户端。",
                "右键标签栏的 + 可选择 CMD、Windows PowerShell、PowerShell 7 或 WSL。默认启动项和终端回滚行数可在“设置 → 本地与回滚”修改。PowerShell 7 和 WSL 需要在 Windows 中配置，WSL 启动默认 Linux 发行版。",
                "在本地 CMD 里输入 powershell 或 pwsh 后，当前标签会自动显示对应的 PowerShell 名称。输入 exit 返回 CMD 时恢复为“本地”。右键“复制本地终端”可新开当前 Shell，单击 + 按设置打开默认 Shell。",
                "从文件资源管理器把文件或文件夹拖到本地命令提示符，可填入带引号的完整路径。拖入 iperf3.exe 后，可加上 -s 再按回车。",
                "需要管理员权限时，点击顶部的“管理员终端”，在 Windows 提权提示中确认。新窗口标题和本地标签会显示“管理员”。",
                "在“设置 → 终端操作”中可填写或浏览选择“本地终端默认目录”。新开的本地终端会从该目录启动，留空则使用 Windows 用户目录。",
                "SSH 或 Telnet 断开后，原标签显示 SuperTerm>。它仍可执行本地命令，也可通过内置连接功能运行 ssh 和 telnet。按 ↑ 调出上一条连接命令，按 ↓ 恢复草稿，按回车连接。右键标签选择“重新连接”也可连接上一次的目标。",
                "顶部“快速命令”可以发起 SuperTerm 内置连接。例如 ssh user@192.0.2.10 22 或 telnet 192.0.2.10 23。普通本地命令会在本地终端运行。",
                "顶部“快速命令”也支持 sftp、ftp、scp。格式为 协议 [用户名@]主机 [端口]，例如 sftp user@192.0.2.10。省略用户名可在认证窗口填写，SFTP 和 SCP 默认使用 22 端口，FTP 默认使用 21 端口。FTP 匿名连接可输入 ftp anonymous@主机。",
                "SSH、Telnet 或串口已连接时，终端里的输入发往对端设备。例如在 Linux 上执行 ls 或 top。顶部快速命令栏和终端底部的快捷命令栏是两个不同的入口。"
            },
            new[] {
                "点击“新建会话”选择协议并保存。双击会话即可连接。会话树支持建目录，也可拖动会话整理目录，或右键编辑、复制、移动和删除。",
                "拖动目录到另一目录行的上沿或下沿可调整顺序，拖到中间可移入该目录。右键“删除目录”会先显示其中的会话和子目录数量，再请你确认。",
                "拖动会话到目录名称上可移动会话。拖到另一会话的上半行或下半行，可放到它的前面或后面。顺序会保存。",
                "按住 Ctrl 单击可在会话树中多选会话，右键选择“删除所选会话”并确认即可批量删除。",
                "最近连接默认显示最近 20 条，超出窗口时可滚动。在“设置 → 连接”可选择或输入 0 至 100 条。设为 0 后隐藏按钮并暂停记录，重新启用时可查看已有记录。列表用彩色图标和协议名称区分连接，可搜索会话名、地址、账号或协议。",
                "双击最近连接可打开会话。右键菜单提供打开、重命名、另存为、属性和删除记录。重命名修改该记录的显示名称，另存为会在会话树中创建会话，属性可查看会话设置。",
                "按住 Ctrl 单击可多选最近连接，右键批量删除。点击“清空记录”并确认后可清空整个最近连接列表。",
                "标签旁的 + 可新建本地标签，× 关闭当前标签及其连接。拖动标签可调整顺序。右键可复制会话、另存为或调整显示。",
                "终端右键可选拆分，标签右键可调整标签布局。拖动分隔线调整区域大小，点击“取消排列”可合回一组。"
            },
            new[] {
                "设置可与主窗口同时使用。点回终端即可继续操作，再点齿轮会切回原来的设置窗口，并闪动标题栏提示。",
                "“启动时收起会话栏”勾选后，主窗口启动时收起左侧会话树。取消勾选后会话树默认展开。主窗口也可以随时用三角按钮切换。",
                "勾选“隐藏「打开 Console」按钮”并应用后，主界面顶部会收起该按钮。可以通过会话管理连接已保存的 Serial 会话。",
                "终端工具栏可设置为启动时收起、启动时展开或完全隐藏。工具栏包含复制全部、清屏、字体大小及外观等操作。空间较窄时可用小箭头展开。",
                "字体大小在设置中选择，也可在终端按住 Ctrl 滚动鼠标。点“终端外观”可选择配色预设、填写背景和字体的 HEX 颜色、开启加粗或添加自定义关键词。应用前可以查看预览。",
                "勾选“IP 地址”后会高亮 IPv4 和 IPv6。勾选“关键词”后会高亮告警、错误、状态和自定义词。取消勾选会关闭对应的高亮。"
            },
            new[] {
                "终端底部的 + 可添加快捷命令。名称留空时显示命令原文。点击命令会填到当前终端光标处，按回车执行。遇到未知提示符可先查看命令预览。等待密码或验证码时，点击快捷命令需先确认，确认后只填入内容，按回车后才会提交。",
                "添加或编辑快捷命令时可勾选“点击后自动执行（免回车）”，默认不勾选。启用后，点击即可发送命令并按回车。当前命令行已有输入时，请先清空。",
                "勾选“用于密码认证”可把快捷命令设为密码项，默认关闭。终端出现可识别的密码提示后，单击该项即可填入并回车提交。密码在当前 Windows 账户中加密保存，快捷命令 JSON 只导出普通命令。",
                "拖动快捷命令按钮可排序。命令超出可见范围时可横向滚动。",
                "在快捷命令管理中可增删、编辑、搜索、拖动排序以及导入导出 JSON。勾选“隐藏终端底部的快捷命令栏”会收起底栏，仍可在设置中管理命令。",
                "勾选“显示快速命令及终端命令提示”后，输入命令和空格会在支持的命令上显示参数提示。取消后关闭提示。点击 ! 查看可用命令。在 SSH 终端按 Ctrl+Shift+H 可查询 Linux 命令示例。",
                "输出查找、字号调整、复制粘贴和终端按键的完整说明见“键盘快捷键”和“鼠标操作”。回滚默认保留 5,000 行，可配置 0 至 20,000 行。"
            },
            new[] {
                "SSH 可用密码、私钥或交互认证。会话中的密码可留空，也可加密保存在当前 Windows 账户中。私钥支持预配口令，清空后可在连接时输入。",
                "会话设置中的“密码”和“交互认证”都可预填密码。服务器通过交互认证单独询问登录密码时，SuperTerm 会自动提交一次。验证码、额外输入项及后续验证仍按弹窗提示操作。",
                "SSH 登录密码输错后会弹窗提示剩余次数，一次登录最多提交三次密码。三次均失败或主动取消后，右键标签选择“重新连接”可开始新一次登录。勾选保存密码时，连接成功后才会更新已保存的会话。",
                "SSH 密钥管理可导入私钥、编辑备注和搜索。首次确认服务器身份时可核对主机指纹。会话里勾选“跳过主机指纹确认”后，该会话会自动接受首次收到的指纹。",
                "Telnet 会话填写主机和端口即可连接。默认使用 UTF-8，遇到旧设备中文乱码时，可在会话设置中选择 GB18030。",
                "SSH 或 Telnet 意外断网时，会按设置中的次数和间隔重试。把次数选为“关闭”可停用自动重连，重连期间也可按 Ctrl+C 取消。",
                "点“打开 Console”或新建 Serial 会话，选择 COM 口和波特率。新配置默认为 115200。串口高级设置可调数据位、校验、流控、编码、回车发送和输入法等。"
            },
            new[] {
                "在左侧会话管理中右键点击已保存的 SSH 会话，选择“文件传输”，即可用该会话的认证设置直接打开文件标签。默认使用 SFTP，也可切换到 SCP。",
                "已连接的 SSH 标签可从工具栏或右键菜单打开文件传输。也可建立独立的 SFTP、SCP 或 FTP 会话。FTP 可以选匿名登录。",
                "左侧是本地目录，右侧是服务器目录。用路径框或双击进入目录，点刷新更新当前目录。筛选按名称查找，点击名称、类型或大小列标题可排序。",
                "选中文件或目录后点上传或下载，也可拖到另一侧。整个目录传完后才会以正式名称出现在目标端。点击右下角查看传输队列，右键任务可取消或重试。",
                "遇到目录联接或符号链接时，目录任务会跳过这些项目。队列显示“部分完成”，将鼠标停在任务上可查看被跳过的项目。",
                "右键文件可查看属性或执行文件操作。服务器列表右键菜单中的“清理预览副本”可移除用“打开”下载的临时文件。"
            },
            new[] {
                "勾选“添加到开始菜单”后，可用 Windows 搜索打开 SuperTerm。取消并应用会删除程序创建的开始菜单快捷方式。勾选开机自启后，登录 Windows 时会打开 SuperTerm。",
                "复制 SuperTerm.exe 到另一台电脑即可运行。运行数据保存在当前用户的 %LOCALAPPDATA%\\SuperTerm。串口设备需要 Windows 能识别对应的 COM 口。",
                "在“设置 → Windows”点击“打开数据目录”可直接打开当前实际使用的目录。目录中包含会话、设置、最近连接、快捷命令和已导入的密钥。手动清理前请先退出 SuperTerm。",
                "点击“新窗口”左侧的 MFA 按钮，可在按钮下方查看账号卡片。账号较多时，可用鼠标滚轮或滚动条查看。单击卡片的验证码区域即可复制，点击“二维码”可供另一台设备扫描添加账号。",
                "在主界面按钮设置中可勾选“隐藏 MFA 功能”，默认不勾选。重新显示后可继续使用已有账号。",
                "添加 MFA 账号时，可扫描屏幕、读取 TOTP 二维码图片、粘贴 otpauth 链接，或填写 Base32 密钥。选择“扫描屏幕”后，识别到一个二维码会自动填入。出现多个或需要指定位置时，拖动鼠标框选，按 Esc 可取消。",
                "MFA 数据在本机由当前 Windows 账户加密保存。跨电脑迁移使用“导出备份”，设置至少 12 个字符的口令。另一台电脑通过“导入备份”输入同一口令，重复账号会跳过。",
                "从会话树导出时，可搜索并勾选多个目录和会话。导入 ZIP 时可跳过重复会话、覆盖并恢复包内的手动顺序，或将整批放到带日期的新目录。",
                "也可以导入 Xshell 的 .xts 或 .xsh、SecureCRT 的 .xml，以及 MobaXterm 的 .mxtsessions 或 .mobaconf。导入前可搜索预览会话，检查目录、协议、地址、端口和用户名，并选择跳过重复项、覆盖或整批另存。",
                "SecureCRT 和 MobaXterm 通过连接参数和目录生成会话。密码、私钥和跳板设置需在 SuperTerm 中重新配置。不支持的会话会计入跳过数量。首次用密码连接时，可勾选“连接成功后保存密码”。",
                "导出时可选 AES-256 ZIP 加密。包含已保存密码或 SSH 私钥时需要设置 3–99 个半角字符的加密口令。导入或用支持 AES ZIP 的工具解压时，输入同一口令。",
                "快捷命令管理可导出或导入 JSON。"
            },
            new[] {
                "窗口与标签\r\nCtrl+Shift+N 新建窗口，Ctrl+Shift+T 新建默认本地终端，Ctrl+Shift+W 关闭当前终端或分屏。Ctrl+Tab 或 Ctrl+PageDown 切换到下一标签，Ctrl+Shift+Tab 或 Ctrl+PageUp 切换到上一标签。",
                "快速命令\r\nCtrl+Shift+K 聚焦顶部快速命令栏。Enter 执行输入的命令，Ctrl+Z 撤销该输入框的编辑。输入协议或命令后按空格可查看下一段参数提示。连接断开后回到 SuperTerm>，按 ↑ 调出上一条 SSH/Telnet 连接命令，按 ↓ 恢复召回前的草稿。",
                "终端复制、粘贴与中断\r\nCtrl+C 有选区时复制，无选区时向当前终端发送中断。等待或尝试重连时，Ctrl+C 优先取消重连。Ctrl+Shift+C 中断本地或 SuperTerm> 正在运行的命令。Ctrl+V、Ctrl+Shift+V 或 Shift+Insert 粘贴，Ctrl+A 全选输出，Ctrl+L 清屏。复制全部可从右键菜单或终端工具栏使用。",
                "终端查找、滚动与缩放\r\nCtrl+Shift+F 打开查找输出。查找框内 Enter 查找下一个，Shift+Enter 查找上一个，Esc 关闭查找。Shift+PageUp 和 Shift+PageDown 按页滚动。Ctrl++（主键盘或小键盘）放大，Ctrl+-（主键盘或小键盘）缩小，Ctrl+0 恢复默认字号。",
                "终端输入\r\nCtrl+Z 在能识别输入和回显时撤销最近一次输入。勾选 SSH/Telnet 输入撤销后，无法在本地撤销时可将撤销按键发给支持 Readline 的远端行编辑器。Ctrl+←、Ctrl+→ 发送按词移动键。Enter、Tab、Esc、Backspace、方向键、Home、End、Insert、Delete、PageUp、PageDown、F1–F12 会传给当前终端，实际行为由 shell 或应用决定。其余未被 SuperTerm 绑定的 Ctrl+字母也会传给当前终端。",
                "SSH 与串口\r\n已连接的 SSH 终端按 Ctrl+Shift+H 查看 Linux 命令示例，提示面板有焦点时可用 Esc 关闭。串口中 Ctrl+Enter 连接或断开，连接按钮有焦点时按 Enter 也可操作。COM 端口字段可用 ↑/↓ 选择，按 Enter、空格、F4 或 Alt+↓ 打开列表。波特率字段按 F4 或 Alt+↓ 打开预设，按 Enter 应用。",
                "会话与导出\r\n在会话树或最近连接列表按 Enter 可连接单个选中的会话。最近连接列表按菜单键或 Shift+F10 打开快捷菜单。会话导出树按空格切换当前项，Ctrl+A 勾选全部。快捷命令管理列表按 Enter 可编辑当前项。",
                "文件传输列表\r\nF2 重命名，Shift+F4 编辑，F5 上传或下载，F8 删除，F9 查看属性。Ctrl+C 复制文件项，Ctrl+V 粘贴。路径框按 Enter 前往目录，过滤框按 Esc 清除筛选。列表按 Enter 与双击行为一致，可进入目录或下载选中的服务器文件。"
            },
            new[] {
                "终端文本与网页\r\n左键拖动选中文字，双击选中字段，右键打开复制、粘贴、全选、复制全部、清屏和查找菜单。Ctrl+单击打开 HTTP、HTTPS 或 www. 开头的网址。www. 网址默认使用 HTTPS。",
                "终端视图\r\n滚轮上下滚动，Shift+滚轮横向滚动，Ctrl+滚轮调整字号。可拖动滚动条滑块快速定位，也可点击滑块外侧分页。终端应用开启鼠标报告时，点击和滚轮可传入应用。按住 Shift 可使用 SuperTerm 的文本选择或滚动。",
                "本地终端与快捷命令\r\n从资源管理器拖动文件或目录到 CMD 命令提示符可填入完整路径，按回车执行。点击底部快捷命令可填入或按该命令的设置自动执行，右键打开管理操作。拖动按钮可重新排序，命令较多时可用滚轮或横向滚动条查看。快捷命令管理中双击条目可编辑，左键拖动可排序。",
                "标签与窗口\r\n单击标签切换，单击 + 打开默认本地 Shell，右键 + 选择本地 Shell，单击 × 关闭标签。拖动标签可排序，拖到另一标签组或终端区域可合并。右键标签打开会话或排列操作，右键终端可拆分。拖动分隔线调整分屏大小。拖动标题栏移动窗口，双击标题栏最大化或还原，拖动窗口边角或右下角可缩放。",
                "会话、最近连接与导出\r\n双击会话或最近连接可连接，右键打开对应操作菜单，Ctrl+单击可多选后批量删除。拖动会话到目录可移动，拖到同层条目上沿或下沿可排序。拖动目录到另一目录中部可移入目录。导出窗口可单击复选框选择目录和会话。",
                "文件传输\r\n双击目录进入，双击服务器文件下载。拖动本地文件到服务器列表可上传，拖回本地列表可下载。右键条目可操作文件，单击列标题可排序。拖动传输队列上沿可改高度，双击上沿恢复默认高度。"
            }
        };

        public UsageGuide()
        {
            AccessibleName = "使用说明";
            Dock = DockStyle.Fill;
            ColumnCount = 1;
            RowCount = 3;
            Margin = Padding.Empty;
            Padding = new Padding(3, 6, 3, 0);
            RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var topics = Ui.Button(Topics[0], ButtonKind.Secondary, Glyph.Chevron);
            topics.AccessibleName = "使用说明主题";
            topics.AccessibleDescription = "选择要查看的说明主题";
            topics.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            topics.TextAlign = ContentAlignment.MiddleLeft;
            topics.Height = 37;
            topics.Margin = Padding.Empty;
            Controls.Add(topics, 0, 0);
            var search = new TextBox { AccessibleName = "搜索使用说明" };
            var searchRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 53));
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            SettingsWindow.AddRow(searchRow, 0, "搜索", new DialogField(search));
            Controls.Add(searchRow, 0, 1);

            var frame = new ThemeFrame { Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 0), Padding = new Padding(13, 10, 9, 9) };
            var text = new TextBox { AccessibleName = "使用说明正文", Dock = DockStyle.Fill, Multiline = true,
                ReadOnly = true, WordWrap = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None,
                BackColor = Ui.Field, ForeColor = Ui.Ink };
            frame.Controls.Add(text);
            Controls.Add(frame, 0, 2);
            var menu = Ui.FieldMenu(true);
            topics.ContextMenuStrip = menu;
            int selection = 0;
            Action refresh = delegate
            {
                string query = search.Text.Trim();
                if (query.Length == 0) text.Text = String.Join("\r\n\r\n", Instructions[selection]);
                else
                {
                    var results = Topics.Select((title, index) =>
                    {
                        var matches = title.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ? Instructions[index] :
                            Instructions[index].Where(line => line.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0).ToArray();
                        return matches.Length == 0 ? null : title + "\r\n" + String.Join("\r\n", matches);
                    }).Where(result => result != null).ToArray();
                    text.Text = results.Length == 0 ? "找不到相关说明。" : String.Join("\r\n\r\n", results);
                }
                text.Select(0, 0);
                text.ScrollToCaret();
            };
            var choices = new ToolStripMenuItem[Topics.Length];
            for (int index = 0; index < Topics.Length; index++)
            {
                int topic = index;
                var item = choices[index] = new ToolStripMenuItem(Topics[index]) { Checked = index == 0 };
                item.Click += delegate
                {
                    choices[selection].Checked = false;
                    selection = topic;
                    item.Checked = true;
                    topics.Text = Topics[topic];
                    if (search.TextLength == 0) refresh();
                    else search.Clear();
                };
                menu.Items.Add(item);
            }
            topics.Click += delegate
            {
                menu.MinimumSize = new Size(topics.Width, 0);
                menu.Show(topics, new Point(0, topics.Height), ToolStripDropDownDirection.BelowRight);
            };
            topics.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode != Keys.F4 && !(e.Alt && e.KeyCode == Keys.Down)) return;
                e.SuppressKeyPress = true;
                topics.PerformClick();
            };
            search.TextChanged += delegate { refresh(); };
            refresh();
            Disposed += delegate { menu.Dispose(); };
        }
    }
}
