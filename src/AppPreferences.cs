using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SuperTerm
{
    internal enum ToolbarVisibility { Collapsed, Expanded, Hidden }

    internal sealed class AppPreferences
    {
        internal const int DefaultRecentConnectionCount = 20;
        internal const int MaxRecentConnectionCount = 100;
        private static readonly string PathName = Path.Combine(ProfileStore.DataDirectory, "preferences.txt");
        private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RemoteUndoEnabled = "RemoteInputUndo=1";
        private const string CommandHintsDisabled = "CommandHints=0";
        private const string StartMenuDisabled = "StartMenuShortcut=0";
        private const string CommandShortcutBarHidden = "CommandShortcutBar=0";
        private const string OpenConsoleHidden = "OpenConsoleButton=0";
        private const string MfaHidden = "MfaButton=0";
        private const string LocalDirectoryOption = "LocalTerminalDirectory=";
        public bool CollapseSessions;
        public ToolbarVisibility Toolbar = ToolbarVisibility.Expanded;
        public bool RemoteInputUndo = true;
        public bool CommandHints = true;
        public bool AddToStartMenu = true;
        public bool HideCommandShortcutBar;
        internal const int DefaultCommandShortcutsPerRow = 8;
        internal const int MaxCommandShortcutsPerRow = 20;
        public int CommandShortcutsPerRow = DefaultCommandShortcutsPerRow;
        public bool HideOpenConsoleButton;
        public bool HideMfaButton;
        public string LocalTerminalDirectory = "";
        public int AutoReconnectAttempts = 3;
        public int AutoReconnectSeconds = 3;
        public int RecentConnectionCount = DefaultRecentConnectionCount;
        public LocalShell DefaultShell = LocalShell.Cmd;
        public int ScrollbackLines = TerminalBuffer.DefaultHistoryLimit;

        public static AppPreferences Load()
        {
            var result = new AppPreferences();
            try
            {
                var lines = File.ReadAllLines(PathName);
                if (lines.Length >= 2)
                {
                    result.CollapseSessions = lines[0] != "0";
                    ToolbarVisibility mode;
                    bool legacy = lines.Length >= 3 && (lines[1] == "0" || lines[1] == "1");
                    int toolbarLine = legacy ? 2 : 1;
                    string toolbar = lines[toolbarLine];
                    if (Enum.TryParse(toolbar, out mode) && Enum.IsDefined(typeof(ToolbarVisibility), mode)) result.Toolbar = mode;
                    var options = lines.Skip(toolbarLine + 1);
                    // Earlier versions represented a saved unchecked option by omitting this line.
                    result.RemoteInputUndo = options.Contains(RemoteUndoEnabled);
                    result.CommandHints = !options.Contains(CommandHintsDisabled);
                    result.AddToStartMenu = !options.Contains(StartMenuDisabled);
                    result.HideCommandShortcutBar = options.Contains(CommandShortcutBarHidden);
                    result.CommandShortcutsPerRow = ReadNumber(options, "CommandShortcutsPerRow=", 0,
                        MaxCommandShortcutsPerRow, DefaultCommandShortcutsPerRow);
                    result.HideOpenConsoleButton = options.Contains(OpenConsoleHidden);
                    result.HideMfaButton = options.Contains(MfaHidden);
                    var directory = options.FirstOrDefault(line => line.StartsWith(LocalDirectoryOption, StringComparison.Ordinal));
                    if (directory != null) result.LocalTerminalDirectory = directory.Substring(LocalDirectoryOption.Length);
                    result.AutoReconnectAttempts = ReadNumber(options, "AutoReconnectAttempts=", 0, 10, 3);
                    result.AutoReconnectSeconds = ReadNumber(options, "AutoReconnectSeconds=", 1, 30, 3);
                    result.RecentConnectionCount = ReadNumber(options, "RecentConnectionCount=", 0,
                        MaxRecentConnectionCount, DefaultRecentConnectionCount);
                    result.DefaultShell = (LocalShell)ReadNumber(options, "DefaultLocalShell=", 0, (int)LocalShell.Wsl, 0);
                    result.ScrollbackLines = ReadNumber(options, "ScrollbackLines=", 0, TerminalBuffer.MaxHistoryLimit,
                        TerminalBuffer.DefaultHistoryLimit);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return result;
        }

        private static int ReadNumber(System.Collections.Generic.IEnumerable<string> lines, string prefix, int minimum, int maximum, int fallback)
        {
            string option = lines.FirstOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal));
            int value;
            return option != null && Int32.TryParse(option.Substring(prefix.Length), NumberStyles.None,
                CultureInfo.InvariantCulture, out value) && value >= minimum && value <= maximum ? value : fallback;
        }

        internal static bool TryLocalTerminalDirectory(string value, out string directory)
        {
            directory = "";
            string path = value.Trim();
            if (path.Length == 0) return true;
            if (path.Length >= 2 && path[0] == '"' && path[path.Length - 1] == '"')
                path = path.Substring(1, path.Length - 2);
            if (path.Length < 3 || path[1] != ':' || (path[2] != '\\' && path[2] != '/') || path.Any(Char.IsControl))
                return false;
            try
            {
                string fullPath = Path.GetFullPath(path);
                if (!Directory.Exists(fullPath)) return false;
                directory = fullPath;
                return true;
            }
            catch (ArgumentException) { return false; }
            catch (NotSupportedException) { return false; }
            catch (IOException) { return false; }
        }

        public void Save()
        {
            ProfileStore.WriteAtomically(PathName, stream =>
            {
                using (var writer = new StreamWriter(stream))
                {
                    writer.WriteLine(CollapseSessions ? "1" : "0");
                    writer.WriteLine(Toolbar);
                    if (RemoteInputUndo) writer.WriteLine(RemoteUndoEnabled);
                    if (!CommandHints) writer.WriteLine(CommandHintsDisabled);
                    if (!AddToStartMenu) writer.WriteLine(StartMenuDisabled);
                    if (HideCommandShortcutBar) writer.WriteLine(CommandShortcutBarHidden);
                    writer.WriteLine("CommandShortcutsPerRow=" + CommandShortcutsPerRow.ToString(CultureInfo.InvariantCulture));
                    if (HideOpenConsoleButton) writer.WriteLine(OpenConsoleHidden);
                    if (HideMfaButton) writer.WriteLine(MfaHidden);
                    if (LocalTerminalDirectory.Length != 0) writer.WriteLine(LocalDirectoryOption + LocalTerminalDirectory);
                    writer.WriteLine("AutoReconnectAttempts=" + AutoReconnectAttempts.ToString(CultureInfo.InvariantCulture));
                    writer.WriteLine("AutoReconnectSeconds=" + AutoReconnectSeconds.ToString(CultureInfo.InvariantCulture));
                    writer.WriteLine("RecentConnectionCount=" + RecentConnectionCount.ToString(CultureInfo.InvariantCulture));
                    writer.WriteLine("DefaultLocalShell=" + ((int)DefaultShell).ToString(CultureInfo.InvariantCulture));
                    writer.WriteLine("ScrollbackLines=" + ScrollbackLines.ToString(CultureInfo.InvariantCulture));
                }
            });
        }

        public static bool StartsAtLogin()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunPath))
                return key != null && key.GetValue("SuperTerm") is string;
        }

        public static void SetStartsAtLogin(bool enabled)
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunPath, true) ??
                (enabled ? Registry.CurrentUser.CreateSubKey(RunPath) : null))
            {
                if (enabled) key.SetValue("SuperTerm", "\"" + Application.ExecutablePath + "\"", RegistryValueKind.String);
                else if (key != null) key.DeleteValue("SuperTerm", false);
            }
        }

        public static void UpdateStartupPath()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunPath, true))
                {
                    if (key == null) return;
                    if (key.GetValue(ProfileStore.LegacyProductName) is string)
                    {
                        if (!(key.GetValue(Program.DisplayName) is string))
                            key.SetValue(Program.DisplayName, "\"" + Application.ExecutablePath + "\"", RegistryValueKind.String);
                        key.DeleteValue(ProfileStore.LegacyProductName, false);
                    }
                    string previous = key.GetValue(Program.DisplayName) as string;
                    if (previous == null) return;
                    string path = previous.Trim('"');
                    string name = Path.GetFileName(path);
                    if (String.Equals(name, ProfileStore.LegacyProductName + ".exe", StringComparison.OrdinalIgnoreCase) ||
                        (String.Equals(name, "SuperTerm.exe", StringComparison.OrdinalIgnoreCase) && !File.Exists(path)))
                        key.SetValue("SuperTerm", "\"" + Application.ExecutablePath + "\"", RegistryValueKind.String);
                }
            }
            catch (IOException) { }
            catch (ArgumentException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
        }
    }

    internal sealed partial class MainWindow
    {
        private PreferencesWindow preferencesWindow;

        private void ShowPreferences()
        {
            if (closing) return;
            var existing = Application.OpenForms.OfType<PreferencesWindow>().FirstOrDefault();
            if (existing != null)
            {
                existing.ShowAttention();
                return;
            }
            try
            {
                var originalAppearance = TerminalAppearance.Load();
                var dialog = new PreferencesWindow(AppPreferences.Load(), originalAppearance, AppPreferences.StartsAtLogin())
                {
                    ManageCommandShortcuts = ShowCommandShortcuts,
                    ApplyChanges = settings => ApplyPreferences(settings, originalAppearance),
                    StartPosition = FormStartPosition.Manual
                };
                preferencesWindow = dialog;
                dialog.FormClosed += delegate { preferencesWindow = null; };
                var bounds = Screen.FromControl(this).WorkingArea;
                dialog.Location = new Point(Math.Max(bounds.Left, Math.Min(bounds.Right - dialog.Width,
                    Left + (Width - dialog.Width) / 2)), Math.Max(bounds.Top, Math.Min(bounds.Bottom - dialog.Height,
                    Top + (Height - dialog.Height) / 2)));
                dialog.Show();
            }
            catch (Exception error)
            {
                if (preferencesWindow != null) preferencesWindow.Dispose();
                preferencesWindow = null;
                Warn(error.Message);
            }
        }

        private static void ApplyPreferences(PreferencesWindow dialog, TerminalAppearance originalAppearance)
        {
            var before = AppPreferences.Load();
            var preferences = dialog.Preferences;
            if (before.AddToStartMenu != preferences.AddToStartMenu)
                StartMenuShortcut.Apply(preferences.AddToStartMenu);
            if (dialog.StartAtLogin != AppPreferences.StartsAtLogin())
                AppPreferences.SetStartsAtLogin(dialog.StartAtLogin);
            preferences.Save();
            var appearance = TerminalAppearance.Load();
            bool appearanceChanged = appearance.ApplyEdits(originalAppearance, dialog.Appearance);
            if (appearanceChanged) appearance.Save();
            foreach (var window in Application.OpenForms.OfType<MainWindow>().ToArray())
            {
                if (window.closing) continue;
                window.commandHintsEnabled = preferences.CommandHints;
                window.hideCommandShortcutBar = preferences.HideCommandShortcutBar;
                window.UpdateCommandShortcutVisibility(window.Active);
                window.updateQuickHintVisibility();
                window.setOpenConsoleHidden(preferences.HideOpenConsoleButton);
                window.setMfaHidden(preferences.HideMfaButton);
                window.ApplyRecentConnectionCount(preferences.RecentConnectionCount);
                if (before.CollapseSessions != preferences.CollapseSessions)
                    window.setSidebarCollapsed(preferences.CollapseSessions);
                foreach (var workspace in window.workspaces.Values)
                {
                    if (workspace.View != null)
                    {
                        workspace.View.SetHistoryLimit(preferences.ScrollbackLines);
                        workspace.View.LocalInputUndo = preferences.RemoteInputUndo;
                    }
                    window.UpdateCommandHints(workspace);
                    if (preferences.AutoReconnectAttempts == 0) window.CancelAutoReconnect(workspace);
                    if (!preferences.CommandHints && workspace.CommandHints != null) workspace.CommandHints.Hide();
                    if (appearanceChanged && workspace.Serial != null) workspace.Serial.SetAppearance(appearance);
                    if (appearanceChanged && workspace.Toolbar != null) workspace.Toolbar.SetAppearance(appearance);
                    var bar = workspace.Serial == null ? workspace.ToolbarBar : workspace.Serial.Toolbar;
                    if (bar != null && before.Toolbar != preferences.Toolbar) bar.SetMode(preferences.Toolbar);
                }
            }
        }
    }

    internal sealed class PreferencesWindow : ThemeWindow
    {
        public AppPreferences Preferences { get; private set; }
        public TerminalAppearance Appearance { get; private set; }
        public bool StartAtLogin { get; private set; }
        public Action<IWin32Window> ManageCommandShortcuts { get; set; }
        public Action<PreferencesWindow> ApplyChanges { get; set; }
        private readonly Timer attentionTimer = new Timer { Interval = 150 };
        private readonly Control caption;
        private int attentionSteps;

        public void ShowAttention()
        {
            Activate();
            attentionSteps = 4;
            caption.BackColor = Ui.Hover;
            attentionTimer.Start();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) attentionTimer.Dispose();
            base.Dispose(disposing);
        }

        public PreferencesWindow(AppPreferences preferences, TerminalAppearance appearance, bool startAtLogin) : base(false)
        {
            Text = "设置";
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(870, 590);
            Appearance = appearance.Copy();

            var frame = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
                Padding = new Padding(25, 0, 25, 0) };
            frame.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
            frame.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            frame.RowStyles.Add(new RowStyle(SizeType.Absolute, 88));
            caption = Caption(Text, false);
            caption.Padding = new Padding(3, 0, 0, 0);
            frame.Controls.Add(caption, 0, 0);
            attentionTimer.Tick += delegate
            {
                caption.BackColor = --attentionSteps % 2 == 0 ? Ui.Hover : Ui.Shell;
                if (attentionSteps == 0)
                {
                    caption.BackColor = Ui.Shell;
                    attentionTimer.Stop();
                }
            };

            const int optionHeight = 46, optionPadding = 6;
            const int terminalDirectoryRow = 6, terminalDirectoryHeight = 72;
            const int commandHelpRow = 11, commandHelpHeight = 132;
            const int reconnectRow = 13, reconnectRowHeight = 62;
            int[] rowHeights = { optionHeight, optionHeight, optionHeight, optionHeight, optionHeight, 74,
                terminalDirectoryHeight, optionHeight, optionHeight, optionHeight, optionHeight, commandHelpHeight,
                optionHeight, reconnectRowHeight, optionHeight, optionHeight, optionHeight, optionHeight, optionHeight, optionHeight };
            var options = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
            var layout = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 2, RowCount = rowHeights.Length,
                Height = rowHeights.Sum() + 2 * optionPadding, Margin = Padding.Empty,
                Padding = new Padding(0, optionPadding + 4, 0, optionPadding) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int height in rowHeights) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            options.Controls.Add(layout);
            var pages = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            pages.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 155));
            pages.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var navigation = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, AutoScroll = true,
                WrapContents = false, Margin = new Padding(0, 0, 16, 0), Padding = new Padding(4, 4, 4, 0), BackColor = Ui.Panel };
            pages.Controls.Add(navigation, 0, 0);
            var pageContent = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            var usage = new UsageGuide { Visible = false };
            pageContent.Controls.Add(options);
            pageContent.Controls.Add(usage);
            pages.Controls.Add(pageContent, 1, 0);
            frame.Controls.Add(pages, 0, 1);

            var sessions = Check("启动时收起会话栏", preferences.CollapseSessions);
            var toolbar = Ui.Choice("启动时收起", "启动时展开", "完全隐藏");
            toolbar.SelectedIndex = (int)preferences.Toolbar;
            var size = Ui.Choice(Enumerable.Range(9, 22).Select(value => (object)(value.ToString(CultureInfo.InvariantCulture) + " pt")).ToArray());
            size.MaxDropDownItems = 11;
            size.SelectedIndex = Appearance.Size - 9;
            var ip = Check("IP 地址", Appearance.HighlightIp);
            var words = Check("关键词", Appearance.HighlightWords);
            var highlights = new TableLayoutPanel { Height = 32, ColumnCount = 2, RowCount = 1 };
            highlights.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
            highlights.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
            highlights.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            ip.Dock = words.Dock = DockStyle.Fill;
            ip.Margin = words.Margin = Padding.Empty;
            highlights.Controls.Add(ip, 0, 0);
            highlights.Controls.Add(words, 1, 0);
            var style = Ui.Button("配色、字体加粗和自定义关键词", ButtonKind.Secondary);
            style.Height = 31;
            style.Click += delegate
            {
                using (var dialog = new AppearanceWindow(Appearance))
                    if (dialog.ShowDialog(this) == DialogResult.OK) Appearance = dialog.Appearance;
            };
            var startup = Check("登录 Windows 时启动 " + Program.DisplayName, startAtLogin);
            var startMenu = Check("添加到开始菜单", preferences.AddToStartMenu);
            var undo = Check("本地终端启用 Ctrl+Z 输入撤销", preferences.RemoteInputUndo);
            var hints = new ToolTip { AutoPopDelay = 20000, InitialDelay = 400, ReshowDelay = 120 };
            hints.SetToolTip(undo, "适用于支持 Ctrl+_ 的远端行编辑器，例如 Bash / Readline。关闭时 Ctrl+Z 使用终端原有行为。");
            hints.SetToolTip(startMenu, "开启后可在 Windows 搜索中找到 SuperTerm。取消勾选并应用即可移除快捷方式。");
            Disposed += delegate { hints.Dispose(); };
            var commandHints = Check("显示快速命令及终端命令提示", preferences.CommandHints);
            var hintInfo = Ui.Button("!", ButtonKind.Secondary);
            hintInfo.AccessibleName = "查看支持提示的命令";
            hintInfo.Size = new Size(25, 25);
            hintInfo.Margin = new Padding(2, 2, 0, 0);
            var hintControls = new FlowLayoutPanel { Height = 32, WrapContents = false };
            commandHints.AutoSize = true;
            commandHints.Padding = new Padding(0, 0, 10, 0);
            commandHints.Margin = Padding.Empty;
            hintControls.Controls.Add(commandHints);
            hintControls.Controls.Add(hintInfo);
            string supportedCommands = "快速命令栏 · Windows\r\n" + QuickCommandHint.WindowsCommands +
                "\r\n\r\nSSH 终端 · Linux\r\n" + SshCommandHints.LinuxCommands;
            var commandList = new TextBox { Text = supportedCommands, AccessibleName = "支持提示的命令清单",
                Multiline = true, ReadOnly = true, WordWrap = true, ScrollBars = ScrollBars.Vertical,
                Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, BackColor = Ui.Field, ForeColor = Ui.Ink };
            var commandHelp = new ThemeFrame { Dock = DockStyle.Fill, Margin = new Padding(3, 1, 3, 1),
                Padding = new Padding(12, 9, 9, 8), Visible = false };
            commandHelp.Controls.Add(commandList);
            layout.Controls.Add(commandHelp, 0, commandHelpRow);
            layout.SetColumnSpan(commandHelp, 2);
            var manageKeys = Ui.Button("管理已导入的 SSH 私钥…", ButtonKind.Secondary);
            manageKeys.Height = 31;
            manageKeys.Click += delegate
            {
                try { using (var window = new PrivateKeyWindow()) window.ShowDialog(this); }
                catch (Exception error) { MessageBox.Show(this, error.Message, "SSH 密钥管理", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            };
            SettingsWindow.AddRow(layout, 0, "会话栏", sessions);
            SettingsWindow.AddRow(layout, 1, "终端工具栏", toolbar);
            SettingsWindow.AddRow(layout, 2, "字体大小", size);
            SettingsWindow.AddRow(layout, 3, "终端外观", style);
            SettingsWindow.AddRow(layout, 4, "高亮显示", highlights);
            var hideOpenConsole = Check("隐藏「打开 Console」按钮", preferences.HideOpenConsoleButton);
            var hideMfa = Check("隐藏 MFA 功能", preferences.HideMfaButton);
            var mainActions = new TableLayoutPanel { Height = 66, ColumnCount = 1, RowCount = 2 };
            mainActions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            mainActions.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            mainActions.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            mainActions.Controls.Add(hideOpenConsole, 0, 0);
            mainActions.Controls.Add(hideMfa, 0, 1);
            SettingsWindow.AddRow(layout, 5, "主界面按钮", mainActions);

            var terminalDirectory = new CommandTextBox { Text = preferences.LocalTerminalDirectory, AccessibleName = "本地终端默认目录" };
            terminalDirectory.SetPlaceholder(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            const string directoryInstructions = "留空使用 Windows 用户目录。";
            var directoryHint = Ui.Label(directoryInstructions, Ui.Muted);
            directoryHint.AutoSize = false;
            directoryHint.Dock = DockStyle.Fill;
            var directoryField = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2,
                Margin = new Padding(3, 0, 3, 0) };
            directoryField.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            directoryField.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 91));
            directoryField.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
            directoryField.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            directoryField.Controls.Add(new DialogField(terminalDirectory) { Margin = new Padding(0, 0, 8, 0) }, 0, 0);
            var browseDirectory = Ui.Button("浏览…", ButtonKind.Secondary, Glyph.Folder);
            browseDirectory.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            browseDirectory.Height = 33;
            browseDirectory.Margin = Padding.Empty;
            directoryField.Controls.Add(browseDirectory, 1, 0);
            directoryField.Controls.Add(directoryHint, 0, 1);
            directoryField.SetColumnSpan(directoryHint, 2);
            SettingsWindow.AddRow(layout, terminalDirectoryRow, "本地终端默认目录", directoryField);
            terminalDirectory.TextChanged += delegate
            {
                directoryHint.ForeColor = Ui.Muted;
                directoryHint.Text = directoryInstructions;
            };
            browseDirectory.Click += delegate
            {
                string selected;
                AppPreferences.TryLocalTerminalDirectory(terminalDirectory.Text, out selected);
                using (var picker = new FolderBrowserDialog { Description = "选择本地终端的启动目录",
                    ShowNewFolderButton = false, SelectedPath = selected.Length == 0 ?
                        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : selected })
                {
                    if (picker.ShowDialog(this) == DialogResult.OK) terminalDirectory.Text = picker.SelectedPath;
                }
            };
            var shortcuts = Ui.Button("管理已保存的快捷命令…", ButtonKind.Secondary);
            shortcuts.Height = 31;
            shortcuts.Click += delegate { if (ManageCommandShortcuts != null) ManageCommandShortcuts(this); };
            SettingsWindow.AddRow(layout, 7, "快捷命令", shortcuts);
            var hideShortcuts = Check("隐藏终端底部的快捷命令栏", preferences.HideCommandShortcutBar);
            SettingsWindow.AddRow(layout, 8, "快捷命令栏", hideShortcuts);
            SettingsWindow.AddRow(layout, 9, "命令提示", hintControls);
            SettingsWindow.AddRow(layout, 10, "快捷键", undo);
            SettingsWindow.AddRow(layout, 12, "SSH 密钥", manageKeys);
            var reconnectAttempts = Ui.Choice(Enumerable.Range(0, 11).Select(value => (object)(value == 0 ? "关闭" : "最多 " + value + " 次")).ToArray());
            var reconnectDelay = Ui.Choice(Enumerable.Range(1, 30).Select(value => (object)("间隔 " + value + " 秒")).ToArray());
            reconnectAttempts.MaxDropDownItems = reconnectDelay.MaxDropDownItems = 11;
            reconnectAttempts.AccessibleName = "自动重连次数";
            reconnectDelay.AccessibleName = "自动重连间隔";
            reconnectAttempts.SelectedIndex = preferences.AutoReconnectAttempts;
            reconnectDelay.SelectedIndex = preferences.AutoReconnectSeconds - 1;
            reconnectDelay.Enabled = reconnectAttempts.SelectedIndex > 0;
            reconnectAttempts.SelectedIndexChanged += delegate { reconnectDelay.Enabled = reconnectAttempts.SelectedIndex > 0; };
            var reconnect = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Margin = new Padding(3, 0, 3, 0) };
            reconnect.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            reconnect.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            reconnect.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            reconnectAttempts.Anchor = reconnectDelay.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            reconnectAttempts.Margin = new Padding(0, 0, 6, 0);
            reconnectDelay.Margin = new Padding(6, 0, 0, 0);
            reconnect.Controls.Add(reconnectAttempts, 0, 0);
            reconnect.Controls.Add(reconnectDelay, 1, 0);
            SettingsWindow.AddRow(layout, reconnectRow, "自动重连", reconnect);
            reconnect.Dock = DockStyle.Fill;
            const string recentCountHelp = "0–100 条，设为 0 时关闭最近连接";
            var recentCount = new ThemeCombo { DropDownStyle = ComboBoxStyle.DropDown, MaxDropDownItems = 5,
                Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = Padding.Empty, AccessibleName = "最近连接显示条数" };
            recentCount.Items.AddRange(Enumerable.Range(0, AppPreferences.MaxRecentConnectionCount + 1)
                .Select(value => (object)value.ToString(CultureInfo.InvariantCulture)).ToArray());
            recentCount.SelectedIndex = preferences.RecentConnectionCount;
            var recentHint = Ui.Label(recentCountHelp, Ui.Muted);
            recentHint.Anchor = AnchorStyles.Left;
            recentHint.Margin = new Padding(12, 0, 0, 0);
            var recentField = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Height = 42, Margin = new Padding(3, 0, 3, 0) };
            recentField.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 106));
            recentField.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            recentField.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            recentField.Controls.Add(recentCount, 0, 0);
            recentField.Controls.Add(recentHint, 1, 0);
            SettingsWindow.AddRow(layout, 14, "最近连接显示条数", recentField);
            recentCount.TextChanged += delegate
            {
                recentHint.Text = recentCountHelp;
                recentHint.ForeColor = Ui.Muted;
            };
            SettingsWindow.AddRow(layout, 15, "Windows 搜索", startMenu);
            SettingsWindow.AddRow(layout, 16, "开机自启", startup);
            var openData = Ui.Button("打开数据目录", ButtonKind.Secondary, Glyph.Folder);
            openData.Height = 31;
            hints.SetToolTip(openData, ProfileStore.DataDirectory);
            openData.Click += delegate
            {
                try
                {
                    string directory = Directory.CreateDirectory(ProfileStore.DataDirectory).FullName;
                    using (Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true, Verb = "open" })) { }
                }
                catch (Exception error)
                {
                    MessageBox.Show(this, "无法打开数据目录。\r\n" + error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };
            SettingsWindow.AddRow(layout, 17, "程序数据", openData);
            var shell = Ui.Choice(Enum.GetValues(typeof(LocalShell)).Cast<LocalShell>()
                .Select(value => (object)LocalTerminal.ShellName(value)).ToArray());
            shell.SelectedIndex = (int)preferences.DefaultShell;
            SettingsWindow.AddRow(layout, 18, "默认本地 Shell", shell);
            var scrollback = new TextBox { Text = preferences.ScrollbackLines.ToString(CultureInfo.InvariantCulture),
                AccessibleName = "回滚行数", TextAlign = HorizontalAlignment.Center };
            SettingsWindow.AddRow(layout, 19, "回滚行数（0–20000）", new DialogField(scrollback));

            var sections = new[] { "界面与外观", "终端操作", "连接", "Windows", "本地与回滚", "使用说明" };
            int[] starts = { 0, 6, 12, 15, 18, rowHeights.Length, rowHeights.Length };
            bool commandHelpExpanded = false;
            var sectionButtons = new ThemeButton[sections.Length];
            Action<int> selectSection = index =>
            {
                int first = starts[index], last = starts[index + 1];
                options.Visible = first != last;
                usage.Visible = first == last;
                if (index != 1) commandHelpExpanded = false;
                layout.SuspendLayout();
                // Use a framed dimension that WinForms scales even while option rows are hidden.
                float scale = frame.Padding.Left / 25f;
                for (int row = 0; row < rowHeights.Length; row++)
                    layout.RowStyles[row].Height = row >= first && row < last && (row != commandHelpRow || commandHelpExpanded)
                        ? (int)Math.Round(rowHeights[row] * scale) : 0;
                foreach (Control control in layout.Controls)
                {
                    int row = layout.GetRow(control);
                    control.Visible = row >= first && row < last && (row != commandHelpRow || commandHelpExpanded);
                }
                layout.Height = (int)Math.Round(layout.RowStyles.Cast<RowStyle>().Sum(styleRow => styleRow.Height)) + layout.Padding.Vertical;
                layout.ResumeLayout(true);
                options.AutoScrollPosition = Point.Empty;
                for (int i = 0; i < sectionButtons.Length; i++) sectionButtons[i].Active = i == index;
                hintInfo.Active = commandHelpExpanded;
            };
            for (int index = 0; index < sections.Length; index++)
            {
                int page = index;
                var button = sectionButtons[index] = Ui.Button(sections[index], ButtonKind.Quiet);
                button.AccessibleName = "设置分类 " + sections[index];
                button.Size = new Size(125, 37);
                button.Click += delegate { selectSection(page); };
                navigation.Controls.Add(button);
            }
            hintInfo.Click += delegate
            {
                commandHelpExpanded = !commandHelpExpanded;
                selectSection(1);
                if (commandHelpExpanded)
                {
                    commandList.SelectionStart = 0;
                    commandList.ScrollToCaret();
                }
            };

            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2,
                Margin = new Padding(0, 14, 0, 0), Padding = new Padding(0, 0, 0, 8) };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.RowStyles.Add(new RowStyle(SizeType.Absolute, 1));
            footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var divider = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Line, Margin = Padding.Empty };
            footer.Controls.Add(divider, 0, 0);
            footer.SetColumnSpan(divider, 2);
            var version = Ui.Label(Program.DisplayName + "  v" + Program.Version, Ui.Muted);
            version.Anchor = AnchorStyles.Left;
            footer.Controls.Add(version, 0, 1);
            var actions = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Anchor = AnchorStyles.Right, Margin = Padding.Empty,
                FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
            var accept = Ui.Button("应用", ButtonKind.Primary);
            var cancel = Ui.Button("取消", ButtonKind.Secondary);
            accept.Size = cancel.Size = new Size(98, 36);
            accept.Margin = new Padding(10, 0, 3, 0);
            cancel.Margin = Padding.Empty;
            accept.Click += delegate
            {
                int scrollbackLines;
                if (!Int32.TryParse(scrollback.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out scrollbackLines) ||
                    scrollbackLines < 0 || scrollbackLines > TerminalBuffer.MaxHistoryLimit)
                {
                    selectSection(4);
                    scrollback.Focus();
                    scrollback.SelectAll();
                    return;
                }
                int historyCount;
                if (!Int32.TryParse(recentCount.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out historyCount) ||
                    historyCount < 0 || historyCount > AppPreferences.MaxRecentConnectionCount)
                {
                    selectSection(2);
                    recentHint.Text = "请输入 0 到 100 之间的整数。";
                    recentHint.ForeColor = Ui.Red;
                    recentCount.Focus();
                    recentCount.SelectAll();
                    return;
                }
                string directory = preferences.LocalTerminalDirectory;
                if (terminalDirectory.Text != directory &&
                    !AppPreferences.TryLocalTerminalDirectory(terminalDirectory.Text, out directory))
                {
                    selectSection(1);
                    directoryHint.ForeColor = Ui.Red;
                    directoryHint.Text = "请输入可访问的盘符目录，例如 D:\\Work。";
                    terminalDirectory.Focus();
                    return;
                }
                Preferences = new AppPreferences { CollapseSessions = sessions.Checked,
                    Toolbar = (ToolbarVisibility)toolbar.SelectedIndex, RemoteInputUndo = undo.Checked, CommandHints = commandHints.Checked,
                    AddToStartMenu = startMenu.Checked, HideCommandShortcutBar = hideShortcuts.Checked,
                    CommandShortcutsPerRow = AppPreferences.Load().CommandShortcutsPerRow,
                    HideOpenConsoleButton = hideOpenConsole.Checked,
                    HideMfaButton = hideMfa.Checked,
                    LocalTerminalDirectory = directory,
                    AutoReconnectAttempts = reconnectAttempts.SelectedIndex,
                    AutoReconnectSeconds = reconnectDelay.SelectedIndex + 1,
                    RecentConnectionCount = historyCount, DefaultShell = (LocalShell)shell.SelectedIndex,
                    ScrollbackLines = scrollbackLines };
                Appearance.Size = size.SelectedIndex + 9;
                Appearance.HighlightIp = ip.Checked;
                Appearance.HighlightWords = words.Checked;
                StartAtLogin = startup.Checked;
                try { if (ApplyChanges != null) ApplyChanges(this); }
                catch (Exception error)
                {
                    MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                DialogResult = DialogResult.OK;
                if (ApplyChanges != null && !Modal) Close();
            };
            cancel.DialogResult = DialogResult.Cancel;
            cancel.Click += delegate { if (ApplyChanges != null && !Modal) Close(); };
            actions.Controls.AddRange(new Control[] { accept, cancel });
            footer.Controls.Add(actions, 1, 1);
            frame.Controls.Add(footer, 0, 2);
            Controls.Add(frame);
            Load += delegate
            {
                var workArea = Screen.FromControl(Owner ?? this).WorkingArea;
                var fitted = new Size(Math.Min(Width, workArea.Width), Math.Min(Height, workArea.Height));
                if (fitted != Size) Size = fitted;
                selectSection(0);
            };
            AcceptButton = accept;
            CancelButton = cancel;
        }

        private static ThemeCheck Check(string text, bool value)
        {
            return new ThemeCheck { Text = text, Checked = value, Height = 30, Width = text.Length * 14 + 27 };
        }

    }
}
