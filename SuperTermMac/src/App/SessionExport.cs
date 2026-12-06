using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace SuperTerm;

internal sealed partial class MainWindow
{
    private void ExportSessions() => ExportSessions(null);

    private void ExportSessions(object[] preselected) => SafeAsync(async () =>
    {
        var source = store.Load();
        if (source.Folders.Count == 0 && source.Sessions.Count == 0)
        {
            status.Text = "当前没有可导出的会话。";
            return;
        }
        var list = new TreeView { Height = 255 };
        var search = new TextBox { Watermark = "搜索目录、会话名称、主机或协议" };
        var all = new List<SessionExportEntry>();
        var folders = new Dictionary<string, SessionExportEntry>(SessionCatalog.FolderComparer);
        var roots = new List<SessionExportEntry>();
        foreach (string path in source.FoldersInTreeOrder())
        {
            var entry = new SessionExportEntry(path);
            folders.Add(path, entry);
            Place(entry, SessionCatalog.Parent(path));
        }
        foreach (var profile in source.SessionsInTreeOrder()) Place(new SessionExportEntry(profile), profile.Folder);
        void Place(SessionExportEntry entry, string parent)
        {
            all.Add(entry);
            if (string.IsNullOrEmpty(parent)) roots.Add(entry);
            else folders[parent].Children.Add(entry);
        }

        IEnumerable<SessionExportEntry> Leaves(SessionExportEntry entry) =>
            entry.Children.Count == 0 ? [entry] : entry.Children.SelectMany(Leaves);
        var selected = all.Where(entry => entry.Children.Count == 0 && preselected == null).ToHashSet();
        if (preselected != null)
            foreach (var entry in all.Where(entry => preselected.Any(item => item switch
            {
                string path => entry.Value is string candidate && SessionCatalog.FolderComparer.Equals(path, candidate),
                SessionProfile profile => entry.Value is SessionProfile candidate && profile.Id == candidate.Id,
                _ => false
            }))) selected.UnionWith(Leaves(entry));
        var checkboxes = new Dictionary<SessionExportEntry, CheckBox>();
        bool updating = false;
        void UpdateChecks()
        {
            updating = true;
            try
            {
                foreach (var (entry, check) in checkboxes)
                {
                    var leaves = Leaves(entry).ToArray();
                    int count = leaves.Count(selected.Contains);
                    check.IsChecked = count == 0 ? false : count == leaves.Length ? true : null;
                }
            }
            finally { updating = false; }
        }
        void Render()
        {
            string filter = search.Text?.Trim() ?? "";
            list.Items.Clear();
            checkboxes.Clear();
            foreach (var root in roots)
                if (Build(root, 0, false) is { } node) list.Items.Add(node);
            UpdateChecks();
            TreeViewItem Build(SessionExportEntry entry, int depth, bool parentMatches)
            {
                string text = entry.Value is SessionProfile profile
                    ? $"{profile.Name}  ·  {profile.ProtocolName}  ·  {profile.Host}"
                    : (string)entry.Value;
                bool matches = parentMatches || text.Contains(filter, StringComparison.CurrentCultureIgnoreCase);
                var node = new TreeViewItem { Tag = entry.Value, IsExpanded = true };
                foreach (var child in entry.Children)
                    if (Build(child, depth + 1, matches) is { } branch) node.Items.Add(branch);
                if (!matches && node.Items.Count == 0) return null;
                var header = entry.Value is SessionProfile session
                    ? TreeBranchHeader(SessionHeader(text, SessionIcon(session)), depth > 0)
                    : FolderTreeHeader(SessionCatalog.Leaf(text), depth);
                var check = new CheckBox { Content = header, Padding = new Thickness(0), MinHeight = 22 };
                Avalonia.Automation.AutomationProperties.SetName(check, text);
                checkboxes.Add(entry, check);
                check.IsCheckedChanged += (_, _) =>
                {
                    if (updating) return;
                    var leaves = Leaves(entry).ToArray();
                    if (check.IsChecked == true) selected.UnionWith(leaves);
                    else selected.ExceptWith(leaves);
                    UpdateChecks();
                };
                node.Header = check;
                return node;
            }
        }

        var searchRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 6 };
        Add(searchRow, search, 0);
        Add(searchRow, Button("全选", () => { selected.UnionWith(all.Where(entry => entry.Children.Count == 0)); UpdateChecks(); }), 1);
        Add(searchRow, Button("清空勾选", () => { selected.Clear(); UpdateChecks(); }), 2);
        search.TextChanged += (_, _) => Render();
        Render();
        var format = Choices(new[] { "SuperTerm ZIP", "Xshell", "MobaXterm", "SecureCRT" });
        var encrypt = new CheckBox { Content = "设置 ZIP 加密口令" };
        var passwords = new CheckBox { Content = "包含保存的密码" };
        var keys = new CheckBox { Content = "包含私钥和口令" };
        var password = new TextBox { PasswordChar = '●', Watermark = "至少 3 个半角字符", MaxLength = 99 };
        var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        options.Children.Add(encrypt);
        options.Children.Add(passwords);
        options.Children.Add(keys);
        var error = new TextBlock { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap };
        var dialog = Dialog("导出会话",
            new TextBlock { Text = "勾选目录会同时选中子项。搜索时保留已勾选的内容。", TextWrapping = TextWrapping.Wrap },
            searchRow, list, ProfileRow("文件格式", format), options, password, error);
        dialog.Width = 580;
        void UpdateOptions()
        {
            options.IsVisible = format.SelectedIndex == (int)SessionExportFormat.SuperTerm;
            password.IsVisible = options.IsVisible && encrypt.IsChecked == true;
            passwords.IsEnabled = keys.IsEnabled = password.IsVisible;
        }
        format.SelectionChanged += (_, _) => UpdateOptions();
        encrypt.IsCheckedChanged += (_, _) => UpdateOptions();
        UpdateOptions();
        SessionCatalog selection = null;
        SessionExportFormat fileType = SessionExportFormat.SuperTerm;
        string secret = null;
        bool includePasswords = false, includeKeys = false;
        AddDialogActions(dialog, "导出", () =>
        {
            try
            {
                var chosen = SelectedCatalog();
                if (chosen.Folders.Count == 0 && chosen.Sessions.Count == 0)
                    throw new InvalidDataException("请选择至少一个目录或会话。");
                fileType = (SessionExportFormat)format.SelectedIndex;
                if (fileType != SessionExportFormat.SuperTerm && !chosen.Sessions.Any(profile => ExternalSessionExport.Supports(fileType, profile)))
                    throw new InvalidDataException("该格式无法导出所选的会话。");
                if (fileType == SessionExportFormat.SuperTerm && encrypt.IsChecked == true)
                {
                    if (!SessionArchive.ValidExportPassword(password.Text)) throw new InvalidDataException("请输入至少 3 个半角字符作为口令。");
                    secret = password.Text;
                    includePasswords = passwords.IsChecked == true;
                    includeKeys = keys.IsChecked == true;
                }
                selection = chosen;
                dialog.Close();
            }
            catch (Exception failure) { error.Text = failure.Message; }
        });
        await dialog.ShowDialog(this);
        if (selection == null) return;
        string file = "SuperTerm-sessions_" + TimeStamp() + "." + ExternalSessionExport.Extension(fileType);
        using var prepared = new MemoryStream();
        if (fileType == SessionExportFormat.SuperTerm) SessionArchive.Export(prepared, selection, secret, includePasswords, includeKeys);
        else ExternalSessionExport.Write(prepared, selection, fileType);
        prepared.Position = 0;
        await SaveFile("导出会话", file, output => prepared.CopyTo(output));
        
        SessionCatalog SelectedCatalog()
        {
            var emptyFolders = selected.Select(entry => entry.Value).OfType<string>();
            var ids = selected.Select(entry => entry.Value).OfType<SessionProfile>().Select(profile => profile.Id).ToHashSet();
            var profiles = source.Sessions.Where(item => ids.Contains(item.Id)).ToList();
            var needed = new HashSet<string>(SessionCatalog.FolderComparer);
            foreach (string path in profiles.Select(profile => profile.Folder).Concat(emptyFolders))
                for (string parent = path; !string.IsNullOrEmpty(parent); parent = SessionCatalog.Parent(parent)) needed.Add(parent);
            return new SessionCatalog { Folders = source.Folders.Where(needed.Contains).ToList(), Sessions = profiles,
                ManualFolderOrder = source.ManualFolderOrder, ManualSessionOrder = source.ManualSessionOrder };
        }
    });

    private sealed record SessionExportEntry(object Value)
    {
        public List<SessionExportEntry> Children { get; } = new();
    }
}
