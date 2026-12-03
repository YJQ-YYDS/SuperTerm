using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed class CommandShortcutEditor : ThemeWindow
    {
        public CommandShortcut Shortcut { get; private set; }

        public CommandShortcutEditor(CommandShortcut current) : base(false)
        {
            Text = current == null ? "添加快捷命令" : "编辑快捷命令";
            ClientSize = new Size(625, 310);
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 7,
                Padding = new Padding(16, 0, 16, 12) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 126));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int height in new[] { 48, 47, 47, 34, 34, 41 }) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var caption = Caption(Text, false);
            layout.Controls.Add(caption, 0, 0);
            layout.SetColumnSpan(caption, 2);
            var name = new TextBox { Text = current == null ? "" : current.Name, MaxLength = CommandShortcut.NameLimit, AccessibleName = "名称（可留空）" };
            var command = new TextBox { Text = current == null ? "" : current.Command, MaxLength = CommandShortcut.CommandLimit, AccessibleName = "命令内容" };
            SettingsWindow.AddRow(layout, 1, "名称（可留空）", new DialogField(name));
            var contentLabel = Ui.Label("命令", Ui.Muted);
            contentLabel.Anchor = AnchorStyles.Left;
            layout.Controls.Add(contentLabel, 0, 2);
            layout.Controls.Add(new DialogField(command), 1, 2);
            var autoExecute = new ThemeCheck { Text = "点击后自动执行（免回车）",
                Checked = current != null && current.AutoExecute, Height = 30, Anchor = AnchorStyles.Left | AnchorStyles.Right };
            layout.Controls.Add(autoExecute, 1, 3);
            var authentication = new ThemeCheck { Text = "用于密码认证", Checked = current != null && current.ForAuthentication,
                Height = 30, Anchor = AnchorStyles.Left | AnchorStyles.Right };
            layout.Controls.Add(authentication, 1, 4);
            var hint = Ui.Label("", Ui.Muted);
            hint.Dock = DockStyle.Fill;
            hint.AutoSize = false;
            layout.Controls.Add(hint, 1, 5);
            Action describe = delegate
            {
                bool passwordMode = authentication.Checked;
                contentLabel.Text = command.AccessibleName = passwordMode ? "密码" : "命令内容";
                command.UseSystemPasswordChar = passwordMode;
                autoExecute.Enabled = !passwordMode;
                hint.Text = passwordMode ? "识别到密码提示时自动填入并提交。密码仅保存在当前 Windows 账户。" :
                    autoExecute.Checked ? "点击快捷命令后发送命令并按回车。" : "点击快捷命令后填入终端，按回车执行。";
                if (passwordMode && current != null && current.ForAuthentication && command.TextLength == 0)
                    hint.Text = "密码留空可保留原密码。点击快捷项可在终端密码提示处自动提交。";
                hint.ForeColor = Ui.Muted;
            };
            autoExecute.CheckedChanged += delegate { describe(); };
            authentication.CheckedChanged += delegate
            {
                if (!authentication.Checked)
                {
                    command.Clear();
                    autoExecute.Checked = false;
                }
                describe();
            };
            command.TextChanged += delegate { describe(); };
            describe();
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
            var save = Ui.Button("保存", ButtonKind.Primary);
            var cancel = Ui.Button("取消", ButtonKind.Secondary);
            save.Size = cancel.Size = new Size(86, 32);
            save.Click += delegate
            {
                bool passwordMode = authentication.Checked;
                var value = new CommandShortcut { Id = current == null ? Guid.NewGuid() : current.Id,
                    Name = name.Text.Trim(), Command = passwordMode ? "" : command.Text, AutoExecute = !passwordMode && autoExecute.Checked };
                if (passwordMode)
                {
                    if (command.TextLength == 0 && current != null) value.ProtectedPassword = current.ProtectedPassword;
                    else if (command.TextLength != 0 && CommandShortcut.IsSingleLine(command.Text))
                    {
                        try { value.SavePassword(command.Text); }
                        catch (CryptographicException) { hint.Text = "当前 Windows 账户无法加密密码。"; hint.ForeColor = Ui.Red; return; }
                    }
                }
                if (!value.IsValid())
                {
                    hint.Text = passwordMode ? "请输入一行密码。" : "请输入一行命令。";
                    hint.ForeColor = Ui.Red;
                    command.Focus();
                    return;
                }
                Shortcut = value;
                DialogResult = DialogResult.OK;
            };
            cancel.DialogResult = DialogResult.Cancel;
            buttons.Controls.AddRange(new Control[] { save, cancel });
            layout.Controls.Add(buttons, 1, 6);
            Controls.Add(layout);
            AcceptButton = save;
            CancelButton = cancel;
            Shown += delegate { if (current == null) name.Focus(); else command.Focus(); };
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
            MultiSelect = false, HideSelection = false, HeaderStyle = ColumnHeaderStyle.Nonclickable,
            BorderStyle = BorderStyle.None, ShowItemToolTips = true, AccessibleName = "快捷命令列表", AllowDrop = true };

        private CommandShortcut Selected { get { return list.SelectedItems.Count == 0 ? null : (CommandShortcut)list.SelectedItems[0].Tag; } }

        public CommandShortcutWindow(CommandShortcutStore store, Action changed) : base(false)
        {
            this.store = store;
            this.changed = changed;
            entries = store.Load();
            Text = "快捷命令管理";
            ClientSize = new Size(728, 480);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5,
                Padding = new Padding(18, 0, 18, 12) };
            foreach (int height in new[] { 49, 42, 42 }) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 47));
            layout.Controls.Add(Caption(Text, false), 0, 0);
            var searchRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 53));
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            searchRow.Controls.Add(Ui.Label("搜索", Ui.Muted), 0, 0);
            searchRow.Controls[0].Anchor = AnchorStyles.Left;
            searchRow.Controls.Add(new DialogField(search) { Dock = DockStyle.Fill }, 1, 0);
            search.TextChanged += delegate { RefreshList(Selected == null ? (Guid?)null : Selected.Id); };
            layout.Controls.Add(searchRow, 0, 1);

            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty, Padding = new Padding(0, 4, 0, 0) };
            AddAction(actions, "添加", Glyph.Plus, () => Edit(null));
            var edit = AddAction(actions, "编辑", Glyph.None, () => Edit(Selected));
            var delete = AddAction(actions, "删除", Glyph.None, Delete);
            var up = AddAction(actions, "上移", Glyph.ChevronUp, () => MoveSelection(-1));
            var down = AddAction(actions, "下移", Glyph.Chevron, () => MoveSelection(1));
            AddAction(actions, "导入", Glyph.Import, Import);
            var export = AddAction(actions, "导出", Glyph.Export, Export);
            layout.Controls.Add(actions, 0, 2);

            list.Columns.Add("名称", 220);
            list.Columns.Add("命令", 440);
            var listFrame = new ThemeFrame { Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 0) };
            listFrame.Controls.Add(list);
            list.ItemActivate += delegate { edit.PerformClick(); };
            list.ItemDrag += delegate(object sender, ItemDragEventArgs e)
            {
                var row = e.Item as ListViewItem;
                if (row == null || e.Button != MouseButtons.Left) return;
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
                int index = list.SelectedIndices.Count == 0 ? -1 : list.SelectedIndices[0];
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
            Load += delegate { RefreshList(null); };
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
            string query = search.Text.Trim();
            var filtered = entries.Where(entry => entry.Title.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                entry.Command.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                foreach (var entry in filtered)
                {
                    var row = new ListViewItem(new[] { entry.Title, entry.ForAuthentication ? "密码认证 · 自动提交" : entry.Command })
                        { Tag = entry, ToolTipText = entry.Title };
                    if (list.Items.Count % 2 != 0) row.BackColor = Ui.Shell;
                    list.Items.Add(row);
                    if (entry.Id == selection) { row.Selected = true; row.EnsureVisible(); }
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

        private void Export()
        {
            using (var dialog = new SaveFileDialog { Filter = "快捷命令 JSON (*.json)|*.json", DefaultExt = "json",
                FileName = "SuperTerm-快捷命令.json", RestoreDirectory = true })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                var snapshot = store.Exportable();
                ProfileStore.WriteAtomically(dialog.FileName, file => CommandShortcutStore.Write(file, snapshot));
                status.Text = "已导出 " + snapshot.Length + " 条快捷命令";
            }
        }
    }
}
