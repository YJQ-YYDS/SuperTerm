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

        public CommandShortcutEditor(CommandShortcut current) : base(false)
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

        public static Guid? Edit(IWin32Window owner, CommandShortcutStore store, CommandShortcut current)
        {
            using (var dialog = new CommandShortcutEditor(current))
            {
                if (dialog.ShowDialog(owner) != DialogResult.OK) return null;
                var entry = dialog.Shortcut;
                store.Update(entries =>
                {
                    if (current == null) entries.Add(entry);
                    else
                    {
                        int index = entries.FindIndex(item => item.Id == current.Id);
                        if (index < 0) throw new InvalidOperationException("这条快捷命令已被删除。");
                        entries[index] = entry;
                    }
                });
                return entry.Id;
            }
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
        private bool dropAfter;
        private readonly CommandShortcutStore store;
        private readonly Action changed;
        private CommandShortcut[] entries;
        private readonly Action updateActions;
        private readonly TextBox search = new TextBox { AccessibleName = "搜索快捷命令" };
        private readonly Label status = Ui.Label("", Ui.Muted);
        private readonly ListView list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
            MultiSelect = true, HideSelection = false, HeaderStyle = ColumnHeaderStyle.Nonclickable,
            BorderStyle = BorderStyle.None, ShowItemToolTips = true, AccessibleName = "快捷命令列表", AllowDrop = true };

        private CommandShortcut Selected { get { return list.SelectedItems.Count == 1 ? (CommandShortcut)list.SelectedItems[0].Tag : null; } }

        public CommandShortcutWindow(CommandShortcutStore store, Action changed) : base(false)
        {
            this.store = store;
            this.changed = changed;
            entries = store.Load();
            Text = "快捷命令管理";
            ClientSize = new Size(754, 480);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5,
                Padding = new Padding(18, 0, 18, 12) };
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
            searchRow.Controls.Add(new DialogField(search) { Dock = DockStyle.Fill }, 1, 0);
            search.TextChanged += delegate { RefreshListKeeping(SelectedIds()); };
            layout.Controls.Add(searchRow, 0, 1);

            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = Padding.Empty, Padding = new Padding(0, 4, 0, 3) };
            AddAction(actions, "添加", Glyph.Plus, () => Edit(null));
            var edit = AddAction(actions, "编辑", Glyph.None, () => Edit(Selected));
            var delete = AddAction(actions, "删除", Glyph.None, Delete);
            var up = AddAction(actions, "上移", Glyph.ChevronUp, () => MoveSelection(-1));
            var down = AddAction(actions, "下移", Glyph.Chevron, () => MoveSelection(1));
            AddAction(actions, "导入", Glyph.Import, Import);
            var export = Ui.Button("导出", ButtonKind.Secondary, Glyph.Export);
            export.Size = new Size(78, 29);
            var exportMenu = Ui.FieldMenu(false);
            exportMenu.Name = "CommandShortcutExportMenu";
            var exportSelected = exportMenu.Items.Add("导出所选…", null, delegate { Export(SelectedIds()); });
            var exportAll = exportMenu.Items.Add("导出全部…", null, delegate { Export(null); });
            export.Click += delegate
            {
                int count = list.SelectedItems.Cast<ListViewItem>().Count(row => !((CommandShortcut)row.Tag).ForAuthentication);
                exportSelected.Text = count == 0 ? "导出所选…" : "导出所选（" + count + " 条）…";
                exportSelected.Enabled = count != 0;
                exportAll.Enabled = entries.Any(entry => !entry.ForAuthentication);
                exportMenu.Show(export, new Point(0, export.Height));
            };
            Disposed += delegate { exportMenu.Dispose(); };
            actions.Controls.Add(export);
            layout.Controls.Add(actions, 0, 2);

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

            list.Columns.Add("名称", 220);
            list.Columns.Add("命令", 440);
            list.KeyDown += delegate(object sender, KeyEventArgs args)
            {
                if (args.KeyData != (Keys.Control | Keys.A)) return;
                foreach (ListViewItem row in list.Items) row.Selected = true;
                args.SuppressKeyPress = true;
            };
            var listFrame = new ThemeFrame { Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 0) };
            listFrame.Controls.Add(list);
            list.ItemActivate += delegate { edit.PerformClick(); };
            list.ItemDrag += delegate(object sender, ItemDragEventArgs e)
            {
                var row = e.Item as ListViewItem;
                if (row == null || e.Button != MouseButtons.Left || list.SelectedItems.Count > 1) return;
                var data = new DataObject();
                data.SetData(DragFormat, false, ((CommandShortcut)row.Tag).Id.ToString("N"));
                list.DoDragDrop(data, DragDropEffects.Move);
                ClearDropTarget();
            };
            list.DragEnter += TrackDrop;
            list.DragOver += TrackDrop;
            list.DragLeave += delegate { ClearDropTarget(); };
            list.DragDrop += delegate(object sender, DragEventArgs e)
            {
                TrackDrop(sender, e);
                if (e.Effect != DragDropEffects.Move || dropTarget == null) return;
                var id = Guid.Parse((string)e.Data.GetData(DragFormat, false));
                var anchor = ((CommandShortcut)dropTarget.Tag).Id;
                ClearDropTarget();
                try { store.Move(id, anchor, dropAfter); Reload(id); }
                catch (Exception error) { status.ForeColor = Ui.Red; status.Text = error.Message; }
            };
            updateActions = delegate
            {
                int index = list.SelectedIndices.Count == 1 ? list.SelectedIndices[0] : -1;
                edit.Enabled = delete.Enabled = index >= 0;
                up.Enabled = index > 0;
                down.Enabled = index >= 0 && index < list.Items.Count - 1;
                export.Enabled = entries.Any(entry => !entry.ForAuthentication);
            };
            list.SelectedIndexChanged += delegate { updateActions(); };
            layout.Controls.Add(listFrame, 0, 3);

            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 7, 0, 0) };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
            status.AutoSize = false;
            status.AutoEllipsis = true;
            status.Dock = DockStyle.Fill;
            footer.Controls.Add(status, 0, 0);
            var close = Ui.Button("完成", ButtonKind.Primary);
            close.Dock = DockStyle.Fill;
            close.DialogResult = DialogResult.OK;
            footer.Controls.Add(close, 1, 0);
            layout.Controls.Add(footer, 0, 4);
            Controls.Add(layout);
            CancelButton = close;
            Load += delegate
            {
                var area = Screen.FromControl(Owner ?? this).WorkingArea;
                Size = new Size(Math.Min(Width, area.Width - 20), Math.Min(Height, area.Height - 20));
                RefreshList(null);
            };
            Shown += delegate { search.Focus(); };
        }

        private ThemeButton AddAction(FlowLayoutPanel row, string title, Glyph glyph, Action action)
        {
            var button = Ui.Button(title, ButtonKind.Secondary, glyph);
            button.Size = new Size(78, 29);
            button.Click += delegate
            {
                try { action(); }
                catch (Exception error) { status.ForeColor = Ui.Red; status.Text = error.Message; }
            };
            row.Controls.Add(button);
            return button;
        }

        private void TrackDrop(object sender, DragEventArgs e)
        {
            ClearDropTarget();
            Guid id;
            if (e.Data == null || !e.Data.GetDataPresent(DragFormat, false) ||
                !Guid.TryParse(e.Data.GetData(DragFormat, false) as string, out id) || !entries.Any(item => item.Id == id))
            { e.Effect = DragDropEffects.None; return; }
            var point = list.PointToClient(new Point(e.X, e.Y));
            var row = list.GetItemAt(Math.Max(2, Math.Min(point.X, list.ClientSize.Width - 3)), point.Y);
            if (row == null || ((CommandShortcut)row.Tag).Id == id) { e.Effect = DragDropEffects.None; return; }
            dropTarget = row;
            dropAfter = point.Y >= row.Bounds.Top + row.Bounds.Height / 2;
            row.BackColor = Ui.Hover;
            e.Effect = DragDropEffects.Move;
            if (point.Y < 36 && row.Index > 0) list.EnsureVisible(row.Index - 1);
            else if (point.Y > list.ClientSize.Height - 24 && row.Index < list.Items.Count - 1) list.EnsureVisible(row.Index + 1);
        }

        private void ClearDropTarget()
        {
            if (dropTarget != null) dropTarget.BackColor = dropTarget.Index % 2 == 0 ? list.BackColor : Ui.Shell;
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

        private void RefreshListKeeping(HashSet<Guid> selection)
        {
            string query = search.Text.Trim();
            var filtered = entries.Where(entry => entry.Title.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                entry.Command.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                foreach (var entry in filtered)
                {
                    var row = new ListViewItem(new[] { entry.Title, entry.ForAuthentication ? "密码认证 · 自动提交" : entry.Summary })
                        { Tag = entry, ToolTipText = entry.Title };
                    if (list.Items.Count % 2 != 0) row.BackColor = Ui.Shell;
                    list.Items.Add(row);
                    if (selection.Contains(entry.Id)) { row.Selected = true; row.EnsureVisible(); }
                }
            }
            finally { list.EndUpdate(); }
            updateActions();
            status.ForeColor = Ui.Muted;
            status.Text = query.Length == 0 ? entries.Length + " 条快捷命令" : "显示 " + list.Items.Count + " / " + entries.Length + " 条";
        }

        private void Reload(Guid? selection)
        {
            entries = store.Load();
            RefreshList(selection);
            changed();
        }

        private void Edit(CommandShortcut current)
        {
            var id = CommandShortcutEditor.Edit(this, store, current);
            if (id.HasValue)
            {
                search.Clear();
                Reload(id);
            }
        }

        private void Delete()
        {
            var entry = Selected;
            if (entry != null && CommandShortcutEditor.Delete(this, store, entry)) Reload(null);
        }

        private void MoveSelection(int direction)
        {
            if (Selected == null) return;
            var id = Selected.Id;
            int target = list.SelectedIndices[0] + direction;
            if (target < 0 || target >= list.Items.Count) return;
            var other = (CommandShortcut)list.Items[target].Tag;
            store.Move(id, other.Id, direction > 0);
            Reload(id);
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
            string date = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (batch || snapshot.Length != 1) return "SuperTerm快捷命令_" + date + ".json";

            char[] invalid = Path.GetInvalidFileNameChars();
            string title = new string(snapshot[0].Name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim(' ', '.');
            if (title.Length == 0) title = "未命名";
            if (Regex.IsMatch(title, @"\A(?:CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])\.", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                title = "_" + title;
            return title + "-快捷命令_" + date + ".json";
        }
    }
}
