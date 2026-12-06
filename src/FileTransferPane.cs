using System;
using System.Drawing;
using System.IO;
using System.Linq;
using CancellationToken = System.Threading.CancellationToken;
using CancellationTokenSource = System.Threading.CancellationTokenSource;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed partial class FileTransferPane : UserControl
    {
        private readonly RemoteFiles remote;
        private readonly RemoteFiles leftRemote;
        private readonly string endpoint;
        private readonly NetworkProtocol? fixedProtocol;
        private readonly TextBox address = new TextBox();
        private readonly TextBox localAddress = new TextBox();
        private readonly TextBox localFilter = new TextBox();
        private readonly TextBox remoteFilter = new TextBox();
        private readonly ListView files = MakeList("对端文件列表");
        private readonly ListView localList = MakeList("本地文件列表");
        private readonly ThemeButton upload = Ui.Button("上传到服务器", ButtonKind.Secondary, Glyph.Export);
        private readonly ThemeButton download = Ui.Button("下载到本地", ButtonKind.Secondary, Glyph.Import);
        private readonly Label status = Ui.Label("", Ui.Muted);
        private readonly Label localSummary = Ui.Label("", Ui.Muted);
        private readonly Label remoteSummary = Ui.Label("", Ui.Muted);
        private readonly ComboBox protocol = Ui.Choice("SFTP", "SCP");
        private readonly FlowLayoutPanel actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = true };
        private readonly ToolTip hints = new ToolTip();
        private readonly CancellationTokenSource browseCancellation = new CancellationTokenSource();
        private readonly CancellationToken browseToken;
        private Task cancelBrowse;
        private RemoteFile[] draggingRemote;
        private bool draggingFromLeft;
        private bool busy, closing, remoteConnected, everConnected;
        private string current, localDirectory, idleText = "";
        private int localBrowseGeneration;
        private int leftRemoteOperations;
        private ListViewItem[] localEntries = new ListViewItem[0];
        private ListViewItem[] remoteEntries = new ListViewItem[0];
        private readonly FileSort localSort = new FileSort(), remoteSort = new FileSort();
        private string localTotals = "", remoteTotals = "";
        private string leftDirectoryError, rightDirectoryError;
        private ImageList fileIcons;

        public FileTransferPane(SshAccess access, string endpoint)
            : this(new RemoteFiles(access, true), endpoint, null) { }

        public FileTransferPane(RemoteFiles remote, string endpoint, NetworkProtocol? fixedProtocol)
            : this(remote, endpoint, fixedProtocol, null, null) { }

        public FileTransferPane(RemoteFiles remote, string endpoint, NetworkProtocol? fixedProtocol,
            RemoteFiles leftRemote, string leftEndpoint)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            browseToken = browseCancellation.Token;
            this.remote = remote;
            this.leftRemote = leftRemote;
            this.endpoint = endpoint;
            this.fixedProtocol = fixedProtocol;
            Dock = DockStyle.Fill;
            BackColor = Ui.Shell;
            var frame = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(10, 3, 10, 4) };
            frame.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            frame.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
            frame.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            var layout = new TableLayoutPanel { ColumnCount = 1, RowCount = 3 };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var host = Ui.Label(endpoint, Ui.Muted);
            host.Dock = DockStyle.Fill;
            layout.Controls.Add(host, 0, 0);
            protocol.SelectedIndex = 0;
            protocol.Width = 88;
            if (!fixedProtocol.HasValue) actions.Controls.Add(protocol);
            upload.Click += async delegate { await UploadSelected(); };
            download.Click += async delegate { await DownloadSelected(); };
            if (leftRemote == null) AddAction("选择文件上传…", Glyph.Folder, async delegate { await PickUpload(); });
            else { upload.Text = "复制到右侧"; download.Text = "复制到左侧"; }
            layout.Controls.Add(actions, 0, 1);

            var sides = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty };
            sides.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            sides.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            sides.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            sides.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
            sides.Controls.Add(FileBrowser(leftRemote == null ? "本地" : "首台服务器 · " + leftEndpoint, localAddress, localList,
                () => BrowseLocal(localAddress.Text), BrowseLocalParent,
                () => BrowseLocal(localDirectory ?? (leftRemote == null ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : null)), false), 0, 0);
            var serverBrowser = FileBrowser("服务器", address, files,
                async () => await Browse(address.Text),
                async () => await Browse(current == null || current == "/" ? current : current + "/.."),
                async () => await Browse(current), true);
            sides.Controls.Add(serverBrowser, 1, 0);
            layout.Controls.Add(sides, 0, 2);
            var queue = BuildTransferQueue();
            var queueArea = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, Visible = false };
            var divider = new Panel { Dock = DockStyle.Top, Height = 8, BackColor = Ui.Panel,
                Cursor = Cursors.SizeNS, AccessibleName = "调整传输队列高度" };
            divider.Paint += delegate(object sender, PaintEventArgs e)
            {
                using (var pen = new Pen(Ui.Muted)) e.Graphics.DrawLine(pen, divider.Width / 2 - 15,
                    divider.Height / 2, divider.Width / 2 + 15, divider.Height / 2);
            };
            queueArea.Controls.Add(queue);
            queueArea.Controls.Add(divider);
            frame.Controls.Add(queueArea, 0, 1);
            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 151));
            status.AutoSize = false;
            status.Dock = DockStyle.Fill;
            status.AutoEllipsis = true;
            footer.Controls.Add(status, 0, 0);
            transferToggle.Dock = DockStyle.Fill;
            transferToggle.AccessibleName = "传输队列";
            footer.Controls.Add(transferToggle, 1, 0);
            frame.Controls.Add(footer, 0, 2);
            var viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
            viewport.Controls.Add(layout);
            frame.Controls.Add(viewport, 0, 0);
            Controls.Add(frame);
            bool stacked = false, layingOut = false;
            Action resizeViewport = delegate
            {
                if (layingOut) return;
                layingOut = true;
                try
                {
                    int browserWidth = MinimumBrowserWidth;
                    int toolbarWidth = Math.Max(browserWidth, viewport.Width - SystemInformation.VerticalScrollBarWidth);
                    layout.RowStyles[1].Height = Math.Max(Font.Height + 16,
                        actions.GetPreferredSize(new Size(toolbarWidth - actions.Margin.Horizontal, 0)).Height + actions.Margin.Vertical);
                    bool narrow = viewport.Width < browserWidth * 2 + layout.Padding.Horizontal + SystemInformation.VerticalScrollBarWidth;
                    if (narrow != stacked)
                    {
                        stacked = narrow;
                        sides.SuspendLayout();
                        sides.ColumnStyles[0].Width = stacked ? 100 : 50;
                        sides.ColumnStyles[1].Width = stacked ? 0 : 50;
                        sides.RowStyles[0].Height = stacked ? 50 : 100;
                        sides.RowStyles[1].SizeType = stacked ? SizeType.Percent : SizeType.Absolute;
                        sides.RowStyles[1].Height = stacked ? 50 : 0;
                        sides.SetCellPosition(serverBrowser, stacked ? new TableLayoutPanelCellPosition(0, 1) : new TableLayoutPanelCellPosition(1, 0));
                        sides.ResumeLayout(true);
                    }
                    int browserHeight = Math.Max(186, Font.Height * 11);
                    int minimumWidth = browserWidth + layout.Padding.Horizontal;
                    int minimumHeight = browserHeight * (stacked ? 2 : 1) +
                        (int)(layout.RowStyles[0].Height + layout.RowStyles[1].Height) + layout.Padding.Vertical;
                    int verticalScrollbar = SystemInformation.VerticalScrollBarWidth;
                    int horizontalScrollbar = SystemInformation.HorizontalScrollBarHeight;
                    bool needsVertical = minimumHeight > viewport.Height;
                    bool needsHorizontal = minimumWidth > viewport.Width - (needsVertical ? verticalScrollbar : 0);
                    if (needsHorizontal) needsVertical = minimumHeight > viewport.Height - horizontalScrollbar;
                    int width = Math.Max(minimumWidth, viewport.Width - (needsVertical ? verticalScrollbar : 0));
                    int height = Math.Max(minimumHeight, viewport.Height - (needsHorizontal ? horizontalScrollbar : 0));
                    int verticalOffset = -viewport.AutoScrollPosition.Y;
                    viewport.SuspendLayout();
                    viewport.AutoScrollPosition = Point.Empty;
                    try
                    {
                        layout.SetBounds(0, 0, width, height);
                        viewport.AutoScrollMinSize = new Size(minimumWidth, minimumHeight);
                    }
                    finally { viewport.ResumeLayout(true); }
                    viewport.PerformLayout();
                    viewport.AutoScrollPosition = new Point(0, verticalOffset);
                }
                finally { layingOut = false; }
            };
            viewport.SizeChanged += delegate { resizeViewport(); };
            viewport.HandleCreated += delegate { resizeViewport(); };
            int desiredQueueHeight = 0, dragY = 0, dragHeight = 0;
            Action resizeQueue = delegate
            {
                int target = desiredQueueHeight == 0 ? Math.Min(Math.Max(138, Font.Height * 8), Math.Max(56, Height / 2)) : desiredQueueHeight;
                int minimum = Math.Min(Math.Max(59, Font.Height * 4), Math.Max(0, Height / 2));
                int maximum = Math.Max(minimum, Height - Math.Max(120, Font.Height * 9));
                frame.RowStyles[1].Height = queueExpanded ? Math.Max(minimum, Math.Min(target, maximum)) : 0;
            };
            hints.SetToolTip(divider, "上下拖动可调整传输队列高度。双击恢复默认高度。");
            divider.MouseDown += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                dragY = Control.MousePosition.Y;
                dragHeight = (int)frame.RowStyles[1].Height;
                divider.Capture = true;
            };
            divider.MouseMove += delegate
            {
                if (!divider.Capture || (Control.MouseButtons & MouseButtons.Left) == 0) return;
                desiredQueueHeight = Math.Max(1, dragHeight + dragY - Control.MousePosition.Y);
                resizeQueue();
            };
            divider.MouseUp += delegate { divider.Capture = false; };
            divider.DoubleClick += delegate { desiredQueueHeight = 0; resizeQueue(); };
            SizeChanged += delegate { resizeQueue(); };
            transferToggle.Click += delegate
            {
                queueExpanded = !queueExpanded;
                resizeQueue();
                queueArea.Visible = queueExpanded;
                UpdateQueueButton();
            };
            resizeViewport();

            files.DragEnter += PreviewUpload;
            files.DragOver += PreviewUpload;
            files.DragLeave += delegate { EndDropPreview(); };
            files.DragDrop += async delegate(object sender, DragEventArgs e)
            {
                EndDropPreview();
                if (leftRemote != null)
                {
                    var entries = draggingFromLeft ? DroppedRemoteFiles(e) : null;
                    if (entries != null) await Relay(entries, true);
                    return;
                }
                var paths = DroppedLocalFiles(e);
                if (paths != null) await Upload(paths, true);
            };
            files.ItemDrag += delegate
            {
                var selection = RemoteSelection();
                if (selection.Length == 0) return;
                draggingRemote = selection;
                try { files.DoDragDrop(selection, DragDropEffects.Copy); }
                finally { draggingRemote = null; }
            };
            files.ItemActivate += async delegate
            {
                if (files.SelectedItems.Count == 0) return;
                var item = (RemoteFile)files.SelectedItems[0].Tag;
                if (item.Directory) await Browse(item.Path);
                else await DownloadSelected();
            };
            localList.ItemDrag += delegate
            {
                if (leftRemote != null)
                {
                    var selection = SelectedEntries(false);
                    if (selection.Length == 0) return;
                    draggingRemote = selection;
                    draggingFromLeft = true;
                    try { localList.DoDragDrop(selection, DragDropEffects.Copy); }
                    finally { draggingRemote = null; draggingFromLeft = false; }
                    return;
                }
                var paths = LocalSelection();
                if (paths.Length != 0) localList.DoDragDrop(new DataObject(DataFormats.FileDrop, paths), DragDropEffects.Copy);
            };
            localList.DragEnter += PreviewDownload;
            localList.DragOver += PreviewDownload;
            localList.DragLeave += delegate { EndDropPreview(); };
            localList.DragDrop += async delegate(object sender, DragEventArgs e)
            {
                EndDropPreview();
                var entries = draggingFromLeft ? null : DroppedRemoteFiles(e);
                if (entries != null) await Download(entries);
            };
            localList.ItemActivate += delegate
            {
                if (localList.SelectedItems.Count == 0) return;
                var item = (RemoteFile)localList.SelectedItems[0].Tag;
                if (item.Directory) BrowseLocal(item.Path);
            };
            localList.SelectedIndexChanged += delegate { TransferSelectionChanged(localList, files); };
            files.SelectedIndexChanged += delegate { TransferSelectionChanged(files, localList); };
            BindSort(localList, localSort);
            BindSort(files, remoteSort);
            if (leftRemote == null) BindFileMenu(localList, false);
            else BindLeftRemoteFileMenu();
            BindFileMenu(files, true);
            UpdateTransferButtons();
        }

        private NetworkProtocol SelectedProtocol
        {
            get { return fixedProtocol ?? (protocol.SelectedIndex == 1 ? NetworkProtocol.Scp : NetworkProtocol.Sftp); }
        }

        public bool IsBusy { get { return busy || leftRemoteOperations != 0; } }
        public Action ConnectionVerified { private get; set; }
        public event Action ConnectionEstablished;
        private int MinimumBrowserWidth { get { return Math.Max(280, 19 * Font.Height); } }
        public int MinimumSplitWidth { get { return MinimumBrowserWidth + 22 + SystemInformation.VerticalScrollBarWidth; } }
        public Control FileList { get { return files; } }
        public SessionTabState TabState
        {
            get
            {
                if (closing || (busy && !remoteConnected)) return SessionTabState.Busy;
                return remoteConnected ? SessionTabState.Ready : everConnected ? SessionTabState.Disconnected : SessionTabState.Idle;
            }
        }

        public string ConnectionDetails
        {
            get
            {
                string state = closing ? "正在关闭" : remoteConnected ? "已连接" : busy ? "正在连接" : everConnected ? "已断开" : "未连接";
                return SelectedProtocol.ToString().ToUpperInvariant() + "  ·  " + endpoint + "  ·  " + state;
            }
        }

        public async void LoadDirectory()
        {
            if (leftRemote == null) BrowseLocal(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            await Browse(null);
            if (leftRemote != null) BrowseLocal(null);
        }
        public bool CanLoadDroppedFiles { get { return !closing && !IsBusy && remoteConnected; } }
        public bool ShouldReconnectOnOpen { get { return !closing && !IsBusy && (!remoteConnected || rightDirectoryError != null); } }

        public void LoadDroppedFiles(string[] paths, string directory)
        {
            if (closing || busy) return;
            if (remoteConnected && remote.IsJumpUploadRoot(current))
            {
                Upload(paths, false, true);
                return;
            }

            if (localDirectory == null) BrowseLocal(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            Run("正在确认上传目录…", () => remote.ListUploadDestination(directory, browseToken),
                ApplyDirectory, error => ReportDirectoryError(true, error), () => Upload(paths, false, true));
        }

        private bool ConfirmQueuedOverwrite(string target, TransferJob job)
        {
            job.Cancellation.ThrowIfCancellationRequested();
            var answer = (DialogResult)Invoke(new Func<DialogResult>(() =>
            {
                if (closing || job.CancelRequested) return DialogResult.Cancel;
                return MessageBox.Show(this, endpoint + "\r\n" + target + "\r\n\r\n服务器上已有同名文件。是否覆盖？",
                    "上传文件", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            }));
            if (answer == DialogResult.Cancel) throw new OperationCanceledException();
            return answer == DialogResult.Yes;
        }

        public void Stop()
        {
            if (closing) return;
            closing = true;
            cancelBrowse = Task.Run(() => browseCancellation.Cancel());
            CancelActiveTransfer();
            EndWaitingTransfers("已取消");
            UpdateQueueButton();
            UpdateTransferButtons();
        }

        public async void Reconnect()
        {
            if (closing || IsBusy) return;
            remoteConnected = false;
            string directory = current;
            NetworkProtocol transport = SelectedProtocol;
            await Run("正在重新连接…", () =>
            {
                if (leftRemote != null) leftRemote.ReconnectSftp(browseToken);
                remote.ReconnectSftp(browseToken);
                return remote.List(directory, transport, browseToken);
            }, result =>
            {
                ApplyDirectory(result);
                if (leftRemote != null) BrowseLocal(localDirectory);
            }, error => ReportDirectoryError(true, error));
        }

        private static ListView MakeList(string name)
        {
            var list = new TransferListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
                HideSelection = false, MultiSelect = true, AllowDrop = true, BorderStyle = BorderStyle.None,
                AccessibleName = name, ShowItemToolTips = true, HeaderStyle = ColumnHeaderStyle.Clickable };
            list.Columns.Add("名称", 174);
            list.Columns.Add("类型", 94);
            list.Columns.Add("大小", 95, HorizontalAlignment.Right);
            list.SizeChanged += delegate
            {
                if (list.Width < 110) return;
                int available = list.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 3;
                var nameColumn = list.Columns[0];
                int width = Math.Max(38, available - list.Columns[1].Width - list.Columns[2].Width);
                if (nameColumn.Width != width) nameColumn.Width = width;
            };
            return list;
        }

        private sealed class TransferListView : ListView
        {
            public TransferListView()
            {
                DoubleBuffered = true;
            }
        }

        private Control FileBrowser(string title, TextBox path, ListView list, Action go, Action parent, Action reload, bool server)
        {
            var browser = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, BackColor = Ui.Panel,
                Margin = new Padding(2, 0, 2, 0), Padding = new Padding(4) };
            browser.RowStyles.Add(new RowStyle(SizeType.Absolute, 29));
            browser.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            browser.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            browser.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            browser.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            var label = Ui.Label(title, Ui.Ink);
            label.Dock = DockStyle.Fill;
            var heading = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty };
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var transferColumn = new ColumnStyle(SizeType.Absolute, 144);
            heading.ColumnStyles.Add(transferColumn);
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 71));
            heading.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            heading.Controls.Add(label, 0, 0);
            var transfer = server ? download : upload;
            transfer.Dock = DockStyle.Fill;
            transfer.Margin = new Padding(1, 0, 3, 0);
            heading.Controls.Add(transfer, 1, 0);
            Action fitTransfer = delegate
            {
                int textWidth = TextRenderer.MeasureText(transfer.Text, transfer.Font, new Size(32768, 32768),
                    Ui.TextFlags & ~TextFormatFlags.EndEllipsis).Width;
                transferColumn.Width = Math.Max(144, textWidth + 3 * transfer.Font.Height + transfer.Margin.Horizontal);
            };
            transfer.FontChanged += delegate { fitTransfer(); };
            transfer.HandleCreated += delegate { fitTransfer(); };
            var create = Ui.Button("新建", ButtonKind.Quiet, Glyph.Plus);
            create.AccessibleName = title + "新建";
            create.Dock = DockStyle.Fill;
            create.Margin = Padding.Empty;
            create.Click += delegate { ShowCreateMenu(create, server); };
            heading.Controls.Add(create, 2, 0);
            browser.Controls.Add(heading, 0, 0);
            var location = new ThemeChromeTable { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1,
                Margin = Padding.Empty, BufferChildWindows = true, UseGlassTint = false };
            location.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            location.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            location.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 38));
            location.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 32));
            location.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 46));
            path.AccessibleName = title + "目录";
            path.KeyDown += delegate(object sender, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; go(); } };
            location.Controls.Add(new DialogField(path), 0, 0);
            var up = Ui.Button("", ButtonKind.Quiet, Glyph.ChevronUp);
            up.AccessibleName = title + "上一级";
            up.Dock = DockStyle.Fill;
            up.Click += delegate { parent(); };
            location.Controls.Add(up, 1, 0);
            var refresh = Ui.Button("", ButtonKind.Quiet, Glyph.Refresh);
            refresh.AccessibleName = "刷新" + title + "目录";
            refresh.Dock = DockStyle.Fill;
            refresh.Margin = new Padding(1, 3, 1, 3);
            refresh.Click += delegate { reload(); };
            hints.SetToolTip(refresh, refresh.AccessibleName);
            location.Controls.Add(refresh, 2, 0);
            var open = Ui.Button("转到", ButtonKind.Quiet);
            open.Dock = DockStyle.Fill;
            open.Click += delegate { go(); };
            location.Controls.Add(open, 3, 0);
            browser.Controls.Add(location, 0, 1);
            var search = new ThemeChromeTable { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1,
                Margin = Padding.Empty, BufferChildWindows = true, UseGlassTint = false };
            search.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 42));
            search.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            search.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 28));
            search.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var searchLabel = Ui.Label("筛选", Ui.Muted);
            searchLabel.Dock = DockStyle.Fill;
            search.Controls.Add(searchLabel, 0, 0);
            var filter = server ? remoteFilter : localFilter;
            filter.AccessibleName = "筛选" + title + "文件";
            filter.AccessibleDescription = "按当前目录的文件名或目录名筛选";
            search.Controls.Add(new DialogField(filter) { Height = 29 }, 1, 0);
            var clear = Ui.Button("", ButtonKind.Quiet, Glyph.Close);
            clear.AccessibleName = "清除" + title + "筛选";
            clear.Dock = DockStyle.Fill;
            clear.Margin = new Padding(0, 2, 0, 2);
            clear.Enabled = false;
            clear.Click += delegate { filter.Clear(); filter.Focus(); };
            hints.SetToolTip(clear, clear.AccessibleName);
            search.Controls.Add(clear, 2, 0);
            filter.TextChanged += delegate
            {
                clear.Enabled = filter.TextLength > 0;
                ApplyFilter(list);
            };
            filter.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape && filter.TextLength > 0)
                {
                    filter.Clear();
                    e.SuppressKeyPress = true;
                }
            };
            browser.Controls.Add(search, 0, 2);
            browser.Controls.Add(list, 0, 3);
            var summary = server ? remoteSummary : localSummary;
            summary.AccessibleName = title + "目录统计";
            summary.AutoSize = false;
            summary.AutoEllipsis = true;
            summary.Dock = DockStyle.Fill;
            browser.Controls.Add(summary, 0, 4);
            return browser;
        }

        private void ShowCreateMenu(Control anchor, bool server)
        {
            if (closing || (server ? busy || current == null : localDirectory == null)) return;
            var menu = Ui.FieldMenu(false);
            var file = new ToolStripMenuItem("空文件…");
            var folder = new ToolStripMenuItem("目录…");
            file.Click += async delegate { await CreateEntry(server, false); };
            folder.Click += async delegate { await CreateEntry(server, true); };
            menu.Items.AddRange(new ToolStripItem[] { file, folder });
            menu.Closed += delegate
            {
                if (IsHandleCreated && !IsDisposed) BeginInvoke(new Action(menu.Dispose));
                else menu.Dispose();
            };
            menu.Show(anchor, new Point(0, anchor.Height));
        }

        private async Task CreateEntry(bool server, bool folder)
        {
            string destination = server ? current : localDirectory;
            if (closing || destination == null || (server && busy)) return;
            string entry = folder ? "目录" : "空文件";
            using (var name = new TextBox { MaxLength = 255, AccessibleName = entry + "名称" })
            using (var prompt = new FolderDialog("新建" + entry, destination, new DialogField(name), "创建"))
            {
                prompt.Shown += delegate { name.Focus(); };
                prompt.Submit = () => ValidateEntryName(name.Text, server || leftRemote != null, prompt);
                if (prompt.ShowDialog(this) != DialogResult.OK || closing) return;
                if (server)
                {
                    var transport = SelectedProtocol;
                    string entryName = name.Text;
                    await Run("正在新建" + entry + "…", delegate
                    {
                        remote.CreateEntry(destination, entryName, folder, transport);
                        return remote.List(destination, transport);
                    }, entries =>
                    {
                        ApplyDirectory(entries);
                        status.Text = "已创建" + entry;
                    });
                }
                else if (leftRemote != null)
                {
                    string entryName = name.Text;
                    QueueLeftRemote(() =>
                    {
                        browseToken.ThrowIfCancellationRequested();
                        leftRemote.CreateEntry(destination, entryName, folder, NetworkProtocol.Sftp);
                        return true;
                    }, (created, error) =>
                    {
                        if (closing) return;
                        if (error != null) ShowError(error);
                        else if (localDirectory == destination) BrowseLocal(destination);
                    });
                }
                else
                {
                    string path = Path.Combine(destination, name.Text);
                    Queue(delegate
                    {
                        if (folder)
                        {
                            if (Directory.Exists(path) || File.Exists(path)) throw new IOException("当前目录已有同名文件或目录。");
                            Directory.CreateDirectory(path);
                        }
                        else using (new FileStream(path, FileMode.CreateNew, FileAccess.Write)) { }
                        return path;
                    }, (created, error) =>
                    {
                        if (closing) return;
                        if (error != null) { ShowError(error); return; }
                        if (localDirectory == destination) BrowseLocal(destination);
                    });
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                remote.CloseSftp();
                if (leftRemote != null) leftRemote.CloseSftp();
                if (cancelBrowse == null) browseCancellation.Dispose();
                else cancelBrowse.ContinueWith(task => browseCancellation.Dispose(), TaskScheduler.Default);
                hints.Dispose();
                transferTimer.Dispose();
            }
            base.Dispose(disposing);
            if (disposing && fileIcons != null) fileIcons.Dispose();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (fileIcons == null)
            {
                using (var graphics = CreateGraphics()) fileIcons = TransferFileIcons.Create(graphics.DpiX / 96F);
                files.SmallImageList = localList.SmallImageList = fileIcons;
            }
        }

        private void BrowseLocal(string directory)
        {
            if (closing || (leftRemote == null && String.IsNullOrWhiteSpace(directory))) return;
            int generation = ++localBrowseGeneration;
            if (leftRemote != null)
            {
                QueueLeftRemote(() => leftRemote.List(directory, NetworkProtocol.Sftp, browseToken), (result, error) =>
                {
                    if (closing || generation != localBrowseGeneration) return;
                    if (error != null) { ReportDirectoryError(false, error); return; }
                    leftDirectoryError = null;
                    localDirectory = localAddress.Text = result.Path;
                    ReplaceItems(localList, result.Files.Select(MakeFileItem).ToArray());
                    UpdateTransferButtons();
                });
                return;
            }
            Queue(delegate
            {
                directory = Path.GetFullPath(directory);
                return new DirectoryInfo(directory).EnumerateFileSystemInfos()
                    .Select(FromLocal).ToArray();
            }, (entries, error) =>
            {
                if (closing || generation != localBrowseGeneration) return;
                if (error != null) { ShowError(error); return; }
                localDirectory = localAddress.Text = directory;
                ReplaceItems(localList, entries.Select(MakeFileItem).ToArray());
            });
        }

        private static RemoteFile FromLocal(FileSystemInfo file)
        {
            bool directory = file is DirectoryInfo;
            long length = -1;
            if (!directory)
            {
                try { length = ((FileInfo)file).Length; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return new RemoteFile(file.Name, file.FullName, directory, length, false)
            { Modified = file.LastWriteTime, Attributes = file.Attributes.ToString() };
        }

        private static ListViewItem MakeFileItem(RemoteFile file)
        {
            string size = file.Directory ? "" : file.Length < 0 ? "—" : FormatSize(file.Length);
            return new ListViewItem(new[] { file.Name, file.Type, size })
            { ImageIndex = TransferFileIcons.ForFile(file), Tag = file, ToolTipText = file.Name + "\r\n" + file.Type +
                (file.Directory || file.Length < 0 ? "" : " · " + file.Length.ToString("N0") + " 字节") };
        }

        private static string FormatSize(double length)
        {
            string[] units = { "B", "KiB", "MiB", "GiB", "TiB", "PiB", "EiB" };
            double amount = length;
            int unit = 0;
            while (amount >= 1024 && unit < units.Length - 1) { amount /= 1024; unit++; }
            return amount.ToString(unit == 0 ? "N0" : "0.##") + " " + units[unit];
        }

        private void BindSort(ListView list, FileSort sort)
        {
            string[] labels = { "名称", "类型", "大小" };
            Action refresh = delegate
            {
                for (int i = 0; i < labels.Length; i++)
                    list.Columns[i].Text = labels[i] + (sort.Column == i ? sort.Descending ? " ▾" : " ▴" : "");
            };
            list.ColumnClick += delegate(object sender, ColumnClickEventArgs e)
            {
                sort.Descending = sort.Column == e.Column && !sort.Descending;
                sort.Column = e.Column;
                refresh();
                ReplaceItems(list, list == localList ? localEntries : remoteEntries);
            };
            refresh();
        }

        private sealed class FileSort
        {
            public int Column;
            public bool Descending;

            public int Compare(ListViewItem first, ListViewItem second)
            {
                var a = (RemoteFile)first.Tag;
                var b = (RemoteFile)second.Tag;
                // Keep directories browsable and unknown sizes at the bottom of the file group.
                int result = b.Directory.CompareTo(a.Directory);
                if (result != 0) return result;
                if (Column == 2 && !a.Directory)
                {
                    result = (a.Length < 0).CompareTo(b.Length < 0);
                    if (result != 0) return result;
                    result = a.Length.CompareTo(b.Length);
                }
                else if (Column == 1) result = StringComparer.CurrentCulture.Compare(a.Type, b.Type);
                if (result == 0) result = StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
                if (result == 0) result = StringComparer.Ordinal.Compare(a.Name, b.Name);
                return Descending ? -result : result;
            }
        }

        private void BrowseLocalParent()
        {
            if (localDirectory == null) return;
            if (leftRemote != null)
            {
                if (localDirectory != "/") BrowseLocal(localDirectory + "/..");
                return;
            }
            var parent = Directory.GetParent(localDirectory);
            if (parent != null) BrowseLocal(parent.FullName);
        }

        private void ReplaceItems(ListView list, ListViewItem[] entries)
        {
            Array.Sort(entries, (list == localList ? localSort : remoteSort).Compare);
            var totals = Summarize(entries);
            if (list == localList) { localEntries = entries; localTotals = totals; }
            else { remoteEntries = entries; remoteTotals = totals; }
            ApplyFilter(list);
        }

        private void ApplyFilter(ListView list)
        {
            var entries = list == localList ? localEntries : remoteEntries;
            string query = (list == localList ? localFilter.Text : remoteFilter.Text).Trim();
            var visible = query.Length == 0 ? entries :
                entries.Where(item => item.Text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0).ToArray();
            var selected = list.SelectedItems.Cast<ListViewItem>().Select(item => item.Text).ToArray();
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                for (int i = 0; i < visible.Length; i++) visible[i].BackColor = i % 2 == 0 ? list.BackColor : Ui.Shell;
                list.Items.AddRange(visible);
                foreach (var item in visible)
                    if (selected.Contains(item.Text)) item.Selected = true;
            }
            finally { list.EndUpdate(); }
            UpdateDirectorySummary(list);
            UpdateTransferButtons();
        }

        private void TransferSelectionChanged(ListView source, ListView other)
        {
            if (source.SelectedItems.Count > 0 && other.SelectedItems.Count > 0) other.SelectedItems.Clear();
            UpdateDirectorySummary(source);
            UpdateTransferButtons();
        }

        private static string Summarize(System.Collections.Generic.IEnumerable<ListViewItem> rows)
        {
            int files = 0, folders = 0, unknown = 0;
            double bytes = 0;
            foreach (var row in rows)
            {
                var entry = (RemoteFile)row.Tag;
                if (entry.Directory) { folders++; continue; }
                files++;
                if (entry.Length >= 0) bytes += entry.Length;
                else unknown++;
            }
            return files + " 个文件 · " + folders + " 个目录 · " + FormatSize(bytes) +
                (unknown == 0 ? "" : "（" + unknown + " 个大小未知）");
        }

        private void UpdateDirectorySummary(ListView list)
        {
            bool local = list == localList;
            var summary = local ? localSummary : remoteSummary;
            string error = local ? leftDirectoryError : rightDirectoryError;
            summary.ForeColor = error == null ? Ui.Muted : Ui.Red;
            if (error != null)
            {
                summary.Text = error;
                hints.SetToolTip(summary, error);
                return;
            }
            string total = local ? localTotals : remoteTotals;
            int count = local ? localEntries.Length : remoteEntries.Length;
            string visible = list.Items.Count == count ? "" : " · 显示 " + list.Items.Count + " 项";
            string selection = list.SelectedItems.Count == 0 ? "" : " · 已选 " + Summarize(list.SelectedItems.Cast<ListViewItem>());
            summary.Text = total + visible + selection;
            hints.SetToolTip(summary, selection.Length == 0 ? total + visible : total + visible + "\r\n" + selection.TrimStart(' ', '·'));
        }

        private void UpdateTransferButtons()
        {
            bool ready = !closing && remoteConnected && current != null && localDirectory != null;
            upload.Enabled = ready && localList.SelectedItems.Count != 0;
            download.Enabled = ready && files.SelectedItems.Count != 0;
        }

        private void AddAction(string text, Glyph glyph, EventHandler action)
        {
            var button = Ui.Button(text, ButtonKind.Quiet, glyph);
            button.Size = new Size(130, 28);
            Action fit = delegate
            {
                if (!button.IsHandleCreated) return;
                using (var graphics = button.CreateGraphics())
                {
                    Size needed = button.ContentSize(graphics);
                    button.Size = new Size(Math.Max(button.Width, needed.Width), Math.Max(button.Height, needed.Height));
                }
            };
            button.HandleCreated += delegate { fit(); };
            button.FontChanged += delegate { fit(); };
            button.Click += action;
            actions.Controls.Add(button);
        }

        private string[] LocalSelection()
        {
            return localList.SelectedItems.Cast<ListViewItem>().Select(item => ((RemoteFile)item.Tag).Path).ToArray();
        }

        private RemoteFile[] RemoteSelection()
        {
            return files.SelectedItems.Cast<ListViewItem>().Select(item => (RemoteFile)item.Tag).ToArray();
        }

        private string[] DroppedLocalFiles(DragEventArgs e)
        {
            if (!CanTransfer(e) || current == null) return null;
            return e.Data.GetData(DataFormats.FileDrop, false) as string[];
        }

        private RemoteFile[] DroppedRemoteFiles(DragEventArgs e)
        {
            if (!CanTransfer(e) || localDirectory == null || draggingRemote == null) return null;
            return ReferenceEquals(e.Data.GetData(typeof(RemoteFile[])), draggingRemote) ? draggingRemote : null;
        }

        private bool CanTransfer(DragEventArgs e)
        {
            return !closing && remoteConnected && (e.AllowedEffect & DragDropEffects.Copy) != 0 && e.Data != null;
        }

        private void PreviewUpload(object sender, DragEventArgs e)
        {
            if (leftRemote != null)
            {
                var entries = draggingFromLeft ? DroppedRemoteFiles(e) : null;
                PreviewDrop(e, entries != null && entries.Length != 0, "松开鼠标，复制到 " + current);
                return;
            }
            var paths = DroppedLocalFiles(e);
            PreviewDrop(e, paths != null && paths.Length != 0, "松开鼠标，上传到 " + current);
        }

        private void PreviewDownload(object sender, DragEventArgs e)
        {
            var entries = draggingFromLeft ? null : DroppedRemoteFiles(e);
            PreviewDrop(e, entries != null && entries.Length != 0,
                (leftRemote == null ? "松开鼠标，下载到 " : "松开鼠标，复制到 ") + localDirectory);
        }

        private void PreviewDrop(DragEventArgs e, bool accepted, string message)
        {
            e.Effect = accepted ? DragDropEffects.Copy : DragDropEffects.None;
            if (accepted) status.Text = message;
        }

        private void EndDropPreview()
        {
            if (activeTransfer != null) status.Text = "正在传输文件…";
            else if (!busy) status.Text = idleText;
        }

        private Task Browse(string directory)
        {
            if (closing) return Task.FromResult(0);
            if (transferQueueRunning)
            {
                deferredDirectory = directory;
                deferredBrowse = true;
                status.ForeColor = Ui.Muted;
                status.Text = "传输结束后转到 " + (directory ?? "服务器目录");
                return Task.FromResult(0);
            }
            if (busy)
            {
                status.Text = "服务器正在处理其他操作，请稍后重试。";
                return Task.FromResult(0);
            }
            var transport = SelectedProtocol;
            return Run("正在读取服务器目录…", () => remote.List(directory, transport, browseToken), ApplyDirectory,
                error => ReportDirectoryError(true, error));
        }

        private void ApplyDirectory(RemoteDirectory entries)
        {
            bool established = !remoteConnected;
            everConnected = remoteConnected = true;
            rightDirectoryError = null;
            current = address.Text = entries.Path;
            ReplaceItems(files, entries.Files.Select(MakeFileItem).ToArray());
            status.Text = "";
            var connected = ConnectionVerified;
            ConnectionVerified = null;
            if (connected != null) connected();
            if (established && ConnectionEstablished != null) ConnectionEstablished();
        }

        private Task UploadSelected()
        {
            if (leftRemote != null) return Relay(SelectedEntries(false), true);
            var paths = LocalSelection();
            if (paths.Length == 0) { status.Text = "请先选择本地文件。"; return Task.FromResult(0); }
            return Upload(paths, true);
        }

        private async Task PickUpload()
        {
            if (closing || !remoteConnected || current == null) return;
            using (var dialog = new OpenFileDialog { Multiselect = true, CheckFileExists = true, RestoreDirectory = true })
                if (dialog.ShowDialog(this) == DialogResult.OK) await Upload(dialog.FileNames);
        }

        private Task Upload(string[] selected)
        {
            return Upload(selected, false);
        }

        private Task Upload(string[] selected, bool includeFolders)
        {
            return Upload(selected, includeFolders, remote.IsJumpServer);
        }

        private Task Upload(string[] selected, bool includeFolders, bool confirmOverwrite)
        {
            if (closing || !remoteConnected || current == null || selected.Length == 0) return Task.FromResult(0);
            var transport = SelectedProtocol;
            string destination = current;
            if (selected.Select(Path.GetFileName).Distinct(transport == NetworkProtocol.Ftp ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).Count() != selected.Length)
            {
                ShowError(new IOException("这批文件含有重名文件，请分开上传。"));
                return Task.FromResult(0);
            }
            return EnqueueTransfers(selected.Select(path => new TransferJob(true, Path.GetFileName(path), path,
                RemoteFiles.Join(destination, Path.GetFileName(path)), -1, job =>
                {
                    if (includeFolders && Directory.Exists(path)) UploadFolder(path, destination, transport, job);
                    else
                    {
                        if (!File.Exists(path)) throw new IOException("请选择可读取的本地文件。");
                        if (transport == NetworkProtocol.Sftp && confirmOverwrite)
                            job.SkippedFile = !remote.UploadSftpFile(path, destination, job.FileProgress(), job.Cancellation,
                                target => ConfirmQueuedOverwrite(target, job));
                        else remote.Upload(new[] { path }, destination, transport, job.FileProgress(), job.Cancellation);
                    }
                })).ToArray());
        }

        private Task DownloadSelected()
        {
            var entries = RemoteSelection();
            if (entries.Length == 0) { status.Text = "请先选择服务器文件。"; return Task.FromResult(0); }
            return Download(entries);
        }

        private Task Download(RemoteFile[] selected)
        {
            if (leftRemote != null) return Relay(selected, false);
            if (closing || !remoteConnected || localDirectory == null || selected.Length == 0) return Task.FromResult(0);
            var transport = SelectedProtocol;
            string folder = localDirectory;
            string[] paths;
            try
            {
                paths = selected.Select(item => Path.Combine(folder, SafeFileName(item.Name))).ToArray();
                if (paths.Distinct(StringComparer.OrdinalIgnoreCase).Count() != paths.Length)
                    throw new IOException("本地文件名有冲突，请分开下载。");
            }
            catch (Exception error) { ShowError(error); return Task.FromResult(0); }
            var overwrite = paths.Where(path => File.Exists(LocalDownloadPath(path))).ToArray();
            if (overwrite.Length != 0 && MessageBox.Show(this, "本地目录已有同名文件，是否覆盖？", "文件下载",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                status.ForeColor = Ui.Muted;
                status.Text = idleText = "已取消下载。";
                return Task.FromResult(0);
            }
            return EnqueueTransfers(selected.Select((entry, index) => new TransferJob(false, entry.Name, entry.Path,
                paths[index], entry.Directory ? -1 : entry.Length, job =>
            {
                if (entry.Directory) DownloadFolder(entry, paths[index], transport, job);
                else
                {
                    string local = LocalDownloadPath(paths[index]), temp = LocalDownloadTemporaryPath(folder);
                    try
                    {
                        using (var output = new FileStream(temp, FileMode.CreateNew))
                        {
                            var progress = job.FileProgress();
                            remote.Download(entry.Path, output, transport, progress, job.Cancellation);
                            progress(output.Length, output.Length);
                        }
                        job.Cancellation.ThrowIfCancellationRequested();
                        if (overwrite.Contains(paths[index]) && File.Exists(local)) File.Replace(temp, local, null);
                        else File.Move(temp, local);
                    }
                    finally { if (File.Exists(temp)) File.Delete(temp); }
                }
            })).ToArray());
        }

        private Task Run<T>(string message, Func<T> action, Action<T> completed, Action<Exception> failed = null,
            Action afterSuccess = null)
        {
            if (busy || closing) return Task.FromResult(0);
            busy = true;
            UpdateTransferButtons();
            actions.Enabled = files.Enabled = address.Enabled = false;
            status.ForeColor = Ui.Muted;
            status.Text = message;
            var done = new TaskCompletionSource<int>();
            Queue(action, (result, error) =>
            {
                try
                {
                    if (closing) return;
                    if (error != null)
                    {
                        if (IsConnectionFailure(error)) remoteConnected = false;
                        if (failed == null) ShowError(error);
                        else failed(error);
                    }
                    else completed(result);
                }
                finally
                {
                    idleText = status.Text;
                    actions.Enabled = files.Enabled = address.Enabled = !closing;
                    busy = false;
                    UpdateTransferButtons();
                    if (remoteConnected) StartTransferQueue();
                    else EndWaitingTransfers(closing ? "已取消" : "连接中断");
                    UpdateQueueButton();
                    done.SetResult(0);
                }
                if (error == null && !closing && afterSuccess != null) afterSuccess();
            });
            return done.Task;
        }

        private void Queue<T>(Func<T> action, Action<T, Exception> completed)
        {
            Task.Run(delegate
            {
                T result = default(T);
                Exception error = null;
                try { result = action(); }
                catch (Exception ex) { error = ex; }
                try { BeginInvoke(new Action(delegate { if (!IsDisposed) completed(result, error); })); }
                catch (InvalidOperationException) { if (!IsDisposed && !Disposing) throw; }
            });
        }

        private void ShowError(Exception error)
        {
            status.ForeColor = Ui.Red;
            status.Text = idleText = error.Message;
        }

        private void ReportDirectoryError(bool server, Exception error)
        {
            string side = server ? (leftRemote != null ? "目标服务器" : endpoint) : "首台服务器";
            string message = side + "目录读取失败 · " + error.Message;
            if (server) rightDirectoryError = message;
            else leftDirectoryError = message;
            UpdateDirectorySummary(server ? files : localList);
            ShowError(new IOException(message, error));
        }

        private static string LocalDownloadTemporaryPath(string directory)
        {
            return LocalDownloadPath(Path.Combine(directory, ".superterm-" + Guid.NewGuid().ToString("N") + ".part"));
        }

        private static string LocalDownloadPath(string path)
        {
            if (path.Length < 248 || path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
            return path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path.Substring(2) : @"\\?\" + path;
        }

        private static string SafeFileName(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            string safe = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).TrimEnd('.', ' ');
            if (String.IsNullOrWhiteSpace(safe)) throw new IOException("服务器文件名无法在 Windows 中使用。");
            return safe;
        }
    }
}
