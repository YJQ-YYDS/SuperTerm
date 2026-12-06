using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading;
using System.Windows.Forms;

namespace SuperTerm
{
    [DataContract]
    internal sealed class RecentConnection
    {
        [DataMember] public SessionProfile Profile;
        [DataMember] public DateTime ConnectedAtUtc;
        [DataMember(EmitDefaultValue = false)] public string Label;
        [DataMember(EmitDefaultValue = false)] public bool RdpLoginVerified;
        public bool IsRdpLaunch { get { return !Profile.IsSerial && Profile.Protocol == NetworkProtocol.Rdp && !RdpLoginVerified; } }
        public string DisplayName { get { return Label ?? Profile.Name; } }
    }

    internal sealed class RecentConnectionStore
    {
        private readonly string path;
        private readonly DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(RecentConnection[]));

        public RecentConnectionStore(string directory)
        {
            path = Path.Combine(directory, "recent-connections.json");
        }

        public RecentConnection[] Load()
        {
            try
            {
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    if (file.Length > 2 * 1024 * 1024) throw new InvalidDataException("最近连接记录异常。");
                    var entries = (RecentConnection[])serializer.ReadObject(file);
                    if (entries == null || entries.Any(item => item == null || item.Profile == null))
                        throw new InvalidDataException("最近连接记录异常。");
                    foreach (var item in entries)
                    {
                        item.Profile.Validate();
                        if (item.Label != null) ValidateName(item.Label);
                    }
                    return MostRecentSessions(entries);
                }
            }
            catch (FileNotFoundException) { return new RecentConnection[0]; }
            catch (DirectoryNotFoundException) { return new RecentConnection[0]; }
        }

        public void Record(SessionProfile profile)
        {
            Record(profile, false);
        }

        public void Record(SessionProfile profile, bool rdpLoginVerified)
        {
            var snapshot = profile.CopyWithoutCredentials();
            snapshot.Folder = null;
            snapshot.Validate();
            Update(entries =>
            {
                var previous = entries.Find(item => SameSession(item.Profile, snapshot));
                if (previous != null) entries.Remove(previous);
                entries.Add(new RecentConnection { Profile = snapshot, ConnectedAtUtc = DateTime.UtcNow,
                    Label = previous == null ? null : previous.Label, RdpLoginVerified = rdpLoginVerified });
            });
        }

        public void Rename(SessionProfile profile, string name)
        {
            ValidateName(name);
            Update(entries =>
            {
                var entry = entries.Find(item => SameSession(item.Profile, profile));
                if (entry == null) throw new InvalidDataException("这条连接记录已不存在。");
                entry.Label = name == entry.Profile.Name ? null : name;
            });
        }

        public void Remove(SessionProfile[] profiles)
        {
            Update(entries => entries.RemoveAll(item => profiles.Any(profile => SameSession(item.Profile, profile))));
        }

        public void Clear()
        {
            Update(entries => entries.Clear(), false);
        }

        private static void ValidateName(string name)
        {
            if (String.IsNullOrWhiteSpace(name) || name.Length > 120 || name.Any(Char.IsControl))
                throw new InvalidDataException("名称须包含 1 到 120 个有效字符。");
        }

        private void Update(Action<List<RecentConnection>> update, bool loadExisting = true)
        {
            using (var gate = new Mutex(false, @"Local\SuperTerm.RecentConnections"))
            {
                try
                {
                    if (!gate.WaitOne(TimeSpan.FromSeconds(1))) throw new IOException("最近连接记录正在写入。");
                }
                catch (AbandonedMutexException) { }
                try
                {
                    var entries = loadExisting ? Load().ToList() : new List<RecentConnection>();
                    update(entries);
                    ProfileStore.WriteAtomically(path, file => serializer.WriteObject(file, MostRecentSessions(entries)));
                }
                finally { gate.ReleaseMutex(); }
            }
        }

        private static RecentConnection[] MostRecentSessions(IEnumerable<RecentConnection> entries)
        {
            var recent = new List<RecentConnection>(AppPreferences.MaxRecentConnectionCount);
            foreach (var entry in entries.OrderByDescending(item => item.ConnectedAtUtc))
            {
                if (recent.Any(item => SameSession(item.Profile, entry.Profile))) continue;
                recent.Add(entry);
                if (recent.Count == AppPreferences.MaxRecentConnectionCount) break;
            }
            return recent.ToArray();
        }

        internal static bool SameSession(SessionProfile first, SessionProfile second)
        {
            if (first.IsSerial != second.IsSerial) return false;
            if (!first.IsSerial)
                return first.Protocol == second.Protocol && first.Port == second.Port &&
                    first.UsesAnonymousFtp == second.UsesAnonymousFtp && (first.UsesAnonymousFtp || first.User == second.User) &&
                    SameHost(first.Host, second.Host);

            var a = first.Serial;
            var b = second.Serial;
            return first.Name == second.Name && String.Equals(first.ComPort, second.ComPort, StringComparison.OrdinalIgnoreCase) &&
                a.Baud == b.Baud && a.DataBits == b.DataBits && a.Parity == b.Parity && a.StopBits == b.StopBits &&
                a.Flow == b.Flow && a.Dtr == b.Dtr && a.Rts == b.Rts && a.Echo == b.Echo && a.EnableIme == b.EnableIme &&
                a.EncodingName == b.EncodingName && a.Enter == b.Enter && a.SizeMode == b.SizeMode;
        }

        private static bool SameHost(string first, string second)
        {
            if (String.Equals(first, second, StringComparison.OrdinalIgnoreCase)) return true;
            IPAddress firstAddress, secondAddress;
            return IPAddress.TryParse(first, out firstAddress) && IPAddress.TryParse(second, out secondAddress) &&
                firstAddress.Equals(secondAddress);
        }
    }

    internal sealed partial class MainWindow
    {
        private readonly RecentConnectionStore recentConnections = new RecentConnectionStore(ProfileStore.DataDirectory);
        private readonly ThemeButton recent = Ui.Button("最近连接", ButtonKind.Quiet, Glyph.History);
        private int recentConnectionCount;
        private RecentConnectionsWindow recentWindow;

        private void ApplyRecentConnectionCount(int count)
        {
            recentConnectionCount = count;
            recent.Visible = count > 0;
        }

        private void RecordRecentConnection(SessionProfile profile, bool rdpLoginVerified = false)
        {
            if (profile == null || recentConnectionCount == 0) return;
            try { recentConnections.Record(profile, rdpLoginVerified); }
            catch (Exception error) { status.Text = "保存最近连接失败 · " + error.Message; }
        }

        private void ShowRecentConnections()
        {
            if (closing || recentConnectionCount == 0) return;
            try
            {
                if (recentWindow != null) { recentWindow.Activate(); return; }
                var dialog = new RecentConnectionsWindow(recentConnections, recentConnectionCount,
                    sessionIcons, FindSavedRecentSession, SaveRecentConnectionAs);
                dialog.FormClosed += delegate { recentWindow = null; };
                dialog.ShowNonModal(this, delegate
                {
                    if (!closing && dialog.Selection != null) OpenRecentConnection(dialog.Selection);
                });
                recentWindow = dialog;
            }
            catch (Exception error) { Warn(error.Message); }
        }

        private void OpenRecentConnection(SessionProfile profile)
        {
            if (profile.IsSerial)
            {
                foreach (var window in Application.OpenForms.OfType<MainWindow>())
                {
                    var existing = window.workspaces.Values.FirstOrDefault(workspace => workspace.Serial != null && !workspace.Closing &&
                        String.Equals(workspace.Serial.BusyPort, profile.ComPort, StringComparison.OrdinalIgnoreCase));
                    if (existing == null) continue;
                    window.Activate();
                    window.ActivateWorkspace(existing);
                    FocusWorkspace(existing);
                    return;
                }
            }
            var saved = FindSavedRecentSession(profile);
            OpenProfile(saved ?? profile, saved != null);
        }

        private SessionProfile FindSavedRecentSession(SessionProfile profile)
        {
            try
            {
                var matches = store.Load().Sessions.Where(item => RecentConnectionStore.SameSession(item, profile)).ToArray();
                var saved = matches.FirstOrDefault(item => item.Id == profile.Id);
                if (saved != null || profile.IsSerial) return saved;
                var matchingAuth = matches.Where(item => String.Equals(item.KeyPath ?? "", profile.KeyPath ?? "",
                    StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matchingAuth.Length == 1) return matchingAuth[0];
            }
            catch (Exception error) { status.Text = "读取已保存会话失败 · " + error.Message; }
            return null;
        }

        private void SaveRecentConnectionAs(IWin32Window owner, RecentConnection entry)
        {
            var saved = FindSavedRecentSession(entry.Profile);
            var copy = saved != null && saved.Id == entry.Profile.Id ? saved.Copy() : entry.Profile.CopyWithoutCredentials();
            copy.Id = Guid.NewGuid();
            copy.Name = entry.DisplayName;
            copy.Folder = SelectedFolder;
            Edit(copy, "会话另存为", owner, true);
        }
    }

    internal sealed class RecentConnectionsWindow : ThemeWindow
    {
        private readonly ListView list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
            MultiSelect = true, Scrollable = true, HideSelection = false, BorderStyle = BorderStyle.None, ShowItemToolTips = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable };
        private readonly TextBox search = new TextBox { AccessibleName = "搜索最近连接" };
        private readonly Label empty = Ui.Label("", Ui.Muted);
        private readonly ThemeButton connect = Ui.Button("连接", ButtonKind.Primary, Glyph.Connect);
        private readonly ThemeButton clear = Ui.Button("清空记录", ButtonKind.Secondary);
        private readonly RecentConnectionStore store;
        private readonly int displayCount;
        private readonly Func<SessionProfile, SessionProfile> findSaved;
        private readonly Action<IWin32Window, RecentConnection> saveAs;
        private ListViewItem[] allRows;
        public SessionProfile Selection { get; private set; }

        public RecentConnectionsWindow(RecentConnectionStore store, int displayCount, ImageList icons,
            Func<SessionProfile, SessionProfile> findSaved, Action<IWin32Window, RecentConnection> saveAs) : base(false)
        {
            this.store = store;
            this.displayCount = displayCount;
            this.findSaved = findSaved;
            this.saveAs = saveAs;
            Text = "最近连接";
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            ClientSize = new Size(748, 446);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(16, 0, 16, 13) };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 49));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));
            layout.Controls.Add(Caption(Text, false), 0, 0);
            var filter = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            filter.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 52));
            filter.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            SettingsWindow.AddRow(filter, 0, "搜索", new DialogField(search));
            layout.Controls.Add(filter, 0, 1);
            var frame = new ThemeFrame { Dock = DockStyle.Fill, Margin = new Padding(0, 2, 0, 3) };
            list.AccessibleName = "最近连接记录";
            list.SmallImageList = icons;
            list.Columns.Add("会话", 178);
            list.Columns.Add("协议", 78);
            list.Columns.Add("地址 / 串口", 260);
            list.Columns.Add("时间 / 状态", 174);
            list.ItemActivate += delegate { ConnectSelected(); };
            list.SelectedIndexChanged += delegate { connect.Enabled = list.SelectedItems.Count == 1; };
            list.MouseUp += delegate(object sender, MouseEventArgs e)
            {
                var row = list.GetItemAt(e.X, e.Y);
                if (e.Button == MouseButtons.Right && row != null) ShowRowMenu(row, e.Location);
            };
            list.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if ((e.KeyCode == Keys.Apps || (e.Shift && e.KeyCode == Keys.F10)) && list.FocusedItem != null)
                {
                    var row = list.FocusedItem;
                    e.SuppressKeyPress = true;
                    ShowRowMenu(row, new Point(row.Bounds.Left + 16, row.Bounds.Bottom));
                }
            };
            empty.AutoSize = false;
            empty.TextAlign = ContentAlignment.MiddleCenter;
            empty.Dock = DockStyle.Fill;
            frame.Controls.Add(list);
            frame.Controls.Add(empty);
            layout.Controls.Add(frame, 0, 2);
            var footer = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, FlowDirection = FlowDirection.RightToLeft };
            var close = Ui.Button("关闭", ButtonKind.Secondary);
            close.Size = new Size(80, 29);
            close.DialogResult = DialogResult.Cancel;
            connect.Size = new Size(86, 29);
            connect.Click += delegate { ConnectSelected(); };
            clear.Size = new Size(100, 29);
            clear.Click += delegate { ClearRecords(); };
            footer.Controls.Add(connect);
            footer.Controls.Add(close);
            footer.Controls.Add(clear);
            layout.Controls.Add(footer, 0, 3);
            Controls.Add(layout);
            CancelButton = close;
            AcceptButton = connect;
            search.TextChanged += delegate { RefreshRows(); };
            Load += delegate
            {
                var area = Screen.FromControl(Owner ?? this).WorkingArea;
                Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
            };
            Shown += delegate { RefreshRows(); search.Focus(); };
            Reload();
        }

        private void Reload()
        {
            allRows = store.Load().Take(displayCount).Select(entry =>
            {
                var profile = entry.Profile;
                string protocol = profile.IsSerial ? "Serial" : profile.ProtocolName;
                string endpoint = profile.IsSerial ? profile.ComPort + " · " + profile.Serial.Baud + " bps" :
                    MainWindow.SshEndpoint(profile);
                return new ListViewItem(new[] { entry.DisplayName, protocol, endpoint,
                    entry.ConnectedAtUtc.ToLocalTime().ToString("MM-dd HH:mm:ss") + (entry.IsRdpLaunch ? " · 已发起" : "") },
                    MainWindow.SessionIcon(profile))
                {
                    Tag = entry, ToolTipText = entry.DisplayName + " · " + protocol + " · " + endpoint
                };
            }).ToArray();
            RefreshRows();
        }

        private void RefreshRows()
        {
            string query = search.Text.Trim();
            var selected = list.SelectedItems.Cast<ListViewItem>()
                .Select(item => ((RecentConnection)item.Tag).Profile).ToArray();
            var visible = allRows.Where(item => item.SubItems.Cast<ListViewItem.ListViewSubItem>().Any(cell =>
                cell.Text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) ||
                (((RecentConnection)item.Tag).Profile.IsSerial && "Console".IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)).ToArray();
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                list.Items.AddRange(visible);
                for (int i = 0; i < visible.Length; i++)
                {
                    visible[i].BackColor = i % 2 == 0 ? list.BackColor : Ui.Shell;
                    var profile = ((RecentConnection)visible[i].Tag).Profile;
                    visible[i].Selected = selected.Any(item => RecentConnectionStore.SameSession(item, profile));
                }
                if (visible.Length != 0 && list.SelectedItems.Count == 0) visible[0].Selected = true;
            }
            finally { list.EndUpdate(); }
            empty.Text = allRows.Length == 0 ? "暂无连接记录" : "没有匹配的连接";
            empty.Visible = visible.Length == 0;
            list.Visible = visible.Length != 0;
            connect.Enabled = list.Visible && list.SelectedItems.Count == 1;
            if (connect.Enabled) list.SelectedItems[0].EnsureVisible();
            clear.Enabled = allRows.Length != 0;
        }

        private void ShowRowMenu(ListViewItem row, Point location)
        {
            if (!row.Selected)
            {
                list.SelectedItems.Clear();
                row.Selected = true;
            }
            var entries = list.SelectedItems.Cast<ListViewItem>().Select(item => (RecentConnection)item.Tag).ToArray();
            var menu = Ui.FieldMenu(false);
            if (entries.Length == 1)
            {
                var entry = entries[0];
                MainWindow.MenuItem(menu, "打开", ConnectSelected);
                MainWindow.MenuItem(menu, "重命名…", () => Rename(entry));
                MainWindow.MenuItem(menu, "另存为…", () => saveAs(this, entry));
                MainWindow.MenuItem(menu, "属性", delegate
                {
                    var profile = (findSaved(entry.Profile) ?? entry.Profile).Copy();
                    profile.Name = entry.DisplayName;
                    new ProfileDialog(profile, null, "会话属性", true).ShowNonModal(this);
                });
            }
            MainWindow.MenuItem(menu, entries.Length == 1 ? "删除记录…" : "删除所选记录…", () => DeleteRecords(entries));
            MainWindow.ShowMenu(menu, list, location);
        }

        private void Rename(RecentConnection entry)
        {
            var name = new TextBox { Text = entry.DisplayName, MaxLength = 120, AccessibleName = "连接记录名称" };
            var dialog = new FolderDialog("重命名", "输入最近连接列表中的显示名称。", new DialogField(name), "保存");
            {
                dialog.Shown += delegate { name.Focus(); name.SelectAll(); };
                dialog.Submit = delegate
                {
                    try { store.Rename(entry.Profile, name.Text.Trim()); return true; }
                    catch (Exception error) { dialog.ShowError(error.Message); return false; }
                };
                dialog.ShowNonModal(this, Reload);
            }
        }

        private void DeleteRecords(RecentConnection[] entries)
        {
            string question = entries.Length == 1 ? "删除连接记录「" + entries[0].DisplayName + "」？" :
                "删除选中的 " + entries.Length + " 条连接记录？";
            if (Confirm(question)) ChangeRecords(() => store.Remove(entries.Select(entry => entry.Profile).ToArray()));
        }

        private void ClearRecords()
        {
            if (Confirm("清空所有最近连接记录？")) ChangeRecords(store.Clear);
        }

        private bool Confirm(string question)
        {
            return MessageBox.Show(this, question, Text, MessageBoxButtons.YesNo,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        private void ChangeRecords(Action change)
        {
            try { change(); Reload(); }
            catch (Exception error) { MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        private void ConnectSelected()
        {
            if (list.SelectedItems.Count != 1) return;
            Selection = ((RecentConnection)list.SelectedItems[0].Tag).Profile;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
