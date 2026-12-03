using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed class SessionExportWindow : ThemeWindow
    {
        private enum CheckState { Empty, Checked, Partial }

        private sealed class Entry
        {
            public readonly List<Entry> Children = new List<Entry>();
            public string Path, Text, SearchText;
            public int Icon;
            public SessionProfile Profile;
            public CheckState State;
            public bool Expanded;
        }

        private readonly Entry root = new Entry { Path = "" };
        private readonly TreeView tree = new TreeView { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None,
            HideSelection = false, ShowNodeToolTips = true, ShowLines = true, LineColor = Ui.Line, ItemHeight = 27, Indent = 22,
            AccessibleName = "勾选要导出的会话和目录" };
        private readonly TextBox search = new TextBox { AccessibleName = "搜索导出范围" };
        private readonly Label empty = Ui.Label("没有匹配的会话或目录", Ui.Muted);
        private readonly Label summary = Ui.Label("", Ui.Ink);
        private readonly ThemeButton export = Ui.Button("选择保存位置…", ButtonKind.Primary, Glyph.Export);
        private readonly ThemeCheck passwords = new ThemeCheck { Text = "包含已保存密码", AutoSize = true };
        private readonly ThemeCheck keys = new ThemeCheck { Text = "包含 SSH 私钥及口令", AutoSize = true };
        private readonly ThemeCheck encrypt = new ThemeCheck { Text = "使用口令加密 ZIP", AutoSize = true };
        private readonly ComboBox format = Ui.Choice("SuperTerm 会话包 (.zip)", "Xshell (.xts)", "MobaXterm (.mxtsessions)", "SecureCRT (.xml)");
        private readonly ImageList checks = new ImageList { ColorDepth = ColorDepth.Depth32Bit };
        private Entry initialEntry;
        private bool filtering;
        private readonly bool manualFolderOrder;
        private readonly bool manualSessionOrder;
        private readonly Label credentialNote = Ui.Label("", Ui.Muted);

        public SessionCatalog Selection { get; private set; }
        public SessionExportFormat Format { get { return (SessionExportFormat)format.SelectedIndex; } }
        public bool IncludePasswords { get { return Format == SessionExportFormat.SuperTerm && passwords.Checked; } }
        public bool IncludeKeys { get { return Format == SessionExportFormat.SuperTerm && keys.Checked; } }
        public bool Encrypt { get { return Format == SessionExportFormat.SuperTerm && encrypt.Checked; } }

        public SessionExportWindow(SessionCatalog catalog, Guid? selectedSession, string selectedFolder, ImageList icons,
            Func<SessionProfile, string> describe) : base(true)
        {
            manualFolderOrder = catalog.ManualFolderOrder;
            manualSessionOrder = catalog.ManualSessionOrder;
            Text = "导出会话";
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            ClientSize = new Size(738, 594);
            MinimumSize = new Size(630, 430);

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7,
                Padding = new Padding(19, 0, 19, 11) };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 27));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 49));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 41));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 68));
            var caption = Caption(Text, false);
            caption.Padding = new Padding(1, 0, 0, 0);
            layout.Controls.Add(caption, 0, 0);
            var help = Ui.Label("勾选目录会同时选中其子项。可取消勾选个别会话，搜索时保留已选内容。", Ui.Muted);
            help.Dock = DockStyle.Fill;
            layout.Controls.Add(help, 0, 1);

            var filters = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Margin = Padding.Empty };
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 42));
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 82));
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 92));
            var searchLabel = Ui.Label("搜索", Ui.Muted);
            searchLabel.Dock = DockStyle.Fill;
            filters.Controls.Add(searchLabel, 0, 0);
            var field = new DialogField(search) { Margin = new Padding(0, 0, 9, 0) };
            filters.Controls.Add(field, 1, 0);
            var selectAll = Ui.Button("全选", ButtonKind.Secondary);
            var clear = Ui.Button("清空勾选", ButtonKind.Secondary);
            selectAll.Anchor = clear.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            selectAll.Height = clear.Height = 32;
            selectAll.Click += delegate { Choose(root, true); };
            clear.Click += delegate { Choose(root, false); };
            filters.Controls.Add(selectAll, 2, 0);
            filters.Controls.Add(clear, 3, 0);
            layout.Controls.Add(filters, 0, 2);

            var panel = new ThemeFrame { Dock = DockStyle.Fill, Margin = new Padding(0, 2, 0, 0), Padding = new Padding(5, 4, 5, 4) };
            tree.ImageList = icons;
            CreateCheckImages();
            tree.StateImageList = checks;
            empty.AutoSize = false;
            empty.Dock = DockStyle.Fill;
            empty.TextAlign = ContentAlignment.MiddleCenter;
            empty.BackColor = Ui.Field;
            panel.Controls.Add(tree);
            panel.Controls.Add(empty);
            layout.Controls.Add(panel, 0, 3);

            var formatRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            formatRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80));
            formatRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var formatLabel = Ui.Label("文件格式", Ui.Muted);
            formatLabel.Dock = DockStyle.Fill;
            format.AccessibleName = "导出文件格式";
            format.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            format.SelectedIndex = 0;
            formatRow.Controls.Add(formatLabel, 0, 0);
            formatRow.Controls.Add(format, 1, 0);
            layout.Controls.Add(formatRow, 0, 4);

            var options = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(1, 7, 0, 0) };
            foreach (var option in new[] { passwords, keys, encrypt })
            {
                option.Margin = new Padding(0, 1, 22, 0);
                options.Controls.Add(option);
            }
            EventHandler protectCredentials = delegate
            {
                bool include = passwords.Checked || keys.Checked;
                bool native = Format == SessionExportFormat.SuperTerm;
                passwords.Enabled = keys.Enabled = native;
                if (native && include) encrypt.Checked = true;
                encrypt.Enabled = native && !include;
            };
            passwords.CheckedChanged += protectCredentials;
            keys.CheckedChanged += protectCredentials;
            layout.Controls.Add(options, 0, 5);

            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = new Padding(0, 8, 0, 0) };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            footer.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            summary.AccessibleName = "导出内容统计";
            summary.Dock = DockStyle.Fill;
            footer.Controls.Add(summary, 0, 0);
            credentialNote.Dock = DockStyle.Fill;
            credentialNote.AutoEllipsis = true;
            footer.Controls.Add(credentialNote, 0, 1);
            var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, Margin = Padding.Empty };
            var cancel = Ui.Button("取消", ButtonKind.Secondary);
            cancel.DialogResult = DialogResult.Cancel;
            cancel.Size = new Size(72, 34);
            export.Size = new Size(142, 34);
            export.Click += delegate { if (export.Enabled) DialogResult = DialogResult.OK; };
            actions.Controls.Add(cancel);
            actions.Controls.Add(export);
            footer.Controls.Add(actions, 1, 0);
            footer.SetRowSpan(actions, 2);
            layout.Controls.Add(footer, 0, 6);
            Controls.Add(layout);
            AcceptButton = export;
            CancelButton = cancel;

            BuildEntries(catalog, selectedSession, selectedFolder, describe);
            Choose(initialEntry ?? root, true);
            format.SelectedIndexChanged += delegate { protectCredentials(this, EventArgs.Empty); UpdateSummary(); };
            RefreshTree();
            search.TextChanged += delegate { RefreshTree(); };
            tree.AfterExpand += delegate(object sender, TreeViewEventArgs e) { if (!filtering) ((Entry)e.Node.Tag).Expanded = true; };
            tree.AfterCollapse += delegate(object sender, TreeViewEventArgs e) { if (!filtering) ((Entry)e.Node.Tag).Expanded = false; };
            tree.NodeMouseClick += delegate(object sender, TreeNodeMouseClickEventArgs e)
            {
                if (e.Button != MouseButtons.Left || tree.HitTest(e.Location).Location != TreeViewHitTestLocations.StateImage) return;
                tree.SelectedNode = e.Node;
                Toggle(e.Node);
            };
            tree.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyData == Keys.Space && tree.SelectedNode != null) Toggle(tree.SelectedNode);
                else if (e.KeyData == (Keys.Control | Keys.A)) Choose(root, true);
                else return;
                e.SuppressKeyPress = true;
            };
            Load += delegate
            {
                Rectangle area = Screen.FromControl(Owner ?? this).WorkingArea;
                Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
            };
            Shown += delegate { search.Focus(); };
            Disposed += delegate { checks.Dispose(); };
        }

        private void BuildEntries(SessionCatalog catalog, Guid? selectedSession, string selectedFolder, Func<SessionProfile, string> describe)
        {
            var folders = new Dictionary<string, Entry>(SessionCatalog.FolderComparer) { { "", root } };
            foreach (string path in catalog.FoldersInTreeOrder())
            {
                var entry = new Entry { Path = path, Text = SessionCatalog.Leaf(path), SearchText = path, Icon = 0 };
                folders[SessionCatalog.Parent(path)].Children.Add(entry);
                folders.Add(path, entry);
            }
            if (!selectedSession.HasValue && selectedFolder != null) folders.TryGetValue(selectedFolder, out initialEntry);
            foreach (var profile in catalog.SessionsInTreeOrder())
            {
                string connection = describe(profile);
                var entry = new Entry { Profile = profile, Text = profile.Name + "   ·   " + connection,
                    SearchText = profile.Name + " " + connection, Icon = profile.IsSerial ? 2 : 3 + (int)profile.Protocol };
                folders[profile.Folder ?? ""].Children.Add(entry);
                if (profile.Id == selectedSession) initialEntry = entry;
            }
            if (initialEntry != null && initialEntry != root)
            {
                string path = initialEntry.Profile == null ? initialEntry.Path : initialEntry.Profile.Folder;
                for (; !String.IsNullOrEmpty(path); path = SessionCatalog.Parent(path)) folders[path].Expanded = true;
            }
        }

        private void CreateCheckImages()
        {
            int size = Math.Max(16, Font.Height);
            checks.ImageSize = new Size(size, size);
            var handle = checks.Handle;
            foreach (CheckState state in Enum.GetValues(typeof(CheckState)))
            {
                using (var image = new Bitmap(size, size))
                using (var graphics = Graphics.FromImage(image))
                using (var outline = new Pen(state == CheckState.Empty ? Ui.Muted : Ui.Accent))
                using (var fill = new SolidBrush(state == CheckState.Empty ? Ui.Field : Ui.Accent))
                using (var mark = new Pen(Color.White, 1.6F) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                {
                    graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    graphics.ScaleTransform(size / 16F, size / 16F);
                    using (var shape = Ui.Rounded(new Rectangle(1, 1, 13, 13), 3))
                    {
                        graphics.FillPath(fill, shape);
                        graphics.DrawPath(outline, shape);
                    }
                    if (state == CheckState.Checked)
                        graphics.DrawLines(mark, new[] { new PointF(4, 7.5F), new PointF(6.4F, 10), new PointF(11, 5) });
                    if (state == CheckState.Partial) graphics.DrawLine(mark, 4, 7.5F, 11, 7.5F);
                    checks.Images.Add(image, Color.Transparent);
                }
            }
        }

        private void RefreshTree()
        {
            var selected = tree.SelectedNode == null ? initialEntry : (Entry)tree.SelectedNode.Tag;
            string query = search.Text.Trim();
            filtering = query.Length != 0;
            tree.BeginUpdate();
            try
            {
                tree.Nodes.Clear();
                TreeNode selectedNode = null;
                foreach (var entry in root.Children)
                {
                    var node = CreateNode(entry, query, selected, ref selectedNode);
                    if (node != null) tree.Nodes.Add(node);
                }
                empty.Visible = tree.Nodes.Count == 0;
                tree.Visible = !empty.Visible;
                if (selectedNode != null)
                {
                    tree.SelectedNode = selectedNode;
                    selectedNode.EnsureVisible();
                }
            }
            finally { tree.EndUpdate(); }
        }

        private static TreeNode CreateNode(Entry entry, string query, Entry selected, ref TreeNode selectedNode)
        {
            string childQuery = entry.SearchText.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ? "" : query;
            var node = new TreeNode(entry.Text, entry.Icon, entry.Icon) { Tag = entry, StateImageIndex = (int)entry.State,
                ToolTipText = entry.Profile == null ? entry.Path : entry.Text };
            foreach (var child in entry.Children)
            {
                var next = CreateNode(child, childQuery, selected, ref selectedNode);
                if (next != null) node.Nodes.Add(next);
            }
            if (childQuery.Length != 0 && node.Nodes.Count == 0) return null;
            if (entry.Expanded || query.Length != 0) node.Expand();
            if (entry == selected) selectedNode = node;
            return node;
        }

        private void Toggle(TreeNode node)
        {
            var entry = (Entry)node.Tag;
            Choose(entry, entry.State != CheckState.Checked);
        }

        private void Choose(Entry entry, bool include)
        {
            SetCheck(entry, include ? CheckState.Checked : CheckState.Empty);
            Selection = new SessionCatalog { ManualFolderOrder = manualFolderOrder, ManualSessionOrder = manualSessionOrder };
            Collect(root, Selection);
            tree.BeginUpdate();
            try { SyncNodes(tree.Nodes); }
            finally { tree.EndUpdate(); }
            UpdateSummary();
        }

        private void UpdateSummary()
        {
            if (Format == SessionExportFormat.SuperTerm)
            {
                summary.Text = "将导出 " + Selection.Sessions.Count + " 个会话、" + Selection.Folders.Count + " 个目录";
                credentialNote.Text = "包含凭据时需设置 ZIP 加密口令。";
                export.Enabled = Selection.Sessions.Count != 0 || Selection.Folders.Count != 0;
                return;
            }
            int supported = Selection.Sessions.Count(profile => ExternalSessionExport.Supports(Format, profile));
            int skipped = Selection.Sessions.Count - supported;
            summary.Text = "将导出 " + supported + " 个会话" + (skipped > 0 ? " · 跳过 " + skipped + " 个不兼容的会话" : "");
            credentialNote.Text = Format == SessionExportFormat.Xshell ? "SSH、Telnet 和部分串口。仅迁移连接参数。" :
                "支持 SSH 和 Telnet。仅迁移连接参数。";
            export.Enabled = supported != 0;
        }

        private static void SetCheck(Entry entry, CheckState state)
        {
            entry.State = state;
            foreach (var child in entry.Children) SetCheck(child, state);
        }

        private static void Collect(Entry entry, SessionCatalog result)
        {
            if (entry.Children.Count != 0)
            {
                foreach (var child in entry.Children) Collect(child, result);
                entry.State = entry.Children.All(child => child.State == CheckState.Checked) ? CheckState.Checked :
                    entry.Children.Any(child => child.State != CheckState.Empty) ? CheckState.Partial : CheckState.Empty;
            }
            if (entry.State == CheckState.Empty) return;
            if (entry.Profile != null) result.Sessions.Add(entry.Profile);
            else if (entry.Path.Length != 0) result.Folders.Add(entry.Path);
        }

        private static void SyncNodes(TreeNodeCollection nodes)
        {
            foreach (TreeNode node in nodes)
            {
                int state = (int)((Entry)node.Tag).State;
                if (state != node.StateImageIndex) node.StateImageIndex = state;
                SyncNodes(node.Nodes);
            }
        }
    }
}
