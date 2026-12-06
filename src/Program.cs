using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: AssemblyTitle(SuperTerm.Program.DisplayName)]
[assembly: AssemblyProduct(SuperTerm.Program.DisplayName)]
[assembly: AssemblyVersion(SuperTerm.Program.Version + ".0")]
[assembly: AssemblyFileVersion(SuperTerm.Program.Version + ".0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.7.2")]

namespace SuperTerm
{
    internal static class Program
    {
        public const string DisplayName = "SuperTerm";
        public const string Version = "1.4.66";
        internal const string ExportTimestampFormat = "yyyy-MM-dd_HH-mm-ss";
        public static readonly bool IsAdministrator = HasAdministratorToken();

        internal static string ExportTimestamp()
        {
            return DateTime.Now.ToString(ExportTimestampFormat, CultureInfo.InvariantCulture);
        }

        private static bool HasAdministratorToken()
        {
            using (var identity = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }

        internal static ProcessStartInfo AdministratorStartInfo()
        {
            return new ProcessStartInfo(Application.ExecutablePath)
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Environment.SystemDirectory
            };
        }

        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == TracertCommand.Switch)
                return TracertCommand.Run(args.Skip(1).ToArray());
            if (args.Length > 0 && args[0] == LocalConnectionRequests.Switch)
                return LocalConnectionRequests.Send(args);
            AppDomain.CurrentDomain.AssemblyResolve += ResolveAssembly;
            Start();
            return 0;
        }

        private static Assembly ResolveAssembly(object sender, ResolveEventArgs args)
        {
            var name = new AssemblyName(args.Name);
            using (var stream = typeof(Program).Assembly.GetManifestResourceStream("SuperTerm.Dependencies." + name.Name + ".dll"))
            {
                if (stream == null) return null;
                using (var data = new MemoryStream())
                {
                    stream.CopyTo(data);
                    return Assembly.Load(data.ToArray());
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Start()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string shortcutError = ProfileStore.InitializeDataDirectory();
            AppPreferences.UpdateStartupPath();
            try { StartMenuShortcut.Apply(AppPreferences.Load().AddToStartMenu); }
            catch (Exception error) { if (shortcutError == null) shortcutError = "开始菜单快捷方式更新失败 · " + error.Message; }
            using (var application = new TerminalApplication(shortcutError))
                Application.Run(application);
        }
    }

    internal sealed class TerminalApplication : ApplicationContext
    {
        private int windowCount;
        private readonly Timer systemTheme = new Timer { Interval = 1200 };

        public TerminalApplication(string startupNotice)
        {
            Ui.ApplyWindowTheme(AppPreferences.Load().Theme);
            systemTheme.Tick += delegate
            {
                if (Ui.ThemeChoice == WindowTheme.System) Ui.ApplyWindowTheme(WindowTheme.System);
            };
            systemTheme.Start();
            OpenWindow(startupNotice);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) systemTheme.Dispose();
            base.Dispose(disposing);
        }

        private void OpenWindow(string startupNotice = null)
        {
            var window = new MainWindow { NewWindow = () => OpenWindow() };
            if (startupNotice != null) window.ShowStartupNotice(startupNotice);
            windowCount++;
            window.FormClosed += delegate
            {
                windowCount--;
                if (windowCount == 0) ExitThread();
            };
            window.Show();
        }
    }

    internal sealed partial class MainWindow : ThemeWindow
    {
        private readonly SessionTabs tabs = new SessionTabs();
        private readonly CommandTextBox quick = new CommandTextBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None };
        private readonly ThemeCombo quickProtocol = Ui.Choice("SSH", "Telnet", "SFTP", "FTP", "SCP", "RDP", "自定义");
        private readonly ToolTip hints = new ToolTip();
        private readonly ProfileStore authHistory = new ProfileStore(ProfileStore.DataDirectory, "ssh-auth-history.json");
        private readonly Dictionary<Panel, Workspace> workspaces = new Dictionary<Panel, Workspace>();
        private readonly Timer update = new Timer { Interval = 25 };
        private readonly ThemeButton files = Ui.Button("文件传输", ButtonKind.Quiet, Glyph.FileTransfer);
        private readonly ThemeButton recordTerminal = Ui.Button("", ButtonKind.Quiet, Glyph.Record);
        private readonly ThemeButton exportTerminal = Ui.Button("", ButtonKind.Quiet, Glyph.TextExport);
        private readonly ThemeButton saveHere = Ui.Button("保存当前会话", ButtonKind.Quiet, Glyph.Save);
        private readonly ThemeButton toggleSessions = Ui.Button("", ButtonKind.Caption, Glyph.TriangleLeft);
        private readonly ThemeButton cancelArrangement = Ui.Button("取消排列", ButtonKind.Secondary);
        private readonly Label status = Ui.Label("", Ui.Muted);
        private readonly ThemeButton cancelConnection = Ui.Button("取消连接", ButtonKind.Secondary);
        private readonly Label connection = Ui.Label("", Ui.Muted);
        private Action<bool> setSidebarCollapsed;
        private Action<bool> setOpenConsoleHidden, setQuickCommandHidden;
        private Action<bool> setMfaHidden;
        private Action updateQuickHintVisibility;
        private Task<Dictionary<LocalTerminal, LocalShell>> localShellScan;
        private int? nextLocalShellScan;
        private bool commandHintsEnabled;
        private bool confirmingHost;
        private bool closing;
        public Action NewWindow;

        public void ShowStartupNotice(string message) { status.Text = message; }

        public MainWindow() : base(true)
        {
            Text = Program.IsAdministrator ? Program.DisplayName + " · 管理员" : Program.DisplayName;
            Icon = ApplicationIcon;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(1150, 725);
            MinimumSize = new Size(920, 470);
            tabs.Display = LoadTabDisplay();
            var preferences = AppPreferences.Load();
            commandHintsEnabled = preferences.CommandHints;
            hideCommandShortcutBar = preferences.HideCommandShortcutBar;
            Controls.Add(Build(preferences));
            PortMonitor.Start();
            BindSessionTree();
            Activated += delegate { RefreshProfiles(); };
            Activated += delegate { RefreshCommandShortcuts(); };
            tabs.AddRequested += delegate { if (!closing) OpenLocal(); };
            tabs.ShellRequested += ShowLocalShellMenu;
            tabs.CloseRequested += page => CloseTab((PaneLayout)page);
            tabs.MenuRequested += TabMenu;
            tabs.SelectionChanged += delegate
            {
                UpdateActions();
                FocusWorkspace(Active);
            };
            update.Tick += delegate { Poll(); };
            update.Start();
            Shown += delegate { OpenLocal(); };
        }

        private Control Build(AppPreferences preferences)
        {
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, BackColor = Ui.Shell };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            const int quickCommandRowHeight = 42;
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, quickCommandRowHeight));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 33));
            layout.Controls.Add(Caption(Text, true, ShowPreferences), 0, 0);
            var command = new ThemeChromeTable { Dock = DockStyle.Fill, ColumnCount = 6, RowCount = 1,
                Margin = Padding.Empty, Padding = new Padding(10, 3, 10, 3), BackColor = Ui.Shell, BufferChildWindows = true };
            command.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            command.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var protocolColumn = new ColumnStyle(SizeType.Absolute, 96);
            command.ColumnStyles.Add(protocolColumn);
            command.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var executeColumn = new ColumnStyle(SizeType.Absolute, 105);
            command.ColumnStyles.Add(executeColumn);
            const float consoleWidth = 120, administratorWidth = 135;
            var consoleColumn = new ColumnStyle(SizeType.Absolute, consoleWidth);
            var administratorColumn = new ColumnStyle(SizeType.Absolute, administratorWidth);
            command.ColumnStyles.Add(consoleColumn);
            command.ColumnStyles.Add(administratorColumn);
            var label = Ui.Label("快速命令", Ui.Ink);
            label.BackColor = Color.Transparent;
            label.Font = new Font(Font, FontStyle.Bold);
            label.Margin = new Padding(3, 0, 10, 0);
            label.Anchor = AnchorStyles.Left;
            quick.AccessibleName = "快速命令";
            quick.AccessibleDescription = "输入所选协议的参数，或切换到自定义输入完整命令。";
            quickProtocol.AccessibleName = "快速命令协议";
            quickProtocol.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            quickProtocol.Margin = new Padding(0, 0, 4, 0);
            quickProtocol.SelectedIndex = 0;
            quick.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Dispatch(); }
            };
            command.Controls.Add(label, 0, 0);
            command.Controls.Add(quickProtocol, 1, 0);
            var commandField = new ThemeFrame { Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Height = quickProtocol.Height, Padding = new Padding(9, 0, 9, 0),
                Margin = new Padding(3, 0, 4, 0), RoundedOutline = true, HighlightFocus = true };
            quick.Dock = DockStyle.None;
            quick.ForeColor = Ui.Ink;
            quick.Font = new Font(Font.FontFamily, 10.5F);
            var commandHint = Ui.Label("", Ui.Muted);
            commandHint.AutoSize = false;
            commandHint.AutoEllipsis = true;
            commandHint.Dock = DockStyle.Right;
            commandHint.TextAlign = ContentAlignment.MiddleRight;
            commandHint.AccessibleName = "快速命令输入提示";
            commandHint.Click += delegate { quick.Focus(); };
            commandField.Controls.Add(quick);
            commandField.Controls.Add(commandHint);
            commandField.Layout += delegate
            {
                var fieldBounds = commandField.DisplayRectangle;
                int hintWidth = commandHint.Visible ? commandHint.Width : 0;
                int height = quick.PreferredHeight;
                quick.SetBounds(fieldBounds.Left, fieldBounds.Top + (fieldBounds.Height - height) / 2,
                    Math.Max(1, fieldBounds.Width - hintWidth), height);
            };
            updateQuickHintVisibility = delegate
            {
                commandField.Invalidate();
                string placeholder = quickProtocol.SelectedIndex == quickProtocol.Items.Count - 1 ? QuickCommandHint.Placeholder :
                    quickProtocol.SelectedIndex == 1 ? "主机地址 [端口号]" : "用户名@主机地址 [端口号]";
                quick.SetPlaceholder(commandHintsEnabled ? placeholder : "");
                string example = commandHintsEnabled && quick.Focused && quick.Text.Length != 0 ?
                    QuickCommandHint.ForInput(QuickCommandInput(quick.Text)) : "";
                commandHint.Text = example;
                commandHint.Visible = example.Length != 0;
                if (commandHint.Visible)
                    commandHint.Width = Math.Min(commandField.ClientSize.Width / 2, TextRenderer.MeasureText(example, commandHint.Font).Width + 8);
            };
            quick.GotFocus += delegate { updateQuickHintVisibility(); };
            quick.LostFocus += delegate { updateQuickHintVisibility(); };
            quick.TextChanged += delegate { updateQuickHintVisibility(); };
            quickProtocol.SelectedIndexChanged += delegate { updateQuickHintVisibility(); };
            commandField.SizeChanged += delegate { updateQuickHintVisibility(); };
            updateQuickHintVisibility();
            command.Controls.Add(commandField, 2, 0);
            var execute = Button("执行", ButtonKind.Primary, Dispatch);
            command.Controls.Add(execute, 3, 0);
            var console = Button("打开 Console", ButtonKind.Secondary, delegate { OpenSerial(null); });
            command.Controls.Add(console, 4, 0);
            var administrator = Button("管理员终端", ButtonKind.Secondary, OpenAdministratorTerminal, Glyph.Shield);
            hints.SetToolTip(administrator, Program.IsAdministrator ? "新建管理员本地终端" : "通过 Windows UAC 打开管理员本地终端");
            command.Controls.Add(administrator, 5, 0);
            bool consoleHidden = preferences.HideOpenConsoleButton;
            bool quickCommandHidden = preferences.HideQuickCommandBar;
            Action fitCommand = delegate
            {
                command.SuspendLayout();
                try
                {
                    if (quickCommandHidden) { layout.RowStyles[1].Height = 0; return; }
                    if (!command.IsHandleCreated)
                    {
                        consoleColumn.Width = consoleHidden ? 0 : consoleWidth;
                        layout.RowStyles[1].Height = quickCommandRowHeight;
                        return;
                    }
                    using (var graphics = command.CreateGraphics())
                    {
                        float scale = graphics.DpiX / 96F;
                        protocolColumn.Width = (int)Math.Ceiling(96 * scale);
                        executeColumn.Width = Math.Max((int)(105 * scale), execute.ContentSize(graphics).Width + execute.Margin.Horizontal);
                        administratorColumn.Width = Math.Max((int)(administratorWidth * scale), administrator.ContentSize(graphics).Width + administrator.Margin.Horizontal);
                        consoleColumn.Width = consoleHidden ? 0 : Math.Max((int)(consoleWidth * scale), console.ContentSize(graphics).Width + console.Margin.Horizontal);
                        commandField.Height = quickProtocol.Height;
                        int buttonHeight = execute.ContentSize(graphics).Height + execute.Margin.Vertical;
                        int verticalMargin = (int)Math.Round(3 * scale);
                        int controlHeight = Math.Max(buttonHeight, quickProtocol.Height);
                        int rowHeight = Math.Max((int)Math.Round(quickCommandRowHeight * scale), controlHeight + 2 * verticalMargin);
                        int top = (rowHeight - controlHeight) / 2;
                        command.Padding = new Padding(command.Padding.Left, top, command.Padding.Right, rowHeight - controlHeight - top);
                        layout.RowStyles[1].Height = rowHeight;
                    }
                }
                finally { command.ResumeLayout(true); }
            };
            setOpenConsoleHidden = hidden => { consoleHidden = hidden; console.Visible = !hidden; fitCommand(); };
            setQuickCommandHidden = hidden => { quickCommandHidden = hidden; command.Visible = !hidden; fitCommand(); };
            command.HandleCreated += delegate { fitCommand(); };
            command.FontChanged += delegate { fitCommand(); };
            quickProtocol.SizeChanged += delegate { fitCommand(); };
            layout.Controls.Add(command, 0, 1);
            setOpenConsoleHidden(preferences.HideOpenConsoleButton);
            setQuickCommandHidden(preferences.HideQuickCommandBar);
            var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1, SplitterWidth = 5, Margin = Padding.Empty };
            var side = new ThemeChromeTable { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4,
                Padding = new Padding(10, 0, 1, 0), BufferChildWindows = true, UseGlassTint = false };
            side.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            side.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            side.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            side.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            var heading = Ui.Label("会话管理", Ui.Ink);
            heading.Anchor = AnchorStyles.Left;
            side.Controls.Add(heading, 0, 0);
            sessions.AccessibleName = "已保存会话";
            sessions.BackColor = Ui.Field;
            var sessionFrame = new ThemeFrame { Dock = DockStyle.Fill, Padding = new Padding(3), Margin = new Padding(0, 0, 5, 7) };
            sessionFrame.Controls.Add(sessions);
            side.Controls.Add(sessionFrame, 0, 1);
            side.Controls.Add(ButtonRow(
                Button("新建会话", ButtonKind.Primary, delegate { Edit(null); }, Glyph.Plus),
                Button("新建目录", ButtonKind.Secondary, delegate { CreateFolder(SelectedFolder); }, Glyph.Folder)), 0, 2);
            side.Controls.Add(ButtonRow(Button("导入", ButtonKind.Quiet, Import, Glyph.Import),
                Button("导出", ButtonKind.Quiet, Export, Glyph.Export)), 0, 3);
            split.Panel1.Controls.Add(side);
            split.SizeChanged += delegate
            {
                if (split.Width >= 235 + split.SplitterWidth + split.Panel2MinSize && split.Panel1MinSize < 185)
                {
                    split.SplitterDistance = 235;
                    split.Panel1MinSize = 185;
                }
            };
            var area = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(0, 0, 10, 0) };
            area.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            area.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            files.Click += delegate { OpenFiles(Active); };
            BindTerminalCapture();
            saveHere.Click += delegate { SaveWorkspaceAs(Active); };
            Action updateSidebarToggle = delegate
            {
                toggleSessions.IconGlyph = split.Panel1Collapsed ? Glyph.TriangleRight : Glyph.TriangleLeft;
                toggleSessions.AccessibleName = split.Panel1Collapsed ? "显示会话" : "隐藏会话";
                hints.SetToolTip(toggleSessions, toggleSessions.AccessibleName);
            };
            setSidebarCollapsed = value =>
            {
                split.Panel1Collapsed = value;
                updateSidebarToggle();
            };
            setSidebarCollapsed(AppPreferences.Load().CollapseSessions);
            toggleSessions.Click += delegate
            {
                setSidebarCollapsed(!split.Panel1Collapsed);
            };
            var newWindow = Ui.Button("新窗口", ButtonKind.Quiet, Glyph.NewWindow);
            newWindow.Click += delegate { OpenWindow(); };
            var mfa = Ui.Button("MFA", ButtonKind.Secondary);
            mfa.Size = new Size(TextRenderer.MeasureText(mfa.Text, Font).Width + 20, 30);
            mfa.AccessibleName = "MFA 验证器";
            hints.SetToolTip(mfa, "MFA 验证器");
            mfa.Click += delegate { ShowMfa(mfa); };
            recent.Click += delegate { ShowRecentConnections(); };
            cancelArrangement.Visible = false;
            cancelArrangement.Click += delegate { CancelTabArrangement(); };
            hints.SetToolTip(cancelArrangement, "合并标签组，保留已打开的会话");
            hints.SetToolTip(newWindow, "新窗口 (Ctrl+Shift+N)");
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = true, Margin = Padding.Empty };
            toggleSessions.Size = new Size(26, 30);
            toggleSessions.Margin = new Padding(0, 3, 6, 3);
            actions.Controls.Add(toggleSessions);
            foreach (var action in new[] { recent, saveHere, files, recordTerminal, exportTerminal, cancelArrangement, newWindow })
            {
                int textWidth = TextRenderer.MeasureText(action.Text, Font, new Size(32768, 32768),
                    Ui.TextFlags & ~TextFormatFlags.EndEllipsis).Width;
                action.Size = new Size(action.Text.Length == 0 ? 32 : textWidth + 39, 30);
                action.Margin = new Padding(0, 3, 5, 3);
                if (action != newWindow && action != recordTerminal && action != exportTerminal) actions.Controls.Add(action);
            }
            ApplyRecentConnectionCount(preferences.RecentConnectionCount);
            var actionBar = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            var rightActions = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            var rightButtons = new[] { recordTerminal, exportTerminal, mfa, newWindow };
            rightActions.Controls.AddRange(rightButtons);
            terminalDropUploadEnabled = preferences.TerminalDropUpload;
            bool mfaHidden = preferences.HideMfaButton;
            mfa.Visible = !mfaHidden;
            Func<int, int> placeRightButtons = gap =>
            {
                int left = 0;
                foreach (var button in rightButtons)
                {
                    if (button == mfa && mfaHidden) continue;
                    button.Location = new Point(left, gap);
                    left += button.Width + gap;
                }
                return left - gap;
            };
            var actionLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            actionLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var sideActionsWidth = new ColumnStyle(SizeType.Absolute, placeRightButtons(4));
            actionLayout.ColumnStyles.Add(sideActionsWidth);
            actionLayout.Controls.Add(actions, 0, 0);
            actionLayout.Controls.Add(rightActions, 1, 0);
            actionBar.Controls.Add(actionLayout);
            bool fittingActions = false;
            Action fitActions = delegate
            {
                if (fittingActions || !actionBar.IsHandleCreated || actionBar.Width < 1) return;
                fittingActions = true;
                try
                {
                    using (var graphics = actionBar.CreateGraphics())
                    {
                        float scale = graphics.DpiX / 96F;
                        int gap = Math.Max(4, (int)Math.Round(4 * scale));
                        foreach (var button in new[] { toggleSessions, recent, saveHere, files, recordTerminal, exportTerminal, cancelArrangement, mfa, newWindow })
                        {
                            var size = button.ContentSize(graphics);
                            button.Size = new Size(size.Width + gap, Math.Max((int)Math.Round(30 * scale), size.Height));
                        }
                        int rightWidth = placeRightButtons(gap);
                        sideActionsWidth.Width = rightWidth;
                        int preferred = actions.GetPreferredSize(new Size(Math.Max(1, actionBar.Width - rightWidth), 0)).Height;
                        area.RowStyles[0].Height = Math.Max(preferred, newWindow.Height + 2 * gap);
                    }
                }
                finally { fittingActions = false; }
            };
            setMfaHidden = hidden =>
            {
                mfaHidden = hidden;
                mfa.Visible = !hidden;
                if (hidden)
                    foreach (var popup in OwnedForms.OfType<MfaWindow>().ToArray()) popup.Close();
                fitActions();
            };
            actionBar.HandleCreated += delegate { fitActions(); };
            actionBar.SizeChanged += delegate { fitActions(); };
            actionBar.FontChanged += delegate { fitActions(); };
            foreach (var button in new[] { recent, saveHere, files, cancelArrangement }) button.VisibleChanged += delegate { fitActions(); };
            area.Controls.Add(actionBar, 0, 0);
            area.Controls.Add(tabs, 0, 1);
            tabs.LocationChanged += QueueTerminalBackdropUpdate;
            tabs.SizeChanged += QueueTerminalBackdropUpdate;
            shortcutRow = new RowStyle(SizeType.Absolute, 0);
            area.RowStyles.Add(shortcutRow);
            area.Controls.Add(BuildCommandShortcutBar(), 0, 2);
            split.Panel2.Controls.Add(area);
            layout.Controls.Add(split, 0, 2);
            var footer = new ThemeChromeTable { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1,
                Padding = new Padding(12, 0, 0, 0), ReverseGlass = true };
            footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 63));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 37));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 35));
            foreach (var labelControl in new[] { connection, status })
            {
                labelControl.BackColor = Color.Transparent;
                labelControl.AutoSize = false;
                labelControl.AutoEllipsis = true;
                labelControl.Dock = DockStyle.Fill;
            }
            connection.AccessibleName = "连接信息";
            status.TextAlign = ContentAlignment.MiddleRight;
            footer.Controls.Add(connection, 0, 0);
            footer.Controls.Add(status, 1, 0);
            BindResizeEdge(footer);
            BindResizeEdge(connection);
            BindResizeEdge(status);
            cancelConnection.Size = new Size(84, 25);
            cancelConnection.Anchor = AnchorStyles.Right;
            cancelConnection.Visible = false;
            cancelConnection.Click += delegate
            {
                var active = Active;
                if (active != null && !active.Closing && active.TabState == SessionTabState.Busy && !CancelReconnect(active))
                    CloseWorkspace(active);
            };
            footer.Controls.Add(cancelConnection, 2, 0);
            footer.Controls.Add(CreateResizeGrip(), 3, 0);
            layout.Controls.Add(footer, 0, 3);
            return layout;
        }

        private static ThemeButton Button(string text, ButtonKind kind, Action action, Glyph glyph = Glyph.None)
        {
            var button = Ui.Button(text, kind, glyph);
            button.Dock = DockStyle.Fill;
            button.Click += delegate { action(); };
            return button;
        }

        private static Control ButtonRow(params ThemeButton[] buttons)
        {
            var row = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = buttons.Length, RowCount = 1,
                Margin = new Padding(0, 0, 5, 0) };
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            for (int index = 0; index < buttons.Length; index++)
            {
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / buttons.Length));
                var button = buttons[index];
                button.Margin = new Padding(index == 0 ? 0 : 2, 2, index == buttons.Length - 1 ? 0 : 2, 4);
                row.Controls.Add(button, index, 0);
            }
            return row;
        }

        private Workspace Active
        {
            get { return CurrentWorkspace(tabs.SelectedTab as PaneLayout); }
        }


        private void OpenWindow()
        {
            if (!closing && NewWindow != null)
                NewWindow();
        }

        private void Dispatch()
        {
            if (DispatchCommand(Active, QuickCommandInput(quick.Text))) quick.Clear();
        }

        private string QuickCommandInput(string input)
        {
            if (String.IsNullOrWhiteSpace(input) || quickProtocol.SelectedIndex < 0 || quickProtocol.SelectedIndex == quickProtocol.Items.Count - 1)
                return input;
            string word = QuickCommandHint.CommandWord(input);
            NetworkProtocol transfer;
            if (word.Equals("ssh", StringComparison.OrdinalIgnoreCase) ||
                word.Equals("telnet", StringComparison.OrdinalIgnoreCase) || word.Equals("rdp", StringComparison.OrdinalIgnoreCase) ||
                SessionProfile.TryGetFileTransferProtocol(word, out transfer)) return input;
            return quickProtocol.Text.ToLowerInvariant() + " " + input.TrimStart();
        }

        private bool DispatchCommand(Workspace target, string input)
        {
            string command = input.Trim();
            if (command.Length == 0) return false;
            try
            {
                string word = QuickCommandHint.CommandWord(command);
                bool ssh = word.Equals("ssh", StringComparison.OrdinalIgnoreCase);
                if (word.Equals("rdp", StringComparison.OrdinalIgnoreCase))
                    return OpenProfile(SessionProfile.ParseRdp(command));
                NetworkProtocol transfer;
                if (SessionProfile.TryGetFileTransferProtocol(word, out transfer))
                    return OpenProfile(SessionProfile.ParseFileTransfer(command, transfer));
                if (ssh || word.Equals("telnet", StringComparison.OrdinalIgnoreCase))
                {
                    var profile = ssh ? SessionProfile.ParseSsh(command) : SessionProfile.ParseTelnet(command);
                    if (target != null && target.Fallback != null) return ConnectFromFallback(target, profile);
                    if (ssh) ApplyLastAuthentication(profile);
                    return OpenProfile(profile);
                }
                string invalid = TracertCommand.ValidateLine(command);
                if (invalid != null) throw new InvalidDataException(invalid);
                if (target == null || !target.WorkingLocal || target.Closing ||
                    (target.Local && target.Process.Finished) || (target.Local && ((LocalTerminal)target.Process).Shell == LocalShell.Wsl))
                    target = OpenLocalShell(LocalShell.Cmd);
                if (target.Fallback != null) StartFallbackIfNeeded(target);
                target.View.PrepareCommandInput();
                if (target.InputProcess.Send(command + "\r")) { FocusWorkspace(target); return true; }
                status.Text = "本地终端暂时无法接收命令。";
            }
            catch (Exception ex) { Warn(ex.Message); }
            return false;
        }

        private bool OpenProfile(SessionProfile profile)
        {
            return OpenProfile(profile, false);
        }

        private bool OpenProfile(SessionProfile profile, bool savedSession)
        {
            return OpenProfile(profile, savedSession, false);
        }

        private bool OpenProfile(SessionProfile profile, bool savedSession, bool filesOnly)
        {
            if (profile == null || closing) return false;
            if (profile.IsSerial) { OpenSerial(profile); return true; }
            try
            {
                if (profile.Protocol == NetworkProtocol.Rdp)
                {
                    if (profile.RdpClient == RdpClientMode.SuperTerm)
                    {
                        profile.Validate();
                        profile.ValidateRdpPassword(profile.LoadPassword());
                        var desktop = new RemoteDesktopWindow(profile, () => RecordRecentConnection(profile, true));
                        try { desktop.Show(this); }
                        catch { desktop.Dispose(); throw; }
                    }
                    else
                    {
                        WindowsRemoteDesktop.Open(profile);
                        RecordRecentConnection(profile);
                        status.Text = "已发起 Windows 远程桌面 · " + SshEndpoint(profile);
                    }
                    return true;
                }
                if (profile.Protocol == NetworkProtocol.Telnet)
                {
                    profile.Validate();
                    OpenProcess(profile.Name, new TelnetTerminal(profile), null, profile);
                    return true;
                }
                if (profile.UsesAnonymousFtp)
                {
                    StartRemote(profile, "", null, filesOnly);
                    return true;
                }
                if (!String.IsNullOrEmpty(profile.User) && profile.CanSavePassword)
                {
                    string savedPassword = profile.LoadPassword();
                    if (savedPassword.Length != 0 || profile.KeyboardInteractive || profile.MfaAccountId != Guid.Empty)
                    {
                        StartRemote(profile, savedPassword, null, filesOnly);
                        return true;
                    }
                }
                if (!String.IsNullOrEmpty(profile.User) && PrivateKeyStore.Exists(profile.KeyPath))
                {
                    string savedSecret = profile.LoadKeyPassphrase();
                    if (profile.KeyWithoutPassphrase || savedSecret.Length != 0)
                    {
                        StartRemote(profile, savedSecret, null, filesOnly);
                        return true;
                    }
                }
                using (var password = new CredentialDialog(profile, true, savedSession && profile.CanSavePassword))
                {
                    if (password.ShowDialog(this) != DialogResult.OK) return false;
                    var remember = CreatePasswordSave(profile, password);
                    StartRemote(password.Profile, password.Secret, remember, filesOnly);
                    return true;
                }
            }
            catch (Exception ex) { Warn(ex.Message); return false; }
        }

        private Action<string> CreatePasswordSave(SessionProfile original, CredentialDialog credentials)
        {
            if (original == null || !credentials.RememberPassword) return null;
            var connected = credentials.Profile;
            return verified =>
            {
                if (String.IsNullOrEmpty(verified)) return;
                connected.SavePassword(verified);
                SaveVerifiedPassword(original, connected);
            };
        }

        private void StartRemote(SessionProfile profile, string secret)
        {
            StartRemote(profile, secret, null, false);
        }

        private void StartRemote(SessionProfile profile, string secret, Action<string> connected, bool filesOnly)
        {
            profile.Validate();
            if (!profile.UsesAnonymousFtp && String.IsNullOrEmpty(profile.User))
                throw new InvalidDataException("请输入用户名。");
            if (profile.Protocol == NetworkProtocol.Ftp)
            {
                OpenStandaloneFiles(profile, new RemoteFiles(profile, secret), null, connected == null ? null : (Action)(() => connected(secret)));
                return;
            }
            var access = new SshAccess(profile, secret, ConfirmHost, RequestSshChallenge, RequestSshPasswordRetry);
            Action verified = connected == null ? null : (Action)(() => connected(access.VerifiedPassword));
            try
            {
                if (profile.Protocol == NetworkProtocol.Ssh && !filesOnly)
                    OpenProcess(profile.Name, new SshTerminal(access), access, profile).ConnectionVerified = verified;
                else OpenStandaloneFiles(profile, new RemoteFiles(access, profile.Protocol == NetworkProtocol.Ssh), access, verified);
            }
            catch { access.Dispose(); throw; }
        }

        private void SaveVerifiedPassword(SessionProfile original, SessionProfile connected)
        {
            try
            {
                store.Update(catalog =>
                {
                    var current = catalog.Sessions.Find(profile => profile.Id == original.Id);
                    if (current == null || !current.CanSavePassword || !SameSshHost(current, original) ||
                        current.User != original.User ||
                        !(current.ProtectedPassword ?? new byte[0]).SequenceEqual(original.ProtectedPassword ?? new byte[0]))
                        throw new InvalidOperationException("会话认证配置已变更。");
                    current.User = connected.User;
                    current.ProtectedPassword = connected.ProtectedPassword;
                });
                RefreshProfiles();
                status.Text = "已保存此会话的密码。";
            }
            catch (Exception error) { status.Text = "保存会话密码失败 · " + error.Message; }
        }

        private bool ConfirmHost(string host, string fingerprint)
        {
            if (IsDisposed || !IsHandleCreated) return false;
            return (bool)Invoke(new Func<bool>(delegate
            {
                if (closing) return false;
                confirmingHost = true;
                try
                {
                    return MessageBox.Show(this, host + "\r\n" + fingerprint + "\r\n\r\n确认这是服务器的 SSH 主机指纹？",
                        "确认服务器身份", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1) == DialogResult.Yes;
                }
                finally { confirmingHost = false; }
            }));
        }

        private bool RequestSshChallenge(SessionProfile profile, Renci.SshNet.Common.AuthenticationPromptEventArgs challenge,
            System.Threading.CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested || IsDisposed || !IsHandleCreated) return false;
            if (challenge.Prompts.Count == 0) return true;
            var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                Invoke(new Action(delegate
                {
                    if (closing || cancellationToken.IsCancellationRequested) { result.TrySetResult(false); return; }
                    var dialog = new SshChallengeDialog(SshEndpoint(profile), challenge, cancellationToken, profile.MfaPromptNotice);
                    var area = Screen.FromControl(this).WorkingArea;
                    var ownerBounds = Bounds;
                    dialog.StartPosition = FormStartPosition.Manual;
                    dialog.Location = new Point(Math.Max(area.Left, Math.Min(area.Right - dialog.Width,
                        ownerBounds.Left + (ownerBounds.Width - dialog.Width) / 2)),
                        Math.Max(area.Top, Math.Min(area.Bottom - dialog.Height, ownerBounds.Top + (ownerBounds.Height - dialog.Height) / 2)));
                    dialog.FormClosed += delegate { result.TrySetResult(dialog.DialogResult == DialogResult.OK); };
                    dialog.Disposed += delegate { result.TrySetResult(false); };
                    try { dialog.Show(this); }
                    catch { dialog.Dispose(); throw; }
                }));
                using (cancellationToken.Register(() => result.TrySetResult(false)))
                    return result.Task.GetAwaiter().GetResult();
            }
            catch (InvalidOperationException)
            {
                if (closing || IsDisposed || !IsHandleCreated) return false;
                throw;
            }
        }

        private string RequestSshPasswordRetry(SessionProfile profile, int remaining, System.Threading.CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested || IsDisposed || !IsHandleCreated) return null;
            try
            {
                return (string)Invoke(new Func<string>(delegate
                {
                    if (closing || cancellationToken.IsCancellationRequested) return null;
                    var input = new TextBox { UseSystemPasswordChar = true, MaxLength = 1024, AccessibleName = "SSH 密码" };
                    using (var dialog = new FolderDialog("重新输入 SSH 密码", SshEndpoint(profile) + "   ·   剩余 " + remaining + " 次",
                        new DialogField(input), "连接"))
                    using (var check = new Timer { Interval = 150 })
                    {
                        dialog.ShowError("密码认证失败，请重新输入。", Ui.Muted);
                        dialog.Submit = () =>
                        {
                            if (input.TextLength != 0) return true;
                            dialog.ShowError("请输入密码。");
                            return false;
                        };
                        check.Tick += delegate { if (cancellationToken.IsCancellationRequested) dialog.DialogResult = DialogResult.Cancel; };
                        check.Start();
                        return dialog.ShowDialog(this) == DialogResult.OK && !cancellationToken.IsCancellationRequested ? input.Text : null;
                    }
                }));
            }
            catch (InvalidOperationException)
            {
                if (closing || IsDisposed || !IsHandleCreated) return null;
                throw;
            }
        }

        private Workspace OpenLocal()
        {
            return OpenLocalShell(AppPreferences.Load().DefaultShell);
        }

        private Workspace OpenLocalShell(LocalShell shell)
        {
            return OpenProcess(LocalTabTitle(shell), new LocalTerminal(shell), null, null);
        }

        private static string LocalTabTitle(LocalShell shell)
        {
            string title = shell == LocalShell.Cmd ? "本地" : LocalTerminal.ShellName(shell);
            return Program.IsAdministrator ? title + " · 管理员" : title;
        }

        private void ShowLocalShellMenu(Control source, Point at, Action<Action> openInGroup)
        {
            var menu = Ui.FieldMenu(false);
            foreach (LocalShell value in Enum.GetValues(typeof(LocalShell)))
            {
                LocalShell shell = value;
                MenuItem(menu, LocalTerminal.ShellName(shell), () => openInGroup(() => OpenLocalShell(shell)));
            }
            menu.Items.Add(new ToolStripSeparator());
            MenuItem(menu, "打开管理员终端", () => openInGroup(OpenAdministratorTerminal));
            ShowMenu(menu, source, at);
        }

        private void OpenAdministratorTerminal()
        {
            if (closing) return;
            if (Program.IsAdministrator)
            {
                OpenLocal();
                return;
            }
            const int cancelled = 1223;
            try
            {
                using (Process.Start(Program.AdministratorStartInfo())) { }
            }
            catch (Win32Exception error)
            {
                if (error.NativeErrorCode == cancelled) status.Text = "已取消打开管理员终端。";
                else Warn("无法打开管理员终端 · " + error.Message);
            }
        }

        private void OpenSerial(SessionProfile profile)
        {
            OpenSerial(profile, null, true);
        }

        private void OpenSerial(SessionProfile profile, Workspace beside, bool sideBySide)
        {
            var serial = new SerialPane(profile);
            var workspace = new Workspace { Serial = serial, Profile = profile, View = serial.Terminal };
            string title = profile == null ? "Console" : profile.Name;
            serial.Connected += delegate
            {
                var recent = serial.CaptureProfile(title);
                if (profile != null) recent.Id = profile.Id;
                RecordRecentConnection(recent);
            };
            AttachWorkspace(workspace, title, serial, beside, sideBySide);
            if (profile != null) serial.ConnectSaved();
            serial.FocusTerminal();
        }

        private Workspace OpenProcess(string title, InteractiveSession process, SshAccess access, SessionProfile profile)
        {
            return OpenProcess(title, process, access, profile, null, true);
        }

        private Workspace OpenProcess(string title, InteractiveSession process, SshAccess access, SessionProfile profile,
            Workspace beside, bool sideBySide)
        {
            var view = new TerminalView { Dock = DockStyle.Fill, TrackPromptInput = true };
            var workspace = new Workspace { Process = process, View = view, Profile = profile, Access = access };
            var preferences = AppPreferences.Load();
            view.SetHistoryLimit(preferences.ScrollbackLines);
            view.LocalInputUndo = preferences.RemoteInputUndo;
            view.RemoteKeyPriority = !workspace.Local;
            UpdateCommandHints(workspace);
            view.SetConnection(true, process is TelnetTerminal ? "\r\n" : "\r", true, false);
            view.CancelReconnect = () =>
            {
                var ssh = workspace.Process as SshTerminal;
                return (ssh != null && ssh.CancelZmodem()) || CancelReconnect(workspace);
            };
            view.GetPreviousConnectionCommand = () => workspace.Fallback != null && workspace.Fallback.Ready && !workspace.Reconnecting
                ? workspace.LastConnectionCommand ?? workspace.Profile.ConnectionCommand() : null;
            view.Input += delegate(string value)
            {
                var ssh = workspace.InputProcess as SshTerminal;
                if (ssh == null || ssh.Zmodem == null) workspace.InputProcess.Send(value);
            };
            view.ShellCommandSubmitted += command => TrackJumpCommand(workspace, command);
            view.Response += delegate(string value)
            {
                if (workspace.Fallback != null) return;
                var ssh = workspace.Process as SshTerminal;
                if ((ssh != null && ssh.Zmodem == null) ||
                    (workspace.Local && ((LocalTerminal)workspace.Process).Shell == LocalShell.Wsl))
                    workspace.Process.Send(value);
            };
            view.GridChanged += delegate(Size size) { workspace.InputProcess.Resize(size); };
            BindTerminalFileDrop(workspace);
            var panel = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Shell };
            panel.Controls.Add(view);
            workspace.Toolbar = new TerminalToolbar(view, workspace.Local ? new Action(() => InterruptCommand(workspace)) : null);
            workspace.ToolbarBar = new CollapsibleTerminalBar(workspace.Toolbar, view, 38, workspace.Local ? 590 : 480,
                preferences.Toolbar);
            panel.Controls.Add(workspace.ToolbarBar);
            if (profile != null)
            {
                var commandHints = new ToolStripMenuItem("Linux 命令提示");
                commandHints.Click += delegate { ToggleSshCommandHints(workspace); };
                view.ContextMenuStrip.Items.Add(commandHints);
                view.ContextMenuStrip.Opening += delegate
                {
                    commandHints.Visible = commandHintsEnabled;
                    commandHints.Enabled = workspace.CanShowCommandHints;
                };
            }
            AttachWorkspace(workspace, title, panel, beside, sideBySide);
            StartInteractiveProcess(workspace, profile);
            view.Focus();
            return workspace;
        }

        private bool terminalDropUploadEnabled;

        private void BindTerminalFileDrop(Workspace workspace)
        {
            workspace.View.AllowDrop = true;
            DragEventHandler preview = delegate(object sender, DragEventArgs e)
            {
                if (e.Data == null || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
                if (CanDropLocalFiles(workspace, e) || CanDropUpload(workspace, e))
                    e.Effect = DragDropEffects.Copy;
                else e.Effect = DragDropEffects.None;
            };
            workspace.View.DragEnter += preview;
            workspace.View.DragOver += preview;
            workspace.View.DragDrop += delegate(object sender, DragEventArgs e)
            {
                if (e.Data == null || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
                bool local = CanDropLocalFiles(workspace, e);
                if (!local && !CanDropUpload(workspace, e)) return;
                var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (paths == null || paths.Length == 0) return;
                if (!local)
                {
                    OpenTerminalDropUpload(workspace, paths);
                    return;
                }
                if (paths.Any(path => String.IsNullOrEmpty(path) || path.Any(Char.IsControl) ||
                    path.IndexOfAny(new[] { '"', '%' }) >= 0))
                {
                    status.Text = "文件路径包含 CMD 无法直接处理的字符。";
                    return;
                }
                string command = String.Join(" ", paths.Select(path => "\"" + path + "\""));
                if (!workspace.View.InsertCommand(command))
                    status.Text = "无法填入文件路径，路径可能过长。";
            };
        }

        private bool CanDropLocalFiles(Workspace workspace, DragEventArgs e)
        {
            return !closing && workspace.WorkingLocal && (!workspace.Local || ((LocalTerminal)workspace.Process).Shell == LocalShell.Cmd) &&
                !workspace.Closing && !workspace.Reconnecting &&
                workspace.InputProcess.Ready && (e.AllowedEffect & DragDropEffects.Copy) != 0 &&
                workspace.View.ShortcutState == ShortcutPromptState.Shell;
        }

        private static void StartInteractiveProcess(Workspace workspace, SessionProfile profile)
        {
            if (profile != null)
            {
                workspace.View.Feed("[正在连接 " + profile.ProtocolName + " · " + SshEndpoint(profile) + "]\r\n");
                workspace.ConnectionStarted = Environment.TickCount;
            }
            workspace.Process.Start(workspace.View.GridSize);
        }

        private bool ToggleSshCommandHints(Workspace workspace)
        {
            if (!commandHintsEnabled || workspace == null || !workspace.CanShowCommandHints) return false;
            if (workspace.CommandHints == null)
            {
                workspace.CommandHints = new SshCommandHints(() => ToggleSshCommandHints(workspace)) { Visible = false };
                workspace.View.Parent.Controls.Add(workspace.CommandHints);
            }
            workspace.CommandHints.Visible = !workspace.CommandHints.Visible;
            if (workspace.CommandHints.Visible) workspace.CommandHints.FocusQuery();
            else workspace.View.Focus();
            return true;
        }

        private void AddTab(Workspace workspace, string title, Control content)
        {
            AttachWorkspace(workspace, title, content, null, true);
        }

        private void AttachWorkspace(Workspace workspace, string title, Control content, Workspace beside, bool sideBySide)
        {
            workspace.Page = beside == null ? new PaneLayout { Text = title } : beside.Page;
            workspace.Pane = new Panel { Text = title, BackColor = Ui.Shell };
            workspace.Pane.Controls.Add(content);
            workspace.Pane.Enter += delegate { ActivateWorkspace(workspace); };
            if (workspace.View != null)
            {
                workspace.View.VisibleChanged += QueueTerminalBackdropUpdate;
                workspace.View.SizeChanged += QueueTerminalBackdropUpdate;
                workspace.View.LocationChanged += QueueTerminalBackdropUpdate;
                workspace.View.BackColorChanged += QueueTerminalBackdropUpdate;
                workspace.Pane.LocationChanged += QueueTerminalBackdropUpdate;
                workspace.View.ShortcutStatus += message => { if (Active == workspace) status.Text = message; };
                AddTerminalArrangementMenu(workspace);
                tabs.BindTerminalDropTarget(workspace.View, workspace.Page);
            }
            else tabs.BindTerminalDropTarget(workspace.FilePane.FileList, workspace.Page);
            workspaces.Add(workspace.Pane, workspace);
            workspace.Page.AddPane(workspace.Pane, beside == null ? null : beside.Pane, sideBySide);
            if (beside == null) tabs.AddSession(workspace.Page);
            else
            {
                tabs.RefreshPages();
                ActivateWorkspace(workspace);
            }
            UpdateActions();
        }

        private Workspace CurrentWorkspace(PaneLayout page)
        {
            Workspace workspace;
            return page != null && page.ActivePane != null && workspaces.TryGetValue(page.ActivePane, out workspace) ? workspace : null;
        }

        private void ActivateWorkspace(Workspace workspace)
        {
            if (closing || tabs.UpdatingPages || workspace.Closing || !workspaces.ContainsKey(workspace.Pane)) return;
            workspace.Page.ActivatePane(workspace.Pane);
            if (workspace.Local) workspace.Page.Text = workspace.Pane.Text;
            if (tabs.SelectedTab != workspace.Page) tabs.SelectedTab = workspace.Page;
            tabs.SetState(workspace.Page, workspace.TabState);
            UpdateActions();
        }

        private static void FocusWorkspace(Workspace workspace)
        {
            if (workspace == null || workspace.Closing) return;
            if (workspace.Serial != null) workspace.Serial.FocusTerminal();
            else if (workspace.View != null) workspace.View.Focus();
            else workspace.Pane.SelectNextControl(null, true, true, true, false);
        }

        private void CloseActive()
        {
            var active = Active;
            if (active != null) CloseWorkspace(active);
        }

        private void CloseWorkspace(Workspace workspace)
        {
            StopWorkspace(workspace);
            Poll();
        }

        private static void StopWorkspace(Workspace workspace)
        {
            workspace.Stop();
            if (workspace.Transfer != null) workspace.Transfer.Stop();
        }

        private void CloseTab(PaneLayout page)
        {
            var panes = page.Panes.ToArray();
            if (panes.Length == 0) return;
            foreach (var pane in panes) StopWorkspace(workspaces[pane]);
            Poll();
        }

        private void Poll()
        {
            RefreshLocalTabTitles();
            foreach (var workspace in workspaces.Values.ToArray())
            {
                if (workspace.Process != null)
                {
                    workspace.Toolbar.SetInterruptEnabled(workspace.CanInterrupt);
                    var ssh = workspace.Process as SshTerminal;
                    if (ssh != null && !workspace.Closing) ShowZmodemRequest(workspace, ssh);
                    if (!workspace.Ended && workspace.Process.WasReady)
                    {
                        workspace.EverConnected = true;
                        if (!workspace.Reconnecting) workspace.ManualReconnectAttempt = false;
                        if (workspace.AutoReconnectAttempt != 0)
                        {
                            workspace.AutoReconnectAttempt = 0;
                            workspace.View.Feed("[自动重连成功]\r\n");
                        }
                    }
                    if (!closing && !workspace.Closing && workspace.Fallback == null && !workspace.Reconnecting &&
                        workspace.PendingProfile != null && workspace.Process.WasReady)
                        ConfirmReplacement(workspace);
                    if (ssh != null && ssh.Authenticated && !workspace.AuthenticationSaved && !workspace.Ended && !closing && !workspace.Closing)
                    {
                        workspace.AuthenticationSaved = true;
                        workspace.SshCredentialsRejected = false;
                        var connected = workspace.ConnectionVerified;
                        workspace.ConnectionVerified = null;
                        if (connected != null) connected();
                        RememberAuthentication(workspace.Profile);
                        RecordRecentConnection(workspace.Profile);
                    }
                    if (workspace.Process is TelnetTerminal && workspace.Process.WasReady && !workspace.AuthenticationSaved &&
                        !workspace.Ended && !closing && !workspace.Closing)
                    {
                        workspace.AuthenticationSaved = true;
                        RecordRecentConnection(workspace.Profile);
                    }
                    if (!workspace.Ended)
                    {
                        var output = workspace.Process.TakeOutput();
                        if (output.Length != 0)
                        {
                            if (ssh != null) CheckJumpOutput(workspace, output);
                            workspace.View.Feed(output);
                        }
                    }
                    if (workspace.WaitingForAutoReconnect)
                    {
                        if (!closing && !workspace.Closing && unchecked(Environment.TickCount - workspace.AutoReconnectDue) >= 0)
                        {
                            workspace.AutoReconnectAttempt++;
                            RestartProcess(workspace);
                        }
                    }
                    else if (workspace.Fallback != null)
                        PollFallback(workspace);
                    else if (workspace.Process.Finished && workspace.Reconnecting && !closing && !workspace.Closing)
                        RestartProcess(workspace);
                    else if (workspace.Process.Finished && !workspace.Ended)
                        FinishInteractiveProcess(workspace, workspace.Process.Error);
                    else if (!workspace.Local && !workspace.Closing && !workspace.Process.WasReady)
                    {
                        var connectingSsh = workspace.Process as SshTerminal;
                        if (confirmingHost || (connectingSsh != null && connectingSsh.AwaitingAuthentication))
                            workspace.ConnectionStarted = Environment.TickCount;
                        else if (unchecked(Environment.TickCount - workspace.ConnectionStarted) >= 15000 &&
                            (connectingSsh == null || connectingSsh.ConnectionElapsed >= 15000))
                        {
                            workspace.Process.Stop();
                            FinishInteractiveProcess(workspace, "服务器在 15 秒内未完成连接。请检查地址、端口和网络。");
                        }
                    }
                }
                if (workspace.Closing && workspace.Idle)
                {
                    bool wasActive = Active == workspace;
                    workspaces.Remove(workspace.Pane);
                    if (workspace.TransferOwner != null)
                    {
                        workspace.TransferOwner.Transfer = null;
                        if (tabs.SelectedTab == workspace.Page && !workspace.TransferOwner.Closing)
                            ActivateWorkspace(workspace.TransferOwner);
                    }
                    workspace.Page.RemovePane(workspace.Pane);
                    workspace.Pane.Dispose();
                    if (workspace.Page.PaneCount == 0)
                    {
                        tabs.RemoveSession(workspace.Page);
                        workspace.Page.Dispose();
                    }
                    else
                    {
                        var remaining = CurrentWorkspace(workspace.Page);
                        if (remaining != null && remaining.Local) remaining.Page.Text = remaining.Pane.Text;
                        tabs.RefreshPages();
                        if (wasActive && Active != null && Active.Page == workspace.Page) FocusWorkspace(Active);
                    }
                    if (workspace.Access != null) workspace.Access.Dispose();
                    if (workspace.SecondFileAccess != null) workspace.SecondFileAccess.Dispose();
                    if (workspace.PendingAccess != null) workspace.PendingAccess.Dispose();
                }
                else if (workspace.Page.ActivePane == workspace.Pane) tabs.SetState(workspace.Page, workspace.TabState);
            }
            UpdateActions();
            if (closing && workspaces.Count == 0) Close();
        }

        private void RefreshLocalTabTitles()
        {
            if (closing) return;
            if (localShellScan != null)
            {
                if (!localShellScan.IsCompleted) return;
                var results = localShellScan.GetAwaiter().GetResult();
                localShellScan = null;
                foreach (var workspace in workspaces.Values)
                {
                    var terminal = workspace.Process as LocalTerminal;
                    LocalShell shell;
                    if (terminal == null || !terminal.Ready || workspace.Closing || !results.TryGetValue(terminal, out shell))
                        continue;
                    string title = LocalTabTitle(shell);
                    // A shell spawned to run a short command can appear in a single snapshot.
                    if (workspace.Pane.Text != title && workspace.PendingTabShell == shell)
                    {
                        workspace.Pane.Text = title;
                        if (workspace.Page.ActivePane == workspace.Pane) workspace.Page.Text = title;
                    }
                    workspace.PendingTabShell = shell;
                }
            }
            int now = Environment.TickCount;
            if (nextLocalShellScan.HasValue && unchecked(now - nextLocalShellScan.Value) < 0) return;
            nextLocalShellScan = unchecked(now + 250);
            var terminals = workspaces.Values.Where(workspace => !workspace.Closing)
                .Select(workspace => workspace.Process as LocalTerminal)
                .Where(terminal => terminal != null && terminal.Ready && terminal.Shell != LocalShell.Wsl).ToArray();
            if (terminals.Length != 0)
                localShellScan = Task.Run(() => LocalTerminal.ActiveShells(terminals));
        }

        private void FinishInteractiveProcess(Workspace workspace, string error, bool allowRetry = true)
        {
            workspace.Ended = true;
            workspace.JumpTarget = null;
            workspace.JumpOutputTail = null;
            workspace.JumpServer = null;
            workspace.ManualReconnectAttempt = false;
            workspace.ConnectionError = error;
            workspace.View.SetConnection(false, "\r", false, false);
            if (workspace.CommandHints != null) workspace.CommandHints.Hide();
            workspace.View.ResetSessionInputModes();
            workspace.View.Feed("\r\n" + (String.IsNullOrEmpty(error) ? "[会话已结束]" : "[连接失败] " + error) + "\r\n");
            bool pendingReplacement = workspace.PendingProfile != null;
            var ssh = workspace.Process as SshTerminal;
            if (ssh != null && ssh.AuthenticationRejected &&
                (!pendingReplacement || SameSshHost(workspace.Profile, workspace.PendingProfile)))
            {
                workspace.SshCredentialsRejected = true;
                workspace.View.Feed("[可使用“重新连接”重新输入 SSH 凭据]\r\n");
            }
            ClearPendingConnection(workspace);
            if (workspace.Local || closing || workspace.Closing) return;
            if (allowRetry && !pendingReplacement && workspace.Process.CanRetryConnection &&
                (workspace.Process.TransportLost || workspace.AutoReconnectAttempt != 0))
            {
                var preferences = AppPreferences.Load();
                if (workspace.AutoReconnectAttempt < preferences.AutoReconnectAttempts)
                {
                    workspace.WaitingForAutoReconnect = true;
                    workspace.AutoReconnectDue = unchecked(Environment.TickCount + preferences.AutoReconnectSeconds * 1000);
                    workspace.View.Feed("[" + preferences.AutoReconnectSeconds + " 秒后自动重连，第 " + (workspace.AutoReconnectAttempt + 1) +
                        " / " + preferences.AutoReconnectAttempts + " 次，按 Ctrl+C 取消]\r\n");
                    return;
                }
            }
            if (workspace.AutoReconnectAttempt > 0)
                workspace.View.Feed("[已结束自动重连]\r\n");
            workspace.AutoReconnectAttempt = 0;
            BeginLocalPrompt(workspace);
        }

        private void PollFallback(Workspace workspace)
        {
            var terminal = workspace.Fallback;
            var output = terminal.TakeOutput();
            if (output.Length != 0) workspace.View.Feed(output);
            if (workspace.Closing || closing) return;
            if (workspace.Reconnecting && terminal.Finished)
            {
                RestartProcess(workspace);
                return;
            }
            if (workspace.Reconnecting || workspace.AskingCredentials) return;
            string request = terminal.TakeConnectionRequest();
            if (request != null)
                BeginInvoke(new Action(delegate
                {
                    if (!closing && !workspace.Closing && Object.ReferenceEquals(workspace.Fallback, terminal))
                        DispatchCommand(workspace, request);
                }));
            if (terminal.Finished && workspace.View.IsConnected) workspace.View.SetConnection(false, "\r", false, false);
        }

        private void UpdateCommandHints(Workspace workspace)
        {
            if (workspace.Process == null) return;
            workspace.View.CommandHintMode = !commandHintsEnabled ? TerminalCommandHintMode.Off
                : workspace.Fallback != null ? TerminalCommandHintMode.SuperTerm
                : workspace.Local ? (((LocalTerminal)workspace.Process).Shell == LocalShell.Wsl ?
                    TerminalCommandHintMode.Linux : TerminalCommandHintMode.Windows)
                : workspace.Process is SshTerminal ? TerminalCommandHintMode.Linux : TerminalCommandHintMode.Off;
        }

        private void BeginLocalPrompt(Workspace workspace)
        {
            workspace.View.RemoteKeyPriority = false;
            workspace.View.TrackPromptInput = true;
            workspace.View.CommandHintMode = commandHintsEnabled ? TerminalCommandHintMode.SuperTerm : TerminalCommandHintMode.Off;
            StartFallbackIfNeeded(workspace);
            if (Active == workspace && (workspace.View.Focused || !ContainsFocus)) FocusWorkspace(workspace);
        }

        private static void StartFallbackIfNeeded(Workspace workspace)
        {
            if (workspace.Fallback != null)
            {
                if (!workspace.Fallback.Finished) return;
                string pending = workspace.Fallback.TakeOutput();
                if (pending.Length != 0) workspace.View.Feed(pending);
            }
            workspace.Fallback = new LocalTerminal(true);
            workspace.View.PreserveOutput();
            workspace.View.SetConnection(true, "\r", true, false);
            workspace.Fallback.Start(workspace.View.GridSize);
        }

        private void UpdateActions()
        {
            QueueTerminalBackdropUpdate(this, EventArgs.Empty);
            var active = Active;
            UpdateCommandShortcutVisibility(active);
            cancelArrangement.Visible = tabs.Arrangement != PaneArrangement.Single;
            files.Enabled = CanOpenFiles(active);
            UpdateCaptureButton();
            saveHere.Enabled = CanSaveWorkspace(active);
            bool busy = active != null && active.TabState == SessionTabState.Busy;
            cancelConnection.Visible = busy && !active.Closing && !active.Local && active.Serial == null;
            connection.ForeColor = busy ? Ui.Accent : Ui.Muted;
            string detail = ConnectionDetails(active);
            bool hasTerminal = active != null && active.View != null;
            if (hasTerminal) detail += "  ·  " + active.View.RetainedLineCount.ToString("N0") + " 行";
            if (connection.Text != detail)
            {
                connection.Text = detail;
                hints.SetToolTip(connection, hasTerminal ? detail + "\r\n当前终端屏幕及回滚缓冲区保留的行数。" : detail);
            }
        }

        private void Warn(string message) { MessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }

        protected override bool ProcessCmdKey(ref Message message, Keys keyData)
        {
            if ((keyData & Keys.Modifiers) == Keys.Alt)
            {
                var key = keyData & Keys.KeyCode;
                if (key == Keys.D0 && tabs.ShowTabSwitcher(this)) return true;
                if (key >= Keys.D1 && key <= Keys.D9 && tabs.SelectNumber(key - Keys.D0)) return true;
            }
            if (keyData == (Keys.Control | Keys.Tab) || keyData == (Keys.Control | Keys.PageDown))
                return tabs.SelectRelative(1) || base.ProcessCmdKey(ref message, keyData);
            if (keyData == (Keys.Control | Keys.Shift | Keys.Tab) || keyData == (Keys.Control | Keys.PageUp))
                return tabs.SelectRelative(-1) || base.ProcessCmdKey(ref message, keyData);
            if (keyData == (Keys.Control | Keys.Shift | Keys.T) && !closing) { OpenLocal(); return true; }
            if (keyData == (Keys.Control | Keys.Shift | Keys.W)) { CloseActive(); return true; }
            if (keyData == (Keys.Control | Keys.Shift | Keys.K)) { quick.Focus(); return true; }
            if (keyData == (Keys.Control | Keys.Shift | Keys.H) && ToggleSshCommandHints(Active)) return true;
            if (keyData == Keys.Escape)
            {
                if (shortcutBar != null && shortcutBar.DismissFolder()) return true;
                var active = Active;
                if (active != null && active.CommandHints != null && active.CommandHints.ContainsFocus && ToggleSshCommandHints(active)) return true;
            }
            if (keyData == (Keys.Control | Keys.Shift | Keys.N)) { OpenWindow(); return true; }
            if (keyData == (Keys.Control | Keys.Shift | Keys.C) && InterruptCommand(Active)) return true;
            return base.ProcessCmdKey(ref message, keyData);
        }

        private static bool InterruptCommand(Workspace workspace)
        {
            if (workspace == null || !workspace.CanInterrupt) return false;
            if (!workspace.InputProcess.Send("\u0003")) return false;
            workspace.View.Focus();
            return true;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (!e.Cancel && e.CloseReason == CloseReason.UserClosing && !closing && DeferExitForCapture())
            {
                e.Cancel = true;
                return;
            }
            if (!e.Cancel && preferencesWindow != null) preferencesWindow.Close();
            if (!e.Cancel && workspaces.Count != 0)
            {
                e.Cancel = true;
                closing = true;
                foreach (var workspace in workspaces.Values) workspace.Stop();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (preferencesWindow != null) preferencesWindow.Dispose();
                update.Dispose();
                ReleaseCapture();
                captureTimer.Dispose();
                hints.Dispose();
                if (sessionIcons != null) sessionIcons.Dispose();
                if (terminalBackdrop != null) terminalBackdrop.Dispose();
            }
            base.Dispose(disposing);
        }

        private sealed class Workspace
        {
            public PaneLayout Page;
            public Panel Pane;
            public SerialPane Serial;
            public TerminalView View;
            public TerminalToolbar Toolbar;
            public SshCommandHints CommandHints;
            public CollapsibleTerminalBar ToolbarBar;
            public InteractiveSession Process;
            public LocalTerminal Fallback;
            public SessionProfile Profile;
            public SshAccess Access;
            public SshAccess SecondFileAccess;
            public SessionProfile PendingProfile;
            public SessionProfile JumpTarget;
            public string JumpOutputTail;
            public JumpServerSession JumpServer;
            public SshTerminal JumpFileTerminal;
            public JumpServerTarget JumpFileTarget;
            public SshAccess PendingAccess;
            public Action ConnectionVerified;
            public FileTransferPane FilePane;
            public Workspace Transfer, TransferOwner;
            public bool Closing, Ended, AuthenticationSaved, Reconnecting, EverConnected, AskingCredentials;
            public bool ManualReconnectAttempt;
            public bool SshCredentialsRejected;
            public LocalShell? PendingTabShell;
            public string LastConnectionCommand;
            public int ConnectionStarted;
            public string ConnectionError;
            public bool WaitingForAutoReconnect;
            public int AutoReconnectDue, AutoReconnectAttempt;
            public bool AutoReconnecting { get { return WaitingForAutoReconnect || (AutoReconnectAttempt > 0 && !Process.WasReady); } }
            public bool Local { get { return Process is LocalTerminal; } }
            public bool WorkingLocal { get { return Local || Fallback != null; } }
            public InteractiveSession InputProcess { get { return Fallback ?? Process; } }
            public bool CanShowCommandHints { get { return Process is SshTerminal && Process.Ready && !Closing && !Ended && !Reconnecting && PendingProfile == null; } }
            public bool CanInterrupt { get { return WorkingLocal && InputProcess.Ready && !Closing; } }
            public bool Idle { get { return FilePane != null ? !FilePane.IsBusy : Serial != null ? Serial.IsIdle :
                (Process.Finished || (Closing && !Local && !Process.WasReady)) && (Fallback == null || Fallback.Finished); } }
            public SessionTabState TabState
            {
                get
                {
                    if (Closing || Reconnecting || AutoReconnecting) return SessionTabState.Busy;
                    if (Serial != null) return Serial.TabState;
                    if (FilePane != null) return FilePane.TabState;
                    if (Ended || Process.Finished) return !Local && EverConnected ? SessionTabState.Disconnected : SessionTabState.Idle;
                    return Process.Ready ? SessionTabState.Ready : SessionTabState.Busy;
                }
            }
            public void Stop()
            {
                if (Closing) return;
                Closing = true;
                if (FilePane != null) FilePane.Stop();
                else if (Serial != null) Serial.Stop();
                else
                {
                    Process.Stop();
                    if (Fallback != null) Fallback.Stop();
                }
            }
        }
    }
}
