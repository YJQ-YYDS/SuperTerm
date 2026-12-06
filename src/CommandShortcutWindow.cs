using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed class CommandShortcutEditor : ThemeWindow
    {
        private const int CommandFieldHeight = 205, VariableFieldHeight = 104, OptionHeight = 34;
        public CommandShortcut Shortcut { get; private set; }

        private CommandShortcutEditor(CommandShortcut current, Action<CommandShortcut> persist) : base(false)
        {
            Text = current == null ? "添加快捷命令" : "编辑快捷命令";
            ClientSize = new Size(790, 600);
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            var layout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2, RowCount = 9,
                Padding = new Padding(16, 0, 16, 12) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 126));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int height in new[] { 48, 44, OptionHeight, CommandFieldHeight, VariableFieldHeight, OptionHeight, OptionHeight, 42, 43 })
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            var caption = Caption(Text, false);
            layout.Controls.Add(caption, 0, 0);
            layout.SetColumnSpan(caption, 2);
            var name = new TextBox { Text = current == null ? "" : current.Name, MaxLength = CommandShortcut.NameLimit, AccessibleName = "名称（可留空）" };
            var command = new ShortcutTemplateBox(current == null ? "" : current.Command);
            var password = new TextBox { UseSystemPasswordChar = true, MaxLength = CommandShortcut.CommandLimit, AccessibleName = "密码" };
            var variables = new ShortcutVariableFields(current == null ? null : current.Variables);
            SettingsWindow.AddRow(layout, 1, "名称（可留空）", new DialogField(name));
            var contentLabel = Ui.Label("命令内容", Ui.Muted);
            contentLabel.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            contentLabel.Margin = new Padding(3, 10, 3, 0);
            layout.Controls.Add(contentLabel, 0, 3);
            var commandField = new DialogField(command, command.CreateLineMargin()) { Dock = DockStyle.Fill };
            var passwordField = new DialogField(password) { Dock = DockStyle.Fill };
            var content = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            content.Controls.AddRange(new Control[] { commandField, passwordField });
            layout.Controls.Add(content, 1, 3);
            var variableLabel = Ui.Label("变量（选填）", Ui.Muted);
            variableLabel.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            variableLabel.Margin = contentLabel.Margin;
            layout.Controls.Add(variableLabel, 0, 4);
            layout.Controls.Add(variables, 1, 4);
            var sequence = new ThemeCheck { Text = "多条命令（按换行、; 或 ；分隔）",
                Checked = current == null || current.IsSequence, Height = 30, Anchor = AnchorStyles.Left | AnchorStyles.Right };
            var flow = new ThemeCheck { Text = "终端流程", Checked = current != null && current.TerminalFlow,
                Height = 30, AutoSize = true };
            var recognize = new ThemeCheck { Text = "识别 $变量", Checked = current == null || current.Variables != null ||
                (!current.ShellScript && !CommandShortcut.TemplateVariable.IsMatch(current.Command)), Height = 30, AutoSize = true };
            var modes = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 2, RowCount = 1 };
            modes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 68));
            modes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32));
            modes.Controls.Add(sequence, 0, 0);
            modes.Controls.Add(recognize, 1, 0);
            layout.Controls.Add(modes, 1, 5);
            bool autoExecuteBeforeFlow = current != null && current.AutoExecute;
            var autoExecute = new ThemeCheck { Text = "点击后自动执行（免回车）",
                Checked = flow.Checked || autoExecuteBeforeFlow, Height = 30, Anchor = AnchorStyles.Left | AnchorStyles.Right };
            var runModes = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 2, RowCount = 1 };
            runModes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 68));
            runModes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32));
            runModes.Controls.Add(autoExecute, 0, 0);
            runModes.Controls.Add(flow, 1, 0);
            layout.Controls.Add(runModes, 1, 6);
            var authentication = new ThemeCheck { Text = "用于密码认证", Checked = current != null && current.ForAuthentication,
                Height = 30, Anchor = AnchorStyles.Left | AnchorStyles.Right };
            layout.Controls.Add(authentication, 1, 2);
            var hint = Ui.Label("", Ui.Muted);
            hint.Dock = DockStyle.Fill;
            hint.AutoSize = false;
            layout.Controls.Add(hint, 1, 7);
            var viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            int commandHeight = CommandFieldHeight, variablesHeight = VariableFieldHeight, optionHeight = OptionHeight;
            Action fit = delegate
            {
                var area = Screen.FromControl(Owner ?? this).WorkingArea;
                Size = new Size(Math.Min(Width, area.Width - 20), Math.Min(layout.Height + Padding.Vertical, area.Height - 20));
                Location = new Point(Math.Max(area.Left, Math.Min(Left, area.Right - Width)),
                    Math.Max(area.Top, Math.Min(Top, area.Bottom - Height)));
            };
            Action arrange = delegate
            {
                bool passwordMode = authentication.Checked;
                commandField.Visible = !passwordMode;
                passwordField.Visible = passwordMode;
                variableLabel.Visible = variables.Visible = !passwordMode;
                sequence.Enabled = autoExecute.Enabled = !passwordMode && !flow.Checked;
                recognize.Enabled = flow.Enabled = !passwordMode;
                layout.RowStyles[3].Height = passwordMode ? layout.RowStyles[1].Height : commandHeight;
                layout.RowStyles[4].Height = passwordMode ? 0 : variablesHeight;
                layout.RowStyles[5].Height = layout.RowStyles[6].Height = optionHeight;
                commandField.PerformLayout();
                layout.PerformLayout();
                if (Visible) fit();
            };
            Action describe = delegate
            {
                bool passwordMode = authentication.Checked;
                contentLabel.Text = passwordMode ? "密码" : "命令内容\r\n\r\n行号  实际行\r\n↳    自动折行";
                hint.Text = passwordMode ? "点击后向当前终端发送密码并回车。密码仅保存在当前 Windows 账户。" :
                    "变量名用 $ 加大写字母，值留空时会在发送前询问。" +
                    (sequence.Checked ? (autoExecute.Checked ? " 点击后依次执行。" : " 按一次 Enter 开始依次执行。") :
                        (autoExecute.Checked ? " 点击后执行。" : " 填入后按 Enter 执行。"));
                if (!passwordMode && flow.Checked)
                    hint.Text = "点击后自动开始。@if contains 文本 判断上一条回显。\r\n" +
                        "可用 @elif、@else、@endif 和 @stop。";
                if (passwordMode && current != null && current.ForAuthentication && password.TextLength == 0)
                    hint.Text = "密码留空可保留原密码。点击快捷项后会向当前终端发送密码并回车。";
                if (!passwordMode && current != null && current.ShellScript && command.Text == current.Command)
                    hint.Text = "此项保留旧版脚本内容。改为普通命令或终端流程后即可运行。";
                hint.ForeColor = Ui.Muted;
            };
            autoExecute.CheckedChanged += delegate { describe(); };
            sequence.CheckedChanged += delegate { describe(); };
            Action refreshVariables = delegate
            {
                command.HighlightVariables(recognize.Checked);
                variables.UpdateNames(command.Text, recognize.Checked);
            };
            recognize.CheckedChanged += delegate { refreshVariables(); };
            bool sequenceBeforeFlow = sequence.Checked || (flow.Checked && command.Text.IndexOf('\n') >= 0);
            flow.CheckedChanged += delegate
            {
                if (flow.Checked)
                {
                    sequenceBeforeFlow = sequence.Checked;
                    autoExecuteBeforeFlow = autoExecute.Checked;
                }
                sequence.Checked = !flow.Checked && (sequenceBeforeFlow || command.Text.IndexOf('\n') >= 0);
                autoExecute.Checked = flow.Checked || autoExecuteBeforeFlow;
                sequence.Enabled = autoExecute.Enabled = !authentication.Checked && !flow.Checked;
                describe();
            };
            authentication.CheckedChanged += delegate
            {
                if (!authentication.Checked) password.Clear();
                arrange();
                describe();
            };
            bool hadLineBreak = command.Text.IndexOf('\n') >= 0;
            command.TextChanged += delegate
            {
                bool hasLineBreak = command.Text.IndexOf('\n') >= 0;
                if (hasLineBreak && !hadLineBreak && !flow.Checked) sequence.Checked = true;
                hadLineBreak = hasLineBreak;
                refreshVariables();
                describe();
            };
            password.TextChanged += delegate { if (authentication.Checked) describe(); };
            arrange();
            describe();
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
            var save = Ui.Button("保存", ButtonKind.Primary);
            var cancel = Ui.Button("取消", ButtonKind.Secondary);
            save.Size = cancel.Size = new Size(86, 32);
            save.Click += delegate
            {
                bool passwordMode = authentication.Checked;
                bool flowMode = !passwordMode && flow.Checked;
                bool keepLegacy = !passwordMode && current != null && current.ShellScript && command.Text == current.Command;
                if (keepLegacy && flowMode)
                {
                    hint.Text = "请先把旧版脚本改为逐行命令和终端流程指令。";
                    hint.ForeColor = Ui.Red;
                    command.Focus();
                    return;
                }
                string text = passwordMode ? "" : !keepLegacy && !flowMode && sequence.Checked ?
                    CommandShortcut.NormalizeSequence(command.Text) : command.Text;
                string assignments = variables.Assignments();
                if (!passwordMode)
                {
                    Dictionary<string, string> parsed;
                    if (!CommandShortcut.TryReadVariables(assignments, out parsed))
                    {
                        hint.Text = "请每行填写一个变量，例如 $txt=123.txt。变量名可用英文字母、数字和下划线，且不能重复或以数字开头。";
                        hint.ForeColor = Ui.Red;
                        variables.Focus();
                        return;
                    }
                }
                var value = new CommandShortcut { Id = current == null ? Guid.NewGuid() : current.Id,
                    Name = name.Text.Trim(), Command = text,
                    AutoExecute = !passwordMode && (flowMode ? autoExecuteBeforeFlow : autoExecute.Checked),
                    Variables = passwordMode || !recognize.Checked ? null : assignments, ShellScript = keepLegacy,
                    TerminalFlow = flowMode };
                if (flowMode)
                {
                    try { ShortcutTerminalFlow.Parse(text, null); }
                    catch (InvalidDataException error)
                    {
                        hint.Text = error.Message;
                        hint.ForeColor = Ui.Red;
                        command.Focus();
                        return;
                    }
                }
                if (passwordMode)
                {
                    if (password.TextLength == 0 && current != null) value.ProtectedPassword = current.ProtectedPassword;
                    else if (password.TextLength != 0 && CommandShortcut.IsSingleLine(password.Text))
                    {
                        try { value.SavePassword(password.Text); }
                        catch (CryptographicException) { hint.Text = "当前 Windows 账户无法加密密码。"; hint.ForeColor = Ui.Red; return; }
                    }
                }
                if (!value.IsValid() || (!passwordMode && !keepLegacy && !flowMode && !sequence.Checked && !CommandShortcut.IsSingleLine(text)))
                {
                    hint.Text = passwordMode ? "请输入一行密码。" :
                        sequence.Checked ? "请输入有效的命令。" :
                        "请输入一行命令，或勾选「多条命令」。";
                    hint.ForeColor = Ui.Red;
                    if (passwordMode) password.Focus();
                    else command.Focus();
                    return;
                }
                try { persist(value); }
                catch (Exception error)
                {
                    hint.Text = error.Message;
                    hint.ForeColor = Ui.Red;
                    return;
                }
                Shortcut = value;
                DialogResult = DialogResult.OK;
            };
            cancel.DialogResult = DialogResult.Cancel;
            buttons.Controls.AddRange(new Control[] { save, cancel });
            layout.Controls.Add(buttons, 1, 8);
            viewport.Controls.Add(layout);
            Controls.Add(viewport);
            AcceptButton = save;
            CancelButton = cancel;
            Shown += delegate
            {
                float scale = layout.RowStyles[1].Height / 44F;
                commandHeight = (int)Math.Round(CommandFieldHeight * scale);
                variablesHeight = (int)Math.Round(VariableFieldHeight * scale);
                optionHeight = (int)Math.Round(OptionHeight * scale);
                fit();
                refreshVariables();
                if (current == null) name.Focus();
                else if (authentication.Checked) password.Focus();
                else command.Focus();
            };
        }

        internal static void Edit(IWin32Window owner, CommandShortcutStore store, CommandShortcut current, Guid parentId,
            Action<Guid> completed)
        {
            var existing = Application.OpenForms.OfType<CommandShortcutEditor>().FirstOrDefault();
            if (existing != null)
            {
                existing.Activate();
                return;
            }
            var dialog = new CommandShortcutEditor(current, entry =>
            {
                store.Update(entries =>
                {
                    if (current == null)
                    {
                        entry.ParentId = parentId;
                        entries.Add(entry);
                    }
                    else
                    {
                        int index = entries.FindIndex(item => item.Id == current.Id);
                        if (index < 0) throw new InvalidOperationException("这条快捷命令已被删除。");
                        entry.ParentId = entries[index].ParentId;
                        entries[index] = entry;
                    }
                });
            });
            dialog.ShowNonModal(owner, () => completed(dialog.Shortcut.Id));
        }

        public static bool Delete(IWin32Window owner, CommandShortcutStore store, CommandShortcut current)
        {
            string title = current.Title.Length > 80 ? current.Title.Substring(0, 80) + "…" : current.Title;
            if (MessageBox.Show(owner, "删除「" + title + "」？", "快捷命令", MessageBoxButtons.YesNo,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return false;
            store.Update(entries => entries.RemoveAll(item => item.Id == current.Id));
            return true;
        }
    }

    internal sealed class CommandShortcutWindow : ThemeWindow
    {
        private const string DragFormat = "SuperTerm.CommandShortcutManager";
        private ListViewItem dropTarget;
        private TreeNode folderDropTarget;
        private bool dropAfter;
        private Guid dropParent;
        private Guid? dropAnchor;
        private bool rebuildingFolders;
        private Dictionary<Guid, CommandShortcut> byId;
        private readonly Dictionary<Guid, TreeNode> folderNodes = new Dictionary<Guid, TreeNode>();
        private readonly TreeView folders = new TreeView { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None,
            BackColor = Ui.Panel, ForeColor = Ui.Ink, HideSelection = false, ShowLines = true, ShowRootLines = true,
            LineColor = Ui.Muted, ShowNodeToolTips = true, AllowDrop = true, Indent = 19, AccessibleName = "快捷命令目录" };
        private readonly Label directoryTitle = Ui.Label("", Ui.Ink);
        private readonly Label empty = Ui.Label("", Ui.Muted);
        private readonly ToolTip directoryTip = new ToolTip();
        private TreeNode allNode;
        private readonly CommandShortcutStore store;
        private readonly Action changed;
        private CommandShortcut[] entries;
        private readonly Action updateActions;
        private readonly CommandTextBox search = new CommandTextBox { AccessibleName = "搜索快捷命令" };
        private readonly Label status = Ui.Label("", Ui.Muted);
        private readonly HashSet<Guid> checkedIds = new HashSet<Guid>();
        private bool rebuildingList;
        private readonly ThemeCheck showContent = new ThemeCheck { Text = "悬停显示命令内容", AutoSize = true };
        private readonly ListView list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
            MultiSelect = true, CheckBoxes = true, HideSelection = false, HeaderStyle = ColumnHeaderStyle.Nonclickable,
            BorderStyle = BorderStyle.None, ShowItemToolTips = true, AccessibleName = "快捷命令列表", AllowDrop = true };

        private CommandShortcut Selected { get { return list.SelectedItems.Count == 1 ? (CommandShortcut)list.SelectedItems[0].Tag : null; } }
        private Guid? Scope { get { return folders.SelectedNode == null ? null : folders.SelectedNode.Tag as Guid?; } }
        private Guid SelectedParent { get { return Scope ?? Guid.Empty; } }

        public CommandShortcutWindow(CommandShortcutStore store, Action changed) : base(true)
        {
            this.store = store;
            this.changed = changed;
            entries = store.Load();
            byId = entries.ToDictionary(item => item.Id);
            Text = "快捷命令管理";
            ClientSize = new Size(728, 508);
            MinimumSize = new Size(550, 350);
            // Keep the docked controls outside the native resize hit area.
            Padding = new Padding(Math.Max(9, SystemInformation.FrameBorderSize.Width + 1));
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5,
                Padding = new Padding(14, 0, 14, 12) };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 49));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 47));
            layout.Controls.Add(Caption(Text, false), 0, 0);
            var searchRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty };
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 53));
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            searchRow.Controls.Add(Ui.Label("搜索", Ui.Muted), 0, 0);
            searchRow.Controls[0].Anchor = AnchorStyles.Left;
            search.SetPlaceholder("按名称、命令或目录搜索");
            searchRow.Controls.Add(new DialogField(search) { Dock = DockStyle.Fill }, 1, 0);
            search.TextChanged += delegate { RefreshListKeeping(SelectedIds()); };
            layout.Controls.Add(searchRow, 0, 1);
            showContent.Anchor = AnchorStyles.Left;
            showContent.Margin = new Padding(6, 0, 0, 4);
            showContent.Checked = AppPreferences.Load().ShowShortcutCommandContent;
            bool restoringContent = false;
            showContent.CheckedChanged += delegate
            {
                if (restoringContent) return;
                var preferences = AppPreferences.Load();
                bool previous = preferences.ShowShortcutCommandContent;
                preferences.ShowShortcutCommandContent = showContent.Checked;
                try { preferences.Save(); }
                catch (Exception error)
                {
                    restoringContent = true;
                    showContent.Checked = previous;
                    restoringContent = false;
                    status.ForeColor = Ui.Red;
                    status.Text = error.Message;
                    return;
                }
                this.changed();
                foreach (ListViewItem row in list.Items)
                    row.ToolTipText = CommandShortcutBar.EntryTooltip((CommandShortcut)row.Tag, showContent.Checked);
            };
            layout.Controls.Add(showContent, 0, 2);

            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = Padding.Empty, Padding = new Padding(0, 1, 0, 5) };
            var edit = AddAction(actions, "编辑", Glyph.None, () => Edit(Selected));
            var delete = AddAction(actions, "删除所选", Glyph.None, Delete);
            var up = AddAction(actions, "上移", Glyph.ChevronUp, () => MoveSelection(-1));
            var down = AddAction(actions, "下移", Glyph.Chevron, () => MoveSelection(1));
            var fileActions = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = false, Anchor = AnchorStyles.Right, Margin = Padding.Empty };
            AddAction(fileActions, "导入", Glyph.Import, Import);
            var export = Ui.Button("导出", ButtonKind.Secondary, Glyph.Export);
            export.Size = new Size(78, 29);
            var exportMenu = Ui.FieldMenu(false);
            exportMenu.Name = "CommandShortcutExportMenu";
            var exportSelected = exportMenu.Items.Add("导出所选…", null, delegate { Export(ExportIds()); });
            var exportAll = exportMenu.Items.Add("导出全部…", null, delegate { Export(null); });
            var exportDirectory = exportMenu.Items.Add("导出当前目录…", null, delegate { Export(new HashSet<Guid> { SelectedParent }); });
            export.Click += delegate
            {
                int count = ExportIds().Count;
                exportSelected.Text = count == 0 ? "导出所选…" : "导出所选（" + count + " 条）…";
                exportSelected.Enabled = count != 0;
                exportAll.Enabled = entries.Any(entry => !entry.ForAuthentication);
                exportDirectory.Available = SelectedParent != Guid.Empty;
                exportMenu.Show(export, Point.Empty, ToolStripDropDownDirection.AboveRight);
            };
            Disposed += delegate { exportMenu.Dispose(); };
            fileActions.Controls.Add(export);

            var display = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(12, 0, 0, 0) };
            display.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            display.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            display.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var perRow = Ui.Choice(new object[] { "单行" }.Concat(Enumerable.Range(1, AppPreferences.MaxCommandShortcutsPerRow)
                .Select(value => (object)value.ToString(CultureInfo.InvariantCulture))).ToArray());
            perRow.AccessibleName = "每行显示的快捷命令数";
            perRow.MaxDropDownItems = 8;
            perRow.Width = 88;
            perRow.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            perRow.Margin = new Padding(0, 3, 0, 0);
            perRow.SelectedIndex = AppPreferences.Load().CommandShortcutsPerRow;
            perRow.SelectedIndexChanged += delegate
            {
                try
                {
                    var preferences = AppPreferences.Load();
                    preferences.CommandShortcutsPerRow = perRow.SelectedIndex;
                    preferences.Save();
                    this.changed();
                }
                catch (Exception error) { status.ForeColor = Ui.Red; status.Text = error.Message; }
            };
            var perRowLabel = Ui.Label("每行显示", Ui.Muted);
            perRowLabel.Anchor = AnchorStyles.Left;
            perRowLabel.Margin = new Padding(0, 0, 8, 0);
            display.Controls.Add(perRowLabel, 0, 0);
            display.Controls.Add(perRow, 1, 0);
            searchRow.Controls.Add(display, 2, 0);
            perRow.SizeChanged += delegate
            {
                // The native combo adjusts its height when its handle acquires the monitor DPI.
                layout.RowStyles[1].Height = Math.Max(layout.RowStyles[1].Height, perRow.Height + 2 * perRow.Margin.Top);
            };

            list.Columns.Add("名称", 125);
            list.Columns.Add("命令", 225);
            list.Columns.Add("目录", 105);
            list.SmallImageList = CreateIcons(new Size(16, Math.Max(23, Font.Height + 8)), Glyph.Terminal, Glyph.Lock);
            list.SizeChanged += delegate { FitColumns(); };
            list.KeyDown += delegate(object sender, KeyEventArgs args)
            {
                if (args.KeyData != (Keys.Control | Keys.A)) return;
                foreach (ListViewItem row in list.Items) row.Selected = true;
                args.SuppressKeyPress = true;
            };
            var listFrame = new ThemeFrame { Dock = DockStyle.Fill, Margin = Padding.Empty };
            var listHost = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Field };
            empty.AutoSize = false;
            empty.TextAlign = ContentAlignment.MiddleCenter;
            empty.Dock = DockStyle.Fill;
            empty.AllowDrop = true;
            listHost.Controls.Add(list);
            listHost.Controls.Add(empty);
            listFrame.Controls.Add(listHost);
            list.ItemActivate += delegate { edit.PerformClick(); };
            list.MouseClick += delegate(object sender, MouseEventArgs args)
            {
                var row = list.GetItemAt(args.X, args.Y);
                var item = row == null ? null : row.Tag as CommandShortcut;
                if (item == null) return;
                if (args.Button != MouseButtons.Right) return;
                if (!row.Selected) { list.SelectedIndices.Clear(); row.Selected = true; }
                var menu = Ui.FieldMenu(false);
                MainWindow.MenuItem(menu, "编辑…", () => Change(() => Edit(item)));
                if (item.ParentId != Guid.Empty)
                    MainWindow.MenuItem(menu, "移到上一级", () => Change(() => MoveUp(item)));
                MainWindow.MenuItem(menu, "导出所选…", () => Export(ExportIds()), ExportIds().Count != 0);
                MainWindow.MenuItem(menu, "删除所选…", () => Change(Delete), ActionIds().Count != 0);
                MainWindow.ShowMenu(menu, list, args.Location);
            };
            list.ItemDrag += delegate(object sender, ItemDragEventArgs e)
            {
                var row = e.Item as ListViewItem;
                if (row == null || e.Button != MouseButtons.Left || list.SelectedItems.Count > 1) return;
                Drag(list, (CommandShortcut)row.Tag);
            };
            BindDrop(list);
            BindDrop(empty);
            updateActions = delegate
            {
                edit.Enabled = Selected != null;
                delete.Enabled = checkedIds.Count != 0 || list.SelectedItems.Count != 0;
                up.Enabled = Sibling(Selected, -1) != null;
                down.Enabled = Sibling(Selected, 1) != null;
                export.Enabled = entries.Any(entry => !entry.ForAuthentication);
            };
            list.SelectedIndexChanged += delegate { updateActions(); };
            list.ItemChecked += delegate(object sender, ItemCheckedEventArgs args)
            {
                if (rebuildingList || !(args.Item.Tag is CommandShortcut)) return;
                var item = (CommandShortcut)args.Item.Tag;
                if (args.Item.Checked) checkedIds.Add(item.Id);
                else checkedIds.Remove(item.Id);
                updateActions();
                UpdateSelectionStatus();
            };
            var panes = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            panes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 26));
            panes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 74));
            panes.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            panes.Controls.Add(BuildDirectoryPane(), 0, 0);
            var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
                Margin = Padding.Empty, Padding = new Padding(10, 5, 10, 9), BackColor = Ui.Field };
            right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            right.RowStyles.Add(new RowStyle(SizeType.Absolute, 41));
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var add = Ui.Button("添加命令", ButtonKind.Primary, Glyph.Plus);
            add.Size = new Size(103, 30);
            add.Click += delegate { Change(() => Edit(null)); };
            right.Controls.Add(PaneHeading(directoryTitle, add), 0, 0);
            right.Controls.Add(actions, 0, 1);
            right.Controls.Add(listFrame, 0, 2);
            var content = new ThemeFrame { Dock = DockStyle.Fill, Margin = Padding.Empty };
            content.Controls.Add(right);
            panes.Controls.Add(content, 1, 0);
            layout.Controls.Add(panes, 0, 3);

            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 7, 0, 0) };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            status.AutoSize = false;
            status.AutoEllipsis = true;
            status.Dock = DockStyle.Fill;
            footer.Controls.Add(status, 0, 0);
            var close = Ui.Button("完成", ButtonKind.Primary);
            close.Size = new Size(77, 29);
            close.DialogResult = DialogResult.OK;
            fileActions.Controls.Add(close);
            footer.Controls.Add(fileActions, 1, 0);
            layout.Controls.Add(footer, 0, 4);
            Controls.Add(layout);
            CancelButton = close;
            folders.AfterSelect += delegate { if (!rebuildingFolders) RefreshList(null); };
            Disposed += delegate { directoryTip.Dispose(); };
            Load += delegate
            {
                var area = Screen.FromControl(Owner ?? this).WorkingArea;
                Size = new Size(Math.Min(Width, area.Width - 20), Math.Min(Height, area.Height - 20));
                BuildTree(null);
                RefreshList(null);
            };
            Shown += delegate { folders.Focus(); };
        }

        private Control BuildDirectoryPane()
        {
            var frame = new ThemeFrame { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 9, 0) };
            var pane = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty,
                Padding = new Padding(7, 5, 6, 8), BackColor = Ui.Panel };
            var add = Ui.Button("新建", ButtonKind.Secondary, Glyph.Plus);
            add.AccessibleName = "新建目录";
            add.Size = new Size(60, 29);
            add.Click += delegate { Change(() => EditFolder(this, store, null, SelectedParent, Reload)); };
            var heading = PaneHeading(Ui.Label("目录", Ui.Ink), add);
            heading.Dock = DockStyle.Top;
            heading.Height = 41;
            folders.ImageList = CreateIcons(new Size(16, 16), Glyph.Terminal, Glyph.File, Glyph.Folder, Glyph.FolderOpen);
            folders.ItemHeight = Math.Max(27, Font.Height + 10);
            folders.AfterExpand += delegate(object sender, TreeViewEventArgs args) { SetFolderIcon(args.Node, 3); };
            folders.AfterCollapse += delegate(object sender, TreeViewEventArgs args) { SetFolderIcon(args.Node, 2); };
            folders.NodeMouseClick += ShowFolderMenu;
            folders.ItemDrag += delegate(object sender, ItemDragEventArgs args)
            {
                var node = args.Item as TreeNode;
                var folder = node == null ? null : FolderAt(node);
                if (folder != null && args.Button == MouseButtons.Left) Drag(folders, folder);
            };
            BindDrop(folders);
            pane.Controls.Add(folders);
            pane.Controls.Add(heading);
            frame.Controls.Add(pane);
            return frame;
        }

        private Control PaneHeading(Label label, Button action)
        {
            var heading = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var font = new Font(Font, FontStyle.Bold);
            label.Font = font;
            Disposed += delegate { font.Dispose(); };
            label.AutoSize = false;
            label.AutoEllipsis = true;
            label.TextAlign = ContentAlignment.MiddleLeft;
            label.Margin = new Padding(4, 0, 7, 0);
            label.Dock = DockStyle.Fill;
            action.Anchor = AnchorStyles.Right;
            action.Margin = Padding.Empty;
            heading.Controls.Add(label, 0, 0);
            heading.Controls.Add(action, 1, 0);
            return heading;
        }

        private ImageList CreateIcons(Size size, params Glyph[] glyphs)
        {
            var icons = new ImageList { ImageSize = size, ColorDepth = ColorDepth.Depth32Bit };
            var handle = icons.Handle;
            foreach (var glyph in glyphs)
                using (var bitmap = new Bitmap(size.Width, size.Height))
                {
                    using (var graphics = Graphics.FromImage(bitmap))
                    {
                        graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                        Color color = glyph == Glyph.Folder || glyph == Glyph.FolderOpen ? ColorTranslator.FromHtml("#9C6A15") :
                            glyph == Glyph.Lock || glyph == Glyph.File ? Ui.Muted : Ui.Accent;
                        Ui.DrawGlyph(graphics, glyph, color,
                            new RectangleF(1, (size.Height - 14) / 2, 14, 14));
                    }
                    icons.Images.Add(bitmap);
                }
            Disposed += delegate { icons.Dispose(); };
            return icons;
        }

        private static void SetFolderIcon(TreeNode node, int icon)
        {
            if (node.Tag is Guid && (Guid)node.Tag != Guid.Empty) node.ImageIndex = node.SelectedImageIndex = icon;
        }

        private CommandShortcut FolderAt(TreeNode node)
        {
            CommandShortcut folder;
            return node.Tag is Guid && byId.TryGetValue((Guid)node.Tag, out folder) ? folder : null;
        }

        private void BuildTree(Guid? scope)
        {
            var expanded = new HashSet<Guid>(folderNodes.Where(pair => pair.Value.IsExpanded).Select(pair => pair.Key));
            rebuildingFolders = true;
            folders.BeginUpdate();
            try
            {
                folders.Nodes.Clear();
                folderNodes.Clear();
                allNode = new TreeNode("全部命令", 0, 0);
                var root = new TreeNode("未归类", 1, 1) { Tag = Guid.Empty };
                folders.Nodes.AddRange(new[] { allNode, root });
                AddFolderNodes(folders.Nodes, entries.Where(item => item.IsFolder).ToLookup(item => item.ParentId),
                    Guid.Empty, expanded);
                TreeNode selected;
                folders.SelectedNode = !scope.HasValue ? allNode : scope.Value == Guid.Empty ? root :
                    folderNodes.TryGetValue(scope.Value, out selected) ? selected : allNode;
                folders.SelectedNode.EnsureVisible();
            }
            finally { folders.EndUpdate(); rebuildingFolders = false; }
        }

        private void AddFolderNodes(TreeNodeCollection nodes, ILookup<Guid, CommandShortcut> index, Guid parent, HashSet<Guid> expanded)
        {
            foreach (var folder in index[parent])
            {
                var node = new TreeNode(folder.Name, 2, 2) { Tag = folder.Id, ToolTipText = FolderPath(folder.Id) };
                nodes.Add(node);
                folderNodes.Add(folder.Id, node);
                AddFolderNodes(node.Nodes, index, folder.Id, expanded);
                if (expanded.Contains(folder.Id)) node.Expand();
            }
        }

        private void ShowFolderMenu(object sender, TreeNodeMouseClickEventArgs args)
        {
            if (args.Button != MouseButtons.Right) return;
            folders.SelectedNode = args.Node;
            var folder = FolderAt(args.Node);
            var parent = folder == null ? Guid.Empty : folder.Id;
            var menu = Ui.FieldMenu(false);
            MainWindow.MenuItem(menu, "在此添加命令…", () => Change(() => EditCommand(null, parent)));
            MainWindow.MenuItem(menu, folder == null ? "新建目录…" : "新建子目录…",
                () => Change(() => EditFolder(this, store, null, parent, Reload)));
            if (folder != null)
            {
                menu.Items.Add(new ToolStripSeparator());
                MainWindow.MenuItem(menu, "重命名目录…", () => Change(() => EditFolder(this, store, folder, folder.ParentId, Reload)));
                MainWindow.MenuItem(menu, "上移", () => Change(() => MoveSibling(folder, -1)), Sibling(folder, -1) != null);
                MainWindow.MenuItem(menu, "下移", () => Change(() => MoveSibling(folder, 1)), Sibling(folder, 1) != null);
                MainWindow.MenuItem(menu, "移到上一级", () => Change(() => MoveUp(folder)), folder.ParentId != Guid.Empty);
                MainWindow.MenuItem(menu, "导出目录…", () => Export(new HashSet<Guid> { folder.Id }));
                MainWindow.MenuItem(menu, "删除目录…", () => Change(() => DeleteFolder(folder)));
            }
            MainWindow.ShowMenu(menu, folders, args.Location);
        }

        private ThemeButton AddAction(FlowLayoutPanel row, string title, Glyph glyph, Action action)
        {
            var button = Ui.Button(title, ButtonKind.Secondary, glyph);
            button.Size = new Size(78, 29);
            button.Click += delegate { Change(action); };
            row.Controls.Add(button);
            return button;
        }

        private void Change(Action action)
        {
            try { action(); }
            catch (Exception error) { status.ForeColor = Ui.Red; status.Text = error.Message; }
        }

        private void Drag(Control source, CommandShortcut item)
        {
            var data = new DataObject();
            data.SetData(DragFormat, false, item.Id.ToString("N"));
            try { source.DoDragDrop(data, DragDropEffects.Move); }
            finally { ClearDropTarget(); }
        }

        private void BindDrop(Control target)
        {
            target.DragEnter += TrackDrop;
            target.DragOver += TrackDrop;
            target.DragLeave += delegate { ClearDropTarget(); };
            target.DragDrop += delegate(object sender, DragEventArgs args)
            {
                TrackDrop(sender, args);
                if (args.Effect != DragDropEffects.Move) return;
                var id = Guid.Parse((string)args.Data.GetData(DragFormat, false));
                ClearDropTarget();
                Change(delegate
                {
                    store.MoveTo(id, dropParent, dropAnchor, dropAfter);
                    Reload(id);
                });
            };
        }

        private void TrackDrop(object sender, DragEventArgs args)
        {
            ClearDropTarget();
            args.Effect = DragDropEffects.None;
            Guid id;
            CommandShortcut source;
            if (args.Data == null || !args.Data.GetDataPresent(DragFormat, false) ||
                !Guid.TryParse(args.Data.GetData(DragFormat, false) as string, out id) || !byId.TryGetValue(id, out source)) return;
            dropAnchor = null;
            dropAfter = false;
            var screenPoint = new Point(args.X, args.Y);
            TreeNode node = null;
            ListViewItem row = null;
            if (sender == folders)
            {
                var point = folders.PointToClient(screenPoint);
                node = folders.GetNodeAt(point);
                if (node == null || node == allNode) return;
                var folder = FolderAt(node);
                dropParent = folder == null ? Guid.Empty : folder.Id;
                int offset = point.Y - node.Bounds.Top;
                if (folder != null && source.IsFolder && (offset < node.Bounds.Height / 4 || offset >= node.Bounds.Height * 3 / 4))
                {
                    dropAnchor = folder.Id;
                    dropParent = folder.ParentId;
                    dropAfter = offset >= node.Bounds.Height / 2;
                }
                if (point.Y < folders.ItemHeight && node.PrevVisibleNode != null) node.PrevVisibleNode.EnsureVisible();
                else if (point.Y > folders.ClientSize.Height - folders.ItemHeight && node.NextVisibleNode != null)
                    node.NextVisibleNode.EnsureVisible();
            }
            else
            {
                var point = list.PointToClient(screenPoint);
                row = list.GetItemAt(point.X, point.Y);
                if (row == null && !Scope.HasValue) return;
                var command = row == null ? null : (CommandShortcut)row.Tag;
                dropParent = command == null ? SelectedParent : command.ParentId;
                if (command != null)
                {
                    dropAnchor = command.Id;
                    dropAfter = point.Y - row.Bounds.Top >= row.Bounds.Height / 2;
                    if (point.Y < 36 && row.Index > 0) list.EnsureVisible(row.Index - 1);
                    else if (point.Y > list.ClientSize.Height - 24 && row.Index < list.Items.Count - 1) list.EnsureVisible(row.Index + 1);
                }
            }
            if (dropAnchor == id || !CanMove(source, dropParent)) return;
            args.Effect = DragDropEffects.Move;
            if (node != null) { folderDropTarget = node; node.BackColor = Ui.Hover; }
            if (row != null) { dropTarget = row; row.BackColor = Ui.Hover; }
        }

        private bool CanMove(CommandShortcut source, Guid parent)
        {
            int depth = 0;
            while (parent != Guid.Empty)
            {
                if (parent == source.Id) return false;
                parent = byId[parent].ParentId;
                depth++;
            }
            return depth + DirectoryHeight(source) <= CommandShortcutStore.MaxFolderDepth;
        }

        private int DirectoryHeight(CommandShortcut item)
        {
            if (!item.IsFolder) return 0;
            return 1 + entries.Where(child => child.IsFolder && child.ParentId == item.Id)
                .Select(DirectoryHeight).DefaultIfEmpty(0).Max();
        }

        private void ClearDropTarget()
        {
            if (folderDropTarget != null) folderDropTarget.BackColor = Color.Empty;
            if (dropTarget != null) dropTarget.BackColor = dropTarget.Index % 2 == 0 ? Ui.Field : Ui.Shell;
            folderDropTarget = null;
            dropTarget = null;
        }


        private void RefreshList(Guid? selection)
        {
            var ids = new HashSet<Guid>();
            if (selection.HasValue) ids.Add(selection.Value);
            RefreshListKeeping(ids);
        }

        private HashSet<Guid> SelectedIds()
        {
            return new HashSet<Guid>(list.SelectedItems.Cast<ListViewItem>().Select(row => ((CommandShortcut)row.Tag).Id));
        }

        private HashSet<Guid> ActionIds()
        {
            return checkedIds.Count != 0 ? new HashSet<Guid>(checkedIds) : SelectedIds();
        }

        private HashSet<Guid> ExportIds()
        {
            var ids = ActionIds();
            ids.RemoveWhere(id => !byId.ContainsKey(id) || byId[id].ForAuthentication);
            return ids;
        }

        private string commandCount;

        private void UpdateSelectionStatus()
        {
            status.ForeColor = Ui.Muted;
            status.Text = checkedIds.Count == 0 ? commandCount : commandCount + " · 已勾选 " + checkedIds.Count + " 条";
        }

        private void RefreshListKeeping(HashSet<Guid> selection)
        {
            var scope = Scope;
            string query = search.Text.Trim();
            var scoped = scope.HasValue ? entries.Where(item => !item.IsFolder && item.ParentId == scope.Value) :
                CommandsBelow(entries.ToLookup(item => item.ParentId), Guid.Empty);
            int total = 0;
            directoryTitle.Text = scope.HasValue ? FolderPath(scope.Value) : "全部命令";
            directoryTip.SetToolTip(directoryTitle, directoryTitle.Text);
            list.BeginUpdate();
            rebuildingList = true;
            try
            {
                list.Items.Clear();
                foreach (var item in scoped)
                {
                    total++;
                    string path = FolderPath(item.ParentId);
                    if (query.Length != 0 && item.Title.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0 &&
                        item.Command.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0 &&
                        path.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) continue;

                    string summary = item.ForAuthentication ? "密码认证 · 自动提交" : item.Summary;
                    var row = new ListViewItem(new[] { item.Title, summary, path }, item.ForAuthentication ? 1 : 0)
                    {
                        Tag = item,
                        ToolTipText = CommandShortcutBar.EntryTooltip(item, showContent.Checked),
                        BackColor = list.Items.Count % 2 == 0 ? Ui.Field : Ui.Shell
                    };
                    list.Items.Add(row);
                    row.Checked = checkedIds.Contains(item.Id);
                    if (selection.Contains(item.Id)) row.Selected = true;
                }
            }
            finally { list.EndUpdate(); rebuildingList = false; }
            if (list.SelectedItems.Count != 0) list.SelectedItems[0].EnsureVisible();
            FitColumns();
            empty.Text = query.Length == 0 ? "此处暂无快捷命令" : "未找到匹配的快捷命令";
            empty.Visible = list.Items.Count == 0;
            updateActions();
            commandCount = query.Length == 0 ? total + " 条快捷命令" : "显示 " + list.Items.Count + " / " + total + " 条";
            UpdateSelectionStatus();
        }

        private static IEnumerable<CommandShortcut> CommandsBelow(ILookup<Guid, CommandShortcut> byParent, Guid parent)
        {
            foreach (var item in byParent[parent])
            {
                if (!item.IsFolder) yield return item;
                else
                    foreach (var child in CommandsBelow(byParent, item.Id)) yield return child;
            }
        }

        private string FolderPath(Guid id)
        {
            if (id == Guid.Empty) return "未归类";
            var parts = new Stack<string>();
            while (id != Guid.Empty)
            {
                var folder = byId[id];
                parts.Push(folder.Name);
                id = folder.ParentId;
            }
            return String.Join(" / ", parts);
        }

        private void FitColumns()
        {
            int width = Math.Max(0, list.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 2);
            int name = width * 32 / 100;
            int directory = Scope.HasValue ? 0 : width * 25 / 100;
            int[] widths = { name, width - name - directory, directory };
            // Shrink old columns first so switching scope never creates a temporary horizontal scroll.
            for (int index = 0; index < widths.Length; index++)
                if (list.Columns[index].Width > widths[index]) list.Columns[index].Width = widths[index];
            for (int index = 0; index < widths.Length; index++)
                if (list.Columns[index].Width < widths[index]) list.Columns[index].Width = widths[index];
        }

        private CommandShortcut Sibling(CommandShortcut item, int direction)
        {
            if (item == null) return null;
            var siblings = entries.Where(entry => entry.ParentId == item.ParentId && entry.IsFolder == item.IsFolder).ToList();
            int index = siblings.IndexOf(item) + direction;
            return index >= 0 && index < siblings.Count ? siblings[index] : null;
        }

        private void Reload(Guid? selection)
        {
            var scope = Scope;
            entries = store.Load();
            byId = entries.ToDictionary(item => item.Id);
            checkedIds.RemoveWhere(id => !byId.ContainsKey(id));
            CommandShortcut selectedItem;
            if (selection.HasValue && byId.TryGetValue(selection.Value, out selectedItem))
            {
                if (selectedItem.IsFolder) scope = selectedItem.Id;
                else if (scope.HasValue) scope = selectedItem.ParentId;
            }
            BuildTree(scope);
            RefreshList(selection);
            changed();
        }

        private void Edit(CommandShortcut current)
        {
            EditCommand(current, SelectedParent);
        }

        private void EditCommand(CommandShortcut current, Guid parent)
        {
            CommandShortcutEditor.Edit(this, store, current, parent, id =>
            {
                if (IsDisposed || Disposing) return;
                search.Clear();
                Reload(id);
            });
        }

        private void Delete()
        {
            var ids = ActionIds();
            if (ids.Count == 0) return;
            int visible = list.Items.Cast<ListViewItem>().Count(row => ids.Contains(((CommandShortcut)row.Tag).Id));
            string prompt = "删除所选的 " + ids.Count + " 条快捷命令？";
            if (visible < ids.Count) prompt += "\r\n其中 " + (ids.Count - visible) + " 条位于当前视图之外。";
            if (MessageBox.Show(this, prompt, "删除快捷命令", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            store.Update(items => items.RemoveAll(item => !item.IsFolder && ids.Contains(item.Id)));
            Reload(null);
        }

        private void DeleteFolder(CommandShortcut folder)
        {
            if (DeleteFolder(this, store, folder))
                Reload(folder.ParentId == Guid.Empty ? (Guid?)null : folder.ParentId);
        }

        internal static bool DeleteFolder(IWin32Window owner, CommandShortcutStore store, CommandShortcut folder)
        {
            if (MessageBox.Show(owner, "删除目录「" + folder.Name + "」？目录内的命令和子目录将移到上一级。",
                "快捷命令目录", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes) return false;
            store.RemoveFolder(folder.Id);
            return true;
        }

        private void MoveSelection(int direction)
        {
            MoveSibling(Selected, direction);
        }

        private void MoveSibling(CommandShortcut item, int direction)
        {
            var other = Sibling(item, direction);
            if (other == null) return;
            store.Move(item.Id, other.Id, direction > 0);
            Reload(item.Id);
        }

        private void MoveUp(CommandShortcut item)
        {
            var parent = byId[item.ParentId];
            store.MoveTo(item.Id, parent.ParentId, parent.Id, true);
            Reload(item.Id);
        }


        internal static void EditFolder(IWin32Window owner, CommandShortcutStore store, CommandShortcut folder,
            Guid parent, Action<Guid?> changed)
        {
            var name = new TextBox { Text = folder == null ? "" : folder.Name,
                MaxLength = CommandShortcut.NameLimit, AccessibleName = "目录名称" };
            string title = folder == null ? "新建命令目录" : "重命名命令目录";
            var dialog = new FolderDialog(title, "目录名称", new DialogField(name), "保存");
            {
                var id = folder == null ? Guid.NewGuid() : folder.Id;
                dialog.Submit = delegate
                {
                    string text = name.Text.Trim();
                    if (text.Length == 0) { dialog.ShowError("请输入目录名称。"); return false; }
                    try
                    {
                        store.Update(entries =>
                        {
                            if (folder == null)
                                entries.Add(new CommandShortcut { Id = id, ParentId = parent, Name = text, IsFolder = true });
                            else
                            {
                                var current = entries.Find(item => item.Id == id && item.IsFolder);
                                if (current == null) throw new InvalidOperationException("此目录已被删除。");
                                current.Name = text;
                            }
                        });
                        return true;
                    }
                    catch (Exception error) { dialog.ShowError(error.Message); return false; }
                };
                dialog.ShowNonModal(owner, () => changed(id));
            }
        }

        private void Import()
        {
            using (var dialog = new OpenFileDialog { Filter = "快捷命令 JSON (*.json)|*.json", CheckFileExists = true, RestoreDirectory = true })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                int count;
                using (var file = File.OpenRead(dialog.FileName)) count = store.Import(CommandShortcutStore.Read(file));
                Reload(null);
                status.Text = "已导入 " + count + " 条快捷命令";
            }
        }

        private void Export(HashSet<Guid> selection)
        {
            try
            {
                var snapshot = store.Exportable(selection);
                if (snapshot.Length == 0) { status.Text = "没有可导出的快捷命令。"; return; }
                if (ExportFile(this, snapshot, selection == null || selection.Count > 1))
                {
                    status.ForeColor = Ui.Muted;
                    status.Text = "已导出 " + snapshot.Length + " 条快捷命令";
                }
            }
            catch (Exception error) { status.ForeColor = Ui.Red; status.Text = error.Message; }
        }

        internal static bool ExportFile(IWin32Window owner, CommandShortcut[] snapshot, bool batch = false)
        {
            using (var dialog = new SaveFileDialog { Title = "导出快捷命令", Filter = "快捷命令 JSON (*.json)|*.json", DefaultExt = "json",
                FileName = ExportName(snapshot, batch), RestoreDirectory = true })
            {
                if (dialog.ShowDialog(owner) != DialogResult.OK) return false;
                ProfileStore.WriteAtomically(dialog.FileName, file => CommandShortcutStore.Write(file, snapshot));
                return true;
            }
        }

        private static string ExportName(CommandShortcut[] snapshot, bool batch)
        {
            string timestamp = Program.ExportTimestamp();
            if (batch || snapshot.Length != 1 || snapshot[0].IsFolder) return "SuperTerm快捷命令_" + timestamp + ".json";

            char[] invalid = Path.GetInvalidFileNameChars();
            string title = new string(snapshot[0].Name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim(' ', '.');
            if (title.Length == 0) title = "未命名";
            if (Regex.IsMatch(title, @"\A(?:CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])\.", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                title = "_" + title;
            return title + "-快捷命令_" + timestamp + ".json";
        }
    }
}
