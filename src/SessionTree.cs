using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using ICSharpCode.SharpZipLib.Zip;

namespace SuperTerm
{
    internal sealed partial class MainWindow
    {
        private readonly SessionCatalogStore store = new SessionCatalogStore(ProfileStore.DataDirectory);
        private readonly SessionTreeView sessions = new SessionTreeView { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None,
            HideSelection = false, ShowLines = true, ShowRootLines = true, ShowNodeToolTips = true, AllowDrop = true,
            LineColor = Ui.Line, Indent = 19, ItemHeight = 25 };
        private ImageList sessionIcons;
        private TreeNode dropFolder;
        private Guid? draggedSession;
        private string draggedFolder;
        private string catalogFingerprint;
        private bool exchangingSessions;
        private readonly HashSet<TreeNode> markedSessions = new HashSet<TreeNode>();

        private SessionProfile SelectedProfile { get { return sessions.SelectedNode == null ? null : sessions.SelectedNode.Tag as SessionProfile; } }
        private string SelectedFolder
        {
            get
            {
                if (sessions.SelectedNode == null) return "";
                return sessions.SelectedNode.Tag as string ?? SelectedProfile.Folder ?? "";
            }
        }

        private void BindSessionTree()
        {
            sessionIcons = new ImageList { ImageSize = new Size(16, 16), ColorDepth = ColorDepth.Depth32Bit };
            // Queue images on the native list so the source bitmaps can be disposed immediately.
            var imageHandle = sessionIcons.Handle;
            var amber = ColorTranslator.FromHtml("#9C6A15");
            AddSessionIcon(Glyph.Folder, amber);
            AddSessionIcon(Glyph.FolderOpen, amber);
            AddSessionIcon(Glyph.SerialPort, ColorTranslator.FromHtml("#7354AD"));
            AddSessionIcon(Glyph.Lock, Ui.Green);
            AddSessionIcon(Glyph.Network, Ui.Accent);
            AddSessionIcon(Glyph.SecureTransfer, ColorTranslator.FromHtml("#247985"));
            AddSessionIcon(Glyph.FileTransfer, ColorTranslator.FromHtml("#9C6A15"));
            AddSessionIcon(Glyph.File, ColorTranslator.FromHtml("#495D78"));
            AddSessionIcon(Glyph.Desktop, ColorTranslator.FromHtml("#5247A0"));
            sessions.ImageList = sessionIcons;
            sessions.AfterExpand += delegate(object sender, TreeViewEventArgs e) { SetFolderIcon(e.Node, 1); };
            sessions.AfterCollapse += delegate(object sender, TreeViewEventArgs e) { SetFolderIcon(e.Node, 0); };
            sessions.NodeMouseClick += delegate(object sender, TreeNodeMouseClickEventArgs e)
            {
                if (e.Button == MouseButtons.Left) ClearSessionMarks();
            };
            sessions.ToggleSessionSelection = delegate(TreeNode node)
            {
                if (markedSessions.Count == 0 && SelectedProfile != null) MarkSession(sessions.SelectedNode);
                if (markedSessions.Remove(node))
                {
                    node.BackColor = Color.Empty;
                    if (sessions.SelectedNode == node) sessions.SelectedNode = markedSessions.FirstOrDefault();
                }
                else MarkSession(node);
            };
            sessions.AfterSelect += delegate(object sender, TreeViewEventArgs e)
            {
                if (e.Action == TreeViewAction.ByKeyboard) ClearSessionMarks();
            };
            sessions.NodeMouseDoubleClick += delegate(object sender, TreeNodeMouseClickEventArgs e)
            {
                if (e.Button == MouseButtons.Left && (Control.ModifierKeys & Keys.Control) == 0)
                    OpenProfile(e.Node.Tag as SessionProfile, true);
            };
            sessions.MouseUp += SavedSessionMenu;
            sessions.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode != Keys.Enter || SelectedProfile == null) return;
                e.SuppressKeyPress = true;
                OpenProfile(SelectedProfile, true);
            };
            sessions.ItemDrag += delegate(object sender, ItemDragEventArgs e)
            {
                var node = e.Item as TreeNode;
                var profile = node == null ? null : node.Tag as SessionProfile;
                string folder = node == null ? null : node.Tag as string;
                if (e.Button != MouseButtons.Left || (profile == null && String.IsNullOrEmpty(folder))) return;
                draggedFolder = folder;
                draggedSession = profile == null ? (Guid?)null : profile.Id;
                try { sessions.DoDragDrop(folder ?? profile.Id.ToString("D"), DragDropEffects.Move); }
                finally { draggedFolder = null; draggedSession = null; ClearDropPreview(); }
            };
            sessions.DragEnter += PreviewSessionMove;
            sessions.DragOver += PreviewSessionMove;
            sessions.DragLeave += delegate { ClearDropPreview(); };
            sessions.DragDrop += delegate(object sender, DragEventArgs e)
            {
                TreeNode destination = SessionDragDestination(e);
                var folderDrop = FolderDragDestination(e);
                ClearDropPreview();
                if (destination != null)
                {
                    var anchor = destination.Tag as SessionProfile;
                    string folder = anchor == null ? (string)destination.Tag : anchor.Folder ?? "";
                    MoveSession(draggedSession.Value, folder, anchor == null ? (Guid?)null : anchor.Id, DropAfterSession(destination, e));
                }
                if (folderDrop != null) MoveFolder(draggedFolder, folderDrop);
            };
            RefreshProfiles();
        }

        private void AddSessionIcon(Glyph glyph, Color color)
        {
            using (var bitmap = new Bitmap(16, 16))
            {
                using (var graphics = Graphics.FromImage(bitmap))
                    Ui.DrawGlyph(graphics, glyph, color, new RectangleF(0, 0, 16, 16));
                sessionIcons.Images.Add(bitmap, Color.Transparent);
            }
        }

        internal static int SessionIcon(SessionProfile profile)
        {
            return profile.IsSerial ? 2 : 3 + (int)profile.Protocol;
        }

        private static void SetFolderIcon(TreeNode node, int icon)
        {
            if (node.Tag is string) node.ImageIndex = node.SelectedImageIndex = icon;
        }

        private TreeNode SessionDragDestination(DragEventArgs e)
        {
            if (!draggedSession.HasValue || (e.AllowedEffect & DragDropEffects.Move) == 0) return null;
            Point point = sessions.PointToClient(new Point(e.X, e.Y));
            TreeNode node = sessions.GetNodeAt(point);
            var profile = node == null ? null : node.Tag as SessionProfile;
            return profile != null && profile.Id == draggedSession.Value ? null : node;
        }

        private bool DropAfterSession(TreeNode node, DragEventArgs e)
        {
            int rowMiddle = node.Bounds.Top + node.Bounds.Height / 2;
            return sessions.PointToClient(new Point(e.X, e.Y)).Y >= rowMiddle;
        }

        private void PreviewSessionMove(object sender, DragEventArgs e)
        {
            if (draggedFolder != null)
            {
                var target = FolderDragDestination(e);
                e.Effect = target == null ? DragDropEffects.None : DragDropEffects.Move;
                SetDropFolder(target != null && target.Anchor == null ? target.Node : null);
                sessions.ShowInsertion(target != null && target.Anchor != null ? target.Node : null, target != null && target.After);
                return;
            }
            var destination = SessionDragDestination(e);
            e.Effect = destination == null ? DragDropEffects.None : DragDropEffects.Move;
            bool aboveOrBelow = destination != null && destination.Tag is SessionProfile;
            SetDropFolder(aboveOrBelow ? null : destination);
            sessions.ShowInsertion(aboveOrBelow ? destination : null, aboveOrBelow && DropAfterSession(destination, e));
        }

        private sealed class FolderDrop
        {
            public string Parent, Anchor;
            public bool After;
            public TreeNode Node;
        }

        private FolderDrop FolderDragDestination(DragEventArgs e)
        {
            if (draggedFolder == null || (e.AllowedEffect & DragDropEffects.Move) == 0) return null;
            Point point = sessions.PointToClient(new Point(e.X, e.Y));
            TreeNode node = sessions.GetNodeAt(point);
            if (node == null) return null;
            if (!(node.Tag is string)) node = node.Parent;
            string path = (string)node.Tag;
            if (SessionCatalog.InFolder(path, draggedFolder)) return null;
            int edge = Math.Max(1, node.Bounds.Height / 4);
            bool after = point.Y >= node.Bounds.Bottom - edge;
            bool between = path.Length != 0 && node.Bounds.Contains(node.Bounds.Left, point.Y) &&
                (after || point.Y < node.Bounds.Top + edge);
            return new FolderDrop { Node = node, Parent = between ? SessionCatalog.Parent(path) : path,
                Anchor = between ? path : null, After = after };
        }

        private void ClearDropPreview()
        {
            SetDropFolder(null);
            sessions.ShowInsertion(null, false);
        }

        private void SetDropFolder(TreeNode node)
        {
            if (node == dropFolder) return;
            if (dropFolder != null) dropFolder.BackColor = markedSessions.Contains(dropFolder) ? Ui.Hover : Color.Empty;
            dropFolder = node;
            if (node != null) node.BackColor = Ui.Hover;
        }

        private void RefreshProfiles()
        {
            try
            {
                var catalog = store.Load();
                string fingerprint = CatalogFingerprint(catalog);
                if (fingerprint == catalogFingerprint && sessions.Nodes.Count != 0) return;
                ShowCatalog(catalog, null, null);
                catalogFingerprint = fingerprint;
            }
            catch (Exception ex) { status.Text = "读取会话失败 · " + ex.Message; }
        }

        private static string CatalogFingerprint(SessionCatalog catalog)
        {
            return catalog.ManualFolderOrder + "\n" + catalog.ManualSessionOrder + "\n" +
                String.Join("\n", catalog.Folders.Concat(catalog.Sessions.Select(ProfileFingerprint)));
        }

        private static string ProfileFingerprint(SessionProfile item)
        {
            return String.Join("\u001f", item.Id, item.Folder, item.Name, item.IsSerial, item.Protocol, item.Host, item.Port, item.User, item.FtpAnonymous,
                item.TelnetEncodingName,
                item.KeyPath, item.KeyWithoutPassphrase, item.KeyboardInteractive, item.SkipHostKeyPrompt,
                item.MfaAccountId, item.MfaHostFingerprint,
                item.ProtectedKeyPassphrase == null ? "" : Convert.ToBase64String(item.ProtectedKeyPassphrase),
                item.ProtectedPassword == null ? "" : Convert.ToBase64String(item.ProtectedPassword),
                item.ComPort, item.Serial == null ? "" : String.Join(",", item.Serial.Baud, item.Serial.DataBits, item.Serial.Parity,
                    item.Serial.StopBits, item.Serial.Flow, item.Serial.EncodingName, item.Serial.Enter,
                    item.Serial.Echo, item.Serial.EnableIme, item.Serial.Dtr, item.Serial.Rts, item.Serial.SizeMode));
        }

        private void ShowCatalog(SessionCatalog catalog, Guid? selected, string selectedFolder)
        {
            ShowCatalog(catalog, selected, selectedFolder, null);
        }

        private void ShowCatalog(SessionCatalog catalog, Guid? selected, string selectedFolder, string movedFolder)
        {
            var expanded = new HashSet<string>(SessionCatalog.FolderComparer);
            if (sessions.Nodes.Count != 0) CollectExpanded(sessions.Nodes[0], expanded);
            if (movedFolder != null)
                expanded = new HashSet<string>(expanded.Select(path => SessionCatalog.InFolder(path, movedFolder)
                    ? selectedFolder + path.Substring(movedFolder.Length) : path), SessionCatalog.FolderComparer);
            if (selectedFolder == null && !selected.HasValue)
            {
                if (SelectedProfile != null) selected = SelectedProfile.Id;
                else selectedFolder = SelectedFolder;
            }
            var root = new TreeNode("会话目录") { Tag = "" };
            var folders = new Dictionary<string, TreeNode>(SessionCatalog.FolderComparer) { { "", root } };
            foreach (string path in catalog.FoldersInTreeOrder())
            {
                var node = new TreeNode(SessionCatalog.Leaf(path)) { Tag = path, ToolTipText = path };
                folders[SessionCatalog.Parent(path)].Nodes.Add(node);
                folders.Add(path, node);
            }
            TreeNode preferred = null;
            foreach (var profile in catalog.SessionsInTreeOrder())
            {
                int icon = SessionIcon(profile);
                string destination = DescribeSavedSession(profile);
                var node = new TreeNode(profile.Name, icon, icon) { Tag = profile,
                    ToolTipText = profile.Name + "\r\n" + destination };
                folders[profile.Folder ?? ""].Nodes.Add(node);
                if (profile.Id == selected) preferred = node;
            }
            sessions.BeginUpdate();
            try
            {
                ClearSessionMarks();
                sessions.Nodes.Clear();
                sessions.Nodes.Add(root);
                root.Expand();
                foreach (string path in expanded)
                {
                    TreeNode node;
                    if (folders.TryGetValue(path, out node)) node.Expand();
                }
                if (preferred == null && selectedFolder != null) folders.TryGetValue(selectedFolder, out preferred);
                sessions.SelectedNode = preferred ?? root;
                sessions.SelectedNode.EnsureVisible();
            }
            finally { sessions.EndUpdate(); }
        }

        private static string DescribeSavedSession(SessionProfile profile)
        {
            return profile.IsSerial ? "Serial  ·  " + profile.ComPort + "  ·  " + profile.Serial.Baud + " bps" :
                profile.ProtocolName + "  ·  " + SshEndpoint(profile);
        }

        private static void CollectExpanded(TreeNode node, HashSet<string> expanded)
        {
            if (node.IsExpanded && node.Tag is string) expanded.Add((string)node.Tag);
            foreach (TreeNode child in node.Nodes) CollectExpanded(child, expanded);
        }

        private void Edit(SessionProfile existing, string title = null)
        {
            Edit(existing, title, this);
        }

        private void Edit(SessionProfile existing, string title, IWin32Window owner, bool saveAs = false)
        {
            var original = existing ?? new SessionProfile { Folder = SelectedFolder };
            var dialog = new ProfileDialog(original, null, title);
            dialog.ShowNonModal(owner, delegate
            {
                if (closing || IsDisposed) return;
                var profile = dialog.Profile;
                UpdateCatalog(catalog =>
                {
                    int matching = catalog.Sessions.FindIndex(item => item.Id == profile.Id);
                    if (matching < 0)
                    {
                        if (existing != null && !saveAs) throw new InvalidOperationException("此会话已被删除。");
                        catalog.Sessions.Add(profile);
                    }
                    else
                    {
                        profile.Folder = catalog.Sessions[matching].Folder;
                        catalog.Sessions[matching] = profile;
                    }
                }, profile.Id, null);
            });
        }

        private bool UpdateCatalog(Action<SessionCatalog> updateCatalog, Guid? selected, string folder)
        {
            try
            {
                var catalog = store.Update(updateCatalog);
                ShowCatalog(catalog, selected, folder);
                catalogFingerprint = CatalogFingerprint(catalog);
                return true;
            }
            catch (Exception ex) { Warn(ex.Message); return false; }
        }

        private void SavedSessionMenu(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right) return;
            var node = sessions.GetNodeAt(e.Location);
            if (node != null && markedSessions.Contains(node))
            {
                var selected = markedSessions.Select(marked => (SessionProfile)marked.Tag).ToArray();
                if (selected.Length > 1)
                {
                    var multiple = Ui.FieldMenu(false);
                    MenuItem(multiple, "删除所选会话…", delegate { DeleteSessions(selected); });
                    ShowMenu(multiple, sessions, e.Location);
                    return;
                }
            }
            ClearSessionMarks();
            if (node != null) sessions.SelectedNode = node;
            var profile = node == null ? null : node.Tag as SessionProfile;
            var menu = Ui.FieldMenu(false);
            if (profile != null)
            {
                MenuItem(menu, "连接", delegate { OpenProfile(profile, true); });
                if (!profile.IsSerial && profile.Protocol == NetworkProtocol.Ssh)
                    MenuItem(menu, "文件传输", delegate { OpenProfile(profile, true, true); });
                MenuItem(menu, "复制会话", delegate { CopyProfile(profile); });
                MenuItem(menu, "编辑", delegate { Edit(profile); });
                MenuItem(menu, "移动到目录…", delegate { ChooseMoveFolder(profile); });
                MenuItem(menu, "导出会话…", Export);
                if (!profile.IsSerial && profile.Protocol == NetworkProtocol.Rdp)
                    MenuItem(menu, "导出 Windows 远程桌面 (.rdp)…", () => ExportRdp(profile));
                MenuItem(menu, "删除", delegate { DeleteSession(profile); });
            }
            else
            {
                string folder = node == null ? "" : (string)node.Tag;
                MenuItem(menu, "新建会话", delegate { Edit(new SessionProfile { Folder = folder }); });
                MenuItem(menu, "新建目录", delegate { CreateFolder(folder); });
                if (folder.Length != 0) MenuItem(menu, "重命名目录…", () => RenameFolder(folder));
                if (node != null) MenuItem(menu, folder.Length == 0 ? "导出会话…" : "导出目录…", Export);
                if (folder.Length != 0) MenuItem(menu, "删除目录…", () => DeleteFolder(folder));
            }
            ShowMenu(menu, sessions, e.Location);
        }

        internal static void MenuItem(ContextMenuStrip menu, string text, Action action, bool enabled = true)
        {
            var item = new ToolStripMenuItem(text) { Enabled = enabled };
            item.Click += delegate { action(); };
            menu.Items.Add(item);
        }

        internal static void ShowMenu(ContextMenuStrip menu, Control source, Point at)
        {
            menu.Font = source.Font;
            menu.Closed += delegate
            {
                if (source.IsHandleCreated && !source.IsDisposed) source.BeginInvoke(new Action(menu.Dispose));
                else menu.Dispose();
            };
            menu.Show(source, at);
        }

        private void CopyProfile(SessionProfile profile)
        {
            var copy = profile.Copy();
            copy.Id = Guid.NewGuid();
            const string suffix = "（副本）";
            copy.Name = copy.Name.Substring(0, Math.Min(copy.Name.Length, 120 - suffix.Length)) + suffix;
            UpdateCatalog(catalog => catalog.Sessions.Add(copy), copy.Id, null);
        }

        private void DeleteSession(SessionProfile profile)
        {
            if (MessageBox.Show(this, "删除会话「" + profile.Name + "」？", Text, MessageBoxButtons.YesNo,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                UpdateCatalog(catalog => catalog.Sessions.RemoveAll(item => item.Id == profile.Id), null, profile.Folder ?? "");
        }

        private void MarkSession(TreeNode node)
        {
            markedSessions.Add(node);
            node.BackColor = Ui.Hover;
        }

        private void ClearSessionMarks()
        {
            foreach (var node in markedSessions) node.BackColor = Color.Empty;
            markedSessions.Clear();
        }

        private void DeleteSessions(SessionProfile[] profiles)
        {
            if (MessageBox.Show(this, "删除选中的 " + profiles.Length + " 个已保存会话？", Text, MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            var ids = new HashSet<Guid>(profiles.Select(profile => profile.Id));
            UpdateCatalog(catalog => catalog.Sessions.RemoveAll(item => ids.Contains(item.Id)), null, profiles[0].Folder ?? "");
        }

        private void DeleteFolder(string folder)
        {
            try
            {
                var before = store.Load();
                var paths = new HashSet<string>(before.Folders.Where(path => SessionCatalog.InFolder(path, folder)), SessionCatalog.FolderComparer);
                var ids = new HashSet<Guid>(before.Sessions.Where(item => SessionCatalog.InFolder(item.Folder, folder)).Select(item => item.Id));
                if (paths.Count == 0) throw new InvalidDataException("该目录已被删除。");
                string detail = "删除目录「" + SessionCatalog.Leaf(folder) + "」？\r\n\r\n" +
                    "将同时删除其中的 " + ids.Count + " 个已保存会话和 " + (paths.Count - 1) + " 个子目录。";
                if (MessageBox.Show(this, detail, "删除会话目录", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                if (UpdateCatalog(catalog =>
                {
                    if (!paths.SetEquals(catalog.Folders.Where(path => SessionCatalog.InFolder(path, folder))) ||
                        !ids.SetEquals(catalog.Sessions.Where(item => SessionCatalog.InFolder(item.Folder, folder)).Select(item => item.Id)))
                        throw new InvalidDataException("目录内容已变化，请刷新后重新确认。");
                    catalog.Sessions.RemoveAll(item => SessionCatalog.InFolder(item.Folder, folder));
                    catalog.Folders.RemoveAll(path => SessionCatalog.InFolder(path, folder));
                }, null, SessionCatalog.Parent(folder)))
                    status.Text = "已删除目录「" + SessionCatalog.Leaf(folder) + "」";
            }
            catch (Exception error) { Warn(error.Message); }
        }

        private void RenameFolder(string folder)
        {
            var name = new TextBox { Text = SessionCatalog.Leaf(folder), MaxLength = 80, AccessibleName = "目录名称" };
            var dialog = new FolderDialog("重命名目录", folder, name, "保存");
            {
                dialog.Shown += delegate { name.SelectAll(); };
                dialog.Submit = delegate
                {
                    try
                    {
                        string destination = null;
                        var catalog = store.Update(data => { destination = data.RenameFolder(folder, name.Text.Trim()); });
                        ShowCatalog(catalog, null, destination, folder);
                        catalogFingerprint = CatalogFingerprint(catalog);
                        status.Text = "目录已重命名为「" + SessionCatalog.Leaf(destination) + "」";
                        return true;
                    }
                    catch (Exception error)
                    {
                        dialog.ShowError(error.Message);
                        return false;
                    }
                };
                dialog.ShowNonModal(this);
            }
        }

        private void MoveFolder(string folder, FolderDrop target)
        {
            try
            {
                string destination = null;
                var catalog = store.Update(data => { destination = data.MoveFolder(folder, target.Parent, target.Anchor, target.After); });
                ShowCatalog(catalog, null, destination, folder);
                catalogFingerprint = CatalogFingerprint(catalog);
            }
            catch (Exception error) { Warn(error.Message); }
        }

        private void MoveSession(Guid id, string folder, Guid? reference = null, bool after = false)
        {
            UpdateCatalog(catalog => catalog.MoveSession(id, folder, reference, after), id, null);
        }

        private void CreateFolder(string parent)
        {
            var name = new TextBox { MaxLength = 80, AccessibleName = "目录名称" };
            var dialog = new FolderDialog("新建目录", parent.Length == 0 ? "会话目录" : parent, name, "创建");
            {
                dialog.Submit = delegate
                {
                    string leaf = name.Text.Trim();
                    if (leaf.IndexOf('/') >= 0) { dialog.ShowError("目录名称不能包含斜杠。"); return false; }
                    string path = parent.Length == 0 ? leaf : parent + "/" + leaf;
                    return UpdateCatalog(catalog =>
                    {
                        if (catalog.Folders.Contains(path, SessionCatalog.FolderComparer))
                            throw new InvalidDataException("同一目录下已有此名称。");
                        catalog.AddFolder(path);
                    }, null, path);
                };
                dialog.ShowNonModal(this);
            }
        }

        private void ChooseMoveFolder(SessionProfile profile)
        {
            try
            {
                var catalog = store.Load();
                var paths = new[] { "" }.Concat(catalog.Folders.OrderBy(path => path, StringComparer.CurrentCultureIgnoreCase)).ToArray();
                var choices = Ui.Choice(paths.Select(path => path.Length == 0 ? "会话目录" : "会话目录 / " + path).ToArray());
                var dialog = new FolderDialog("移动会话", profile.Name, choices, "移动");
                choices.AccessibleName = "目标目录";
                choices.SelectedIndex = Math.Max(0, Array.FindIndex(paths, path => SessionCatalog.FolderComparer.Equals(path, profile.Folder ?? "")));
                dialog.ShowNonModal(this, () => MoveSession(profile.Id, paths[choices.SelectedIndex]));
            }
            catch (Exception ex) { Warn(ex.Message); }
        }

        private async void Export()
        {
            if (exchangingSessions) return;
            exchangingSessions = true;
            try
            {
                var catalog = store.Load();
                if (catalog.Sessions.Count == 0 && catalog.Folders.Count == 0) { status.Text = "没有可导出的会话或目录。"; return; }
                var selectedProfile = SelectedProfile;
                bool includePasswords, includeKeys, encrypt;
                SessionExportFormat format;
                using (var scope = new SessionExportWindow(catalog, selectedProfile == null ? (Guid?)null : selectedProfile.Id,
                    SelectedFolder, sessionIcons, DescribeSavedSession))
                {
                    if (scope.ShowDialog(this) != DialogResult.OK) return;
                    catalog = scope.Selection;
                    format = scope.Format;
                    includePasswords = scope.IncludePasswords;
                    includeKeys = scope.IncludeKeys;
                    encrypt = scope.Encrypt;
                }
                string password = null;
                if (encrypt)
                    using (var secret = new SessionArchivePasswordWindow(true, "请使用半角字符，导入或解压时输入相同口令。"))
                    {
                        if (secret.ShowDialog(this) != DialogResult.OK) return;
                        password = secret.Password;
                    }
                string timestamp = Program.ExportTimestamp();
                string extension = ExternalSessionExport.Extension(format);
                string destination = format == SessionExportFormat.SecureCrt ? "SecureCRT" : format.ToString();
                using (var dialog = new SaveFileDialog { Filter = destination + " 会话文件 (*." + extension + ")|*." + extension,
                    AddExtension = true, DefaultExt = extension, FileName = destination + "-sessions_" + timestamp + "." + extension,
                    Title = "保存会话导出包", OverwritePrompt = true, RestoreDirectory = true })
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    string path = dialog.FileName;
                    status.Text = "正在导出会话…";
                    await Task.Run(() => ProfileStore.WriteAtomically(path, stream =>
                    {
                        if (format == SessionExportFormat.SuperTerm) SessionArchive.Export(stream, catalog, password, includePasswords, includeKeys);
                        else ExternalSessionExport.Write(stream, catalog, format);
                    }));
                }
                if (!IsDisposed)
                {
                    int exported = catalog.Sessions.Count(profile => ExternalSessionExport.Supports(format, profile));
                    int skipped = catalog.Sessions.Count - exported;
                    status.Text = "已导出 " + exported + " 个会话" + (format == SessionExportFormat.SuperTerm
                        ? "、" + catalog.Folders.Count + " 个目录" : skipped > 0 ? " · 跳过 " + skipped + " 个不兼容的会话" : "");
                }
            }
            catch (Exception ex) { if (!IsDisposed) { status.Text = "导出会话失败"; Warn(ex.Message); } }
            finally { exchangingSessions = false; }
        }

        private void ExportRdp(SessionProfile profile)
        {
            string name = String.Join("_", profile.Name.Split(Path.GetInvalidFileNameChars())).Trim(' ', '.');
            if (name.Length == 0) name = "Remote Desktop";
            using (var dialog = new SaveFileDialog { Filter = "Windows 远程桌面 (*.rdp)|*.rdp", DefaultExt = "rdp",
                FileName = name + "_" + Program.ExportTimestamp() + ".rdp", RestoreDirectory = true, OverwritePrompt = true })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    ProfileStore.WriteAtomically(dialog.FileName, stream => WindowsRemoteDesktop.Write(stream, profile, ""));
                    status.Text = "已导出 RDP 会话";
                }
                catch (Exception error) { Warn(error.Message); }
            }
        }

        private async void Import()
        {
            if (exchangingSessions) return;
            exchangingSessions = true;
            try
            {
                string path;
                using (var dialog = new OpenFileDialog { Filter = "支持的会话文件|*.zip;*.xts;*.xsh;*.xml;*.mxtsessions;*.mobaconf;*.rdp|" +
                    Program.DisplayName + " 会话包 (*.zip)|*.zip|Xshell 备份或会话 (*.xts;*.xsh)|*.xts;*.xsh|" +
                    "SecureCRT 导出 (*.xml)|*.xml|MobaXterm 导出 (*.mxtsessions;*.mobaconf)|*.mxtsessions;*.mobaconf|" +
                    "Windows 远程桌面 (*.rdp)|*.rdp",
                    Title = "选择要导入的会话包", CheckFileExists = true, RestoreDirectory = true })
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    path = dialog.FileName;
                }
                using (var stream = File.OpenRead(path))
                using (var archive = await OpenSessionArchive(stream, path))
                {
                    if (archive == null || IsDisposed) return;
                    var incoming = archive.Catalog;
                    int unreadable = archive.SkippedXshellSessions;
                    if (incoming.Sessions.Count == 0 && incoming.Folders.Count == 0)
                    {
                        status.Text = unreadable > 0 ? "未找到可导入会话，跳过 " + unreadable + " 个条目。" : "此会话包为空。";
                        return;
                    }
                    int conflicts = SessionCatalogExchange.CountConflicts(store.Load(), incoming);
                    string detail = incoming.Sessions.Count + " 个会话、" + incoming.Folders.Count + " 个目录，" + conflicts + " 个会话重复";
                    bool external = !Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase);
                    string note = unreadable != 0 ? "将跳过 " + unreadable + " 个不支持或无效的会话" : "";
                    if (external) note += (note.Length == 0 ? "" : " · ") + "导入连接参数";
                    SessionImportMode mode;
                    using (var options = new SessionImportPreview(incoming, detail, conflicts, note))
                    {
                        if (options.ShowDialog(this) != DialogResult.OK) return;
                        mode = options.Mode;
                    }
                    SessionImportResult result = null;
                    status.Text = "正在导入会话…";
                    var updated = await Task.Run(() =>
                    {
                        var saved = store.Update(catalog => { result = SessionCatalogExchange.Import(catalog, incoming, mode, archive.Apply); });
                        archive.Commit();
                        return saved;
                    });
                    if (IsDisposed) return;
                    ShowCatalog(updated, null, result.Root);
                    if (result.Root != null) sessions.SelectedNode.Expand();
                    catalogFingerprint = CatalogFingerprint(updated);
                    status.Text = "新增 " + result.Added + " 个会话、" + result.Folders + " 个目录 · 覆盖 " + result.Overwritten +
                        " · 跳过 " + (result.Skipped + unreadable) + (result.Root == null ? "" : " · " + result.Root);
                }
            }
            catch (Exception ex) { if (!IsDisposed) { status.Text = "导入会话失败"; Warn(ex.Message); } }
            finally { exchangingSessions = false; }
        }

        private async Task<SessionArchive> OpenSessionArchive(Stream stream)
        {
            return await OpenSessionArchive(stream, "");
        }

        private async Task<SessionArchive> OpenSessionArchive(Stream stream, string path)
        {
            string extension = Path.GetExtension(path);
            if (new[] { ".xml", ".mxtsessions", ".mobaconf" }.Contains(extension, StringComparer.OrdinalIgnoreCase))
                return await Task.Run(() => ExternalSessionImport.Read(stream, extension));
            if (extension.Equals(".rdp", StringComparison.OrdinalIgnoreCase))
                return await Task.Run(() => WindowsRemoteDesktop.Read(stream, Path.GetFileNameWithoutExtension(path)));
            bool single = extension.Equals(".xsh", StringComparison.OrdinalIgnoreCase);
            bool xshell = single || extension.Equals(".xts", StringComparison.OrdinalIgnoreCase);
            Func<string, SessionArchive> read = password => xshell ? XshellSessionImport.Read(stream, path, password) :
                SessionArchive.Read(stream, password);
            if (single || !await Task.Run(() => xshell ? XshellSessionImport.NeedsPassword(stream) : SessionArchive.NeedsPassword(stream)))
                return await Task.Run(() => read(null));
            string detail = "此会话包已加密，请输入导出时设置的口令。";
            while (!IsDisposed)
            {
                string password;
                using (var secret = new SessionArchivePasswordWindow(false, detail))
                {
                    if (secret.ShowDialog(this) != DialogResult.OK) return null;
                    password = secret.Password;
                }
                try { return await Task.Run(() => read(password)); }
                catch (ZipException) { detail = "口令错误或会话包已损坏，请重新输入。"; }
            }
            return null;
        }
    }

    internal sealed class SessionTreeView : TreeView
    {
        public Action<TreeNode> ToggleSessionSelection;
        private bool togglingSelection;

        public SessionTreeView()
        {
            DrawMode = TreeViewDrawMode.OwnerDrawText;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            const int setExtendedStyle = 0x112c, doubleBuffer = 0x0004;
            SendTreeMessage(Handle, setExtendedStyle, new IntPtr(doubleBuffer), new IntPtr(doubleBuffer));
        }

        protected override void OnDrawNode(DrawTreeNodeEventArgs e)
        {
            if (!e.Node.IsSelected || SystemInformation.HighContrast)
            {
                e.DrawDefault = true;
                return;
            }
            var bounds = Rectangle.Intersect(e.Bounds, ClientRectangle);
            if (bounds.IsEmpty) return;
            using (var fill = new SolidBrush(Focused ? Ui.SelectedHover : Ui.SelectedFill))
                e.Graphics.FillRectangle(fill, bounds);
            var font = e.Node.NodeFont ?? Font;
            bounds.X += 2;
            bounds.Width -= 2;
            if (bounds.Width > 0)
                TextRenderer.DrawText(e.Graphics, e.Node.Text, font, bounds, Ui.Ink, Ui.TextFlags);
            if (Focused && ShowFocusCues && (e.State & TreeNodeStates.Focused) != 0)
                ControlPaint.DrawFocusRectangle(e.Graphics, e.Bounds, Ui.Ink, Ui.SelectedHover);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            if (SelectedNode != null) Invalidate(SelectedNode.Bounds);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            if (SelectedNode != null) Invalidate(SelectedNode.Bounds);
        }

        protected override void WndProc(ref Message message)
        {
            const int leftDown = 0x0201, leftUp = 0x0202, leftDouble = 0x0203, control = 0x0008;
            if ((message.Msg == leftDown || message.Msg == leftDouble) && (message.WParam.ToInt64() & control) != 0)
            {
                long position = message.LParam.ToInt64();
                var hit = HitTest(unchecked((short)position), unchecked((short)(position >> 16)));
                if (hit.Node != null && hit.Node.Tag is SessionProfile && ToggleSessionSelection != null &&
                    (hit.Location & (TreeViewHitTestLocations.Label | TreeViewHitTestLocations.Image | TreeViewHitTestLocations.RightOfLabel)) != 0)
                {
                    Focus();
                    ToggleSessionSelection(hit.Node);
                    togglingSelection = true;
                    return;
                }
            }
            if (message.Msg == leftUp && togglingSelection)
            {
                togglingSelection = false;
                return;
            }
            base.WndProc(ref message);
        }

        public void ShowInsertion(TreeNode node, bool after)
        {
            if (IsHandleCreated)
                SendTreeMessage(Handle, 0x111a, after ? new IntPtr(1) : IntPtr.Zero, node == null ? IntPtr.Zero : node.Handle);
        }

        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        private static extern IntPtr SendTreeMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

        protected override CreateParams CreateParams
        {
            get
            {
                const int noHorizontalScroll = 0x8000;
                var parameters = base.CreateParams;
                parameters.Style |= noHorizontalScroll;
                return parameters;
            }
        }
    }

    internal sealed class FolderDialog : ThemeWindow
    {
        private readonly Label error = Ui.Label("", Ui.Red);
        public Func<bool> Submit;

        public FolderDialog(string title, string detail, Control input, string action)
            : this(title, detail, input, action, 440, 39) { }

        public FolderDialog(string title, string detail, Control input, string action, int width, int inputRowHeight) : base(false)
        {
            Text = title;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(width, 151 + inputRowHeight);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(13, 0, 13, 8) };
            foreach (int height in new[] { 44, 27, inputRowHeight, 29, 39 }) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            var label = Ui.Label(detail, Ui.Muted);
            label.AutoSize = false;
            label.AutoEllipsis = true;
            label.Dock = DockStyle.Fill;
            layout.Controls.Add(Caption(title, false), 0, 0);
            layout.Controls.Add(label, 0, 1);
            input.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            layout.Controls.Add(input, 0, 2);
            layout.Controls.Add(error, 0, 3);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
            var accept = Ui.Button(action, ButtonKind.Primary);
            var cancel = Ui.Button("取消", ButtonKind.Secondary);
            accept.Size = cancel.Size = new Size(80, 30);
            accept.Click += delegate { if (Submit == null || Submit()) DialogResult = DialogResult.OK; };
            cancel.DialogResult = DialogResult.Cancel;
            buttons.Controls.AddRange(new Control[] { accept, cancel });
            layout.Controls.Add(buttons, 0, 4);
            Controls.Add(layout);
            AcceptButton = accept;
            CancelButton = cancel;
            Shown += delegate { input.Focus(); };
        }

        public void ShowError(string message) { ShowError(message, Ui.Red); }
        public void ShowError(string message, Color color) { error.ForeColor = color; error.Text = message; }
    }
}
