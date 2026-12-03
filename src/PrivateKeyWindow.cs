using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed class PrivateKeyPicker : TableLayoutPanel
    {
        private sealed class Choice
        {
            public readonly string Text, Reference;
            public Choice(string text, string reference) { Text = text; Reference = reference; }
            public override string ToString() { return Text; }
        }

        private readonly ThemeCombo choices = Ui.Choice();
        private Choice temporary;
        public event EventHandler KeyChanged;
        public string Value { get { return ((Choice)choices.SelectedItem).Reference; } }

        public PrivateKeyPicker(string initial, bool roomy = false)
        {
            ColumnCount = 2;
            RowCount = 1;
            Height = roomy ? 42 : 34;
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, roomy ? 100 : 78));
            RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            choices.AccessibleName = "私钥文件";
            choices.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            if (roomy) choices.Margin = new Padding(0, 0, 8, 0);
            var browse = Ui.Button("浏览…", ButtonKind.Secondary);
            browse.AccessibleName = "选择新私钥文件";
            browse.Dock = DockStyle.Fill;
            if (roomy) browse.Margin = new Padding(0, 4, 0, 4);
            Controls.Add(choices, 0, 0);
            Controls.Add(browse, 1, 0);

            var keys = PrivateKeyStore.List();
            choices.Items.Add(new Choice("选择已导入的私钥", ""));
            choices.Items.AddRange(keys.Select(entry => new Choice(entry.ToString(), entry.Reference)).ToArray());
            var selected = choices.Items.Cast<Choice>().FirstOrDefault(item => item.Reference == initial);
            if (String.IsNullOrEmpty(initial)) choices.SelectedIndex = keys.Length == 1 ? 1 : 0;
            else if (selected != null) choices.SelectedItem = selected;
            else SetTemporary(initial, PrivateKeyStore.IsManaged(initial) ? "已导入的私钥不可用" : ExternalName(initial));
            choices.SelectedIndexChanged += delegate { if (choices.SelectedItem != null && KeyChanged != null) KeyChanged(this, EventArgs.Empty); };
            browse.Click += delegate
            {
                using (var dialog = KeyFileDialog("选择 SSH 私钥"))
                    if (dialog.ShowDialog(FindForm()) == DialogResult.OK) SetTemporary(dialog.FileName, Path.GetFileName(dialog.FileName));
            };
        }

        private static string ExternalName(string path)
        {
            try { return Path.GetFileName(path); }
            catch (ArgumentException) { return "外部私钥文件"; }
        }

        private void SetTemporary(string reference, string name)
        {
            if (temporary != null) choices.Items.Remove(temporary);
            temporary = new Choice(name, reference);
            choices.Items.Add(temporary);
            choices.SelectedItem = temporary;
        }

        public static OpenFileDialog KeyFileDialog(string title)
        {
            return new OpenFileDialog { Title = title, CheckFileExists = true, RestoreDirectory = true };
        }
    }

    internal sealed class PrivateKeyWindow : ThemeWindow
    {
        private readonly TextBox search = new TextBox { AccessibleName = "搜索 SSH 密钥" };
        private readonly ListBox keys = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false,
            HorizontalScrollbar = true, AccessibleName = "已导入的 SSH 私钥" };
        private readonly Label status = Ui.Label("", Ui.Muted);
        private readonly ThemeButton remove = Ui.Button("移除", ButtonKind.Secondary);
        private readonly ThemeButton note = Ui.Button("编辑备注…", ButtonKind.Secondary);

        public PrivateKeyWindow() : base(false)
        {
            Text = "SSH 密钥管理";
            ClientSize = new Size(530, 374);
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(15, 0, 15, 10) };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 41));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));
            layout.Controls.Add(Caption(Text, false), 0, 0);
            var searchRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 52));
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            SettingsWindow.AddRow(searchRow, 0, "搜索", new DialogField(search));
            layout.Controls.Add(searchRow, 0, 1);
            layout.Controls.Add(keys, 0, 2);
            status.AutoSize = false;
            status.Dock = DockStyle.Fill;
            status.AutoEllipsis = true;
            layout.Controls.Add(status, 0, 3);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
            var close = Ui.Button("完成", ButtonKind.Secondary);
            var add = Ui.Button("导入私钥…", ButtonKind.Primary, Glyph.Import);
            close.Size = remove.Size = new Size(70, 30);
            add.Size = new Size(124, 30);
            note.Size = new Size(100, 30);
            close.DialogResult = DialogResult.OK;
            actions.Controls.AddRange(new Control[] { close, remove, note, add });
            layout.Controls.Add(actions, 0, 4);
            Controls.Add(layout);
            CancelButton = close;
            keys.SelectedIndexChanged += delegate { note.Enabled = remove.Enabled = keys.SelectedItem != null; };
            search.TextChanged += delegate
            {
                var selected = keys.SelectedItem as PrivateKeyStore.Entry;
                try { RefreshKeys(selected == null ? null : selected.Reference); }
                catch (Exception error) { status.Text = error.Message; status.ForeColor = Ui.Red; }
            };
            note.Click += delegate { EditNote(); };
            add.Click += delegate
            {
                using (var dialog = PrivateKeyPicker.KeyFileDialog("导入 SSH 私钥"))
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    try { var entry = PrivateKeyStore.Import(dialog.FileName); search.Clear(); RefreshKeys(entry.Reference); }
                    catch (Exception error) { status.Text = error.Message; status.ForeColor = Ui.Red; }
                }
            };
            remove.Click += delegate
            {
                var key = keys.SelectedItem as PrivateKeyStore.Entry;
                if (key == null || MessageBox.Show(this, "移除「" + key.Name + "」？引用它的会话下次连接时需要重新选择私钥。",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                try { PrivateKeyStore.Remove(key.Reference); RefreshKeys(null); }
                catch (Exception error) { status.Text = error.Message; status.ForeColor = Ui.Red; }
            };
            RefreshKeys(null);
        }

        private void EditNote()
        {
            var key = keys.SelectedItem as PrivateKeyStore.Entry;
            if (key == null) return;
            using (var input = new TextBox { Text = key.Note, MaxLength = PrivateKeyStore.MaxNoteLength, AccessibleName = "密钥备注" })
            using (var dialog = new FolderDialog("编辑密钥备注", key.Name, new DialogField(input), "保存"))
            {
                dialog.Submit = delegate
                {
                    try { PrivateKeyStore.SetNote(key.Reference, input.Text); return true; }
                    catch (Exception failure) { dialog.ShowError(failure.Message); return false; }
                };
                if (dialog.ShowDialog(this) == DialogResult.OK) RefreshKeys(key.Reference);
            }
        }

        private void RefreshKeys(string selected)
        {
            var entries = PrivateKeyStore.List();
            string query = search.Text.Trim();
            var visible = entries.Where(entry => entry.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                entry.Note.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0).ToArray();
            keys.Items.Clear();
            keys.Items.AddRange(visible);
            keys.SelectedItem = visible.FirstOrDefault(entry => entry.Reference == selected);
            note.Enabled = remove.Enabled = keys.SelectedItem != null;
            status.ForeColor = Ui.Muted;
            status.Text = entries.Length == 0 ? "还没有导入私钥" : query.Length == 0 ? entries.Length + " 个私钥" :
                "显示 " + visible.Length + " / " + entries.Length + " 个私钥";
        }
    }
}
