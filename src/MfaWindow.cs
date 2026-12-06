using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using ZXing;

namespace SuperTerm
{
    internal sealed partial class MainWindow
    {
        private void ShowMfa(Control anchor)
        {
            if (closing) return;
            var existing = OwnedForms.OfType<MfaWindow>().FirstOrDefault();
            if (existing != null) { existing.Close(); return; }
            var window = new MfaWindow(new MfaStore(ProfileStore.DataDirectory));
            window.StartPosition = FormStartPosition.Manual;
            EventHandler position = delegate { if (!anchor.IsDisposed) window.PositionBelow(anchor); };
            LocationChanged += position;
            SizeChanged += position;
            window.Shown += position;
            window.Disposed += delegate { LocationChanged -= position; SizeChanged -= position; };
            position(this, EventArgs.Empty);
            window.Show(this);
        }
    }

    internal sealed class MfaWindow : ThemeWindow
    {
        private const string BackupFilter = "SuperTerm MFA 加密备份 (*.stmfa)|*.stmfa";
        private const int VisibleAccountLimit = 3;
        private readonly MfaStore store;
        private readonly TableLayoutPanel layout;
        private readonly Panel cardViewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Ui.Panel, Margin = Padding.Empty };
        private readonly TableLayoutPanel cards = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Padding = new Padding(8, 7, 8, 0) };
        private readonly ToolTip tips = new ToolTip();
        private readonly ToolTip actionTips = new ToolTip();
        private readonly Font codeFont = new Font("Consolas", 24F, FontStyle.Regular);
        private readonly Timer update = new Timer { Interval = 250 };
        private readonly Label status = Ui.Label("", Ui.Muted);
        private readonly FlowLayoutPanel actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        private MfaAccount[] accounts = new MfaAccount[0];
        private long lastSecond = -1;
        private int preferredHeight;
        private Control popupAnchor;
        private bool busy;

        public MfaWindow(MfaStore store) : base(false)
        {
            this.store = store;
            Text = "MFA 验证器";
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            ClientSize = new Size(278, 125);
            layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(9, 0, 9, 7) };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 31));
            layout.Controls.Add(Caption(Text, false), 0, 0);
            AddAction("添加", "添加账号", Glyph.Plus, AddAccount);
            AddAction("导入", "导入备份", Glyph.Import, async () => await ImportBackup());
            AddAction("导出", "导出备份", Glyph.Export, async () => await ExportBackup());
            layout.Controls.Add(actions, 0, 1);
            cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            cardViewport.Controls.Add(cards);
            layout.Controls.Add(cardViewport, 0, 2);
            status.Dock = DockStyle.Fill;
            status.TextAlign = ContentAlignment.MiddleLeft;
            layout.Controls.Add(status, 0, 3);
            Controls.Add(layout);
            update.Tick += delegate { RefreshCodes(); };
            Load += delegate
            {
                preferredHeight = Height;
                using (var graphics = actions.CreateGraphics())
                {
                    foreach (ThemeButton button in actions.Controls)
                        button.Width = button.ContentSize(graphics).Width;
                }
                int minimumWidth = layout.Padding.Horizontal + actions.Margin.Horizontal +
                    actions.Controls.Cast<Control>().Sum(button => button.Width + button.Margin.Horizontal);
                if (ClientSize.Width < minimumWidth) ClientSize = new Size(minimumWidth, ClientSize.Height);
            };
            Shown += delegate
            {
                try { Reload(); update.Start(); }
                catch (Exception error) { ReportError(error); }
            };
        }

        public void PositionBelow(Control anchor)
        {
            popupAnchor = anchor;
            var button = anchor.RectangleToScreen(anchor.ClientRectangle);
            var area = Screen.FromRectangle(button).WorkingArea;
            int height = Math.Min(preferredHeight == 0 ? Height : preferredHeight, area.Height);
            int x = Math.Max(area.Left, Math.Min(area.Right - Width, button.Right - Width));
            int y = button.Bottom + 4;
            if (y + height > area.Bottom)
                y = button.Top - height - 4 >= area.Top ? button.Top - height - 4 : area.Bottom - height;
            SetBounds(x, y, Width, height);
        }

        private void AddAction(string text, string description, Glyph icon, Action action)
        {
            var button = Ui.Button(text, ButtonKind.Secondary, icon);
            button.Size = new Size(69, 28);
            button.AccessibleName = description;
            actionTips.SetToolTip(button, description);
            button.Click += delegate { action(); };
            actions.Controls.Add(button);
        }

        private void Reload()
        {
            var loaded = store.Load();
            cards.SuspendLayout();
            try
            {
                tips.RemoveAll();
                foreach (Control old in cards.Controls.Cast<Control>().ToArray()) old.Dispose();
                cards.RowStyles.Clear();
                cards.RowCount = 0;
                MfaStore.Clear(accounts);
                accounts = loaded;
                foreach (var account in accounts)
                {
                    var card = new MfaCodeCard(account, codeFont, tips, () => CopyCode(account),
                        () => ShowQr(account), () => DeleteAccount(account));
                    int row = cards.RowCount++;
                    cards.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                    cards.Controls.Add(card, 0, row);
                }
                lastSecond = -1;
                RefreshCodes();
            }
            finally { cards.ResumeLayout(true); }
            FitAccountList();
            status.Text = accounts.Length == 0 ? "点击「添加账号」导入二维码、链接或密钥。" : "单击验证码即可复制。";
        }

        private void FitAccountList()
        {
            cardViewport.Visible = accounts.Length != 0;
            int[] rowHeights = layout.GetRowHeights();
            int chromeHeight = Padding.Vertical + layout.Padding.Vertical + rowHeights[0] + rowHeights[1] + rowHeights[3];
            int listHeight = accounts.Length == 0 ? 0 : cards.Padding.Vertical +
                cards.Controls.Cast<Control>().Take(VisibleAccountLimit).Sum(card => card.Height + card.Margin.Vertical);
            preferredHeight = chromeHeight + listHeight;
            if (popupAnchor != null && !popupAnchor.IsDisposed) PositionBelow(popupAnchor);
            else Height = Math.Min(preferredHeight, Screen.FromControl(this).WorkingArea.Height);
        }

        private void RefreshCodes()
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (now == lastSecond) return;
            foreach (MfaCodeCard card in cards.Controls) card.RefreshCode(now, lastSecond);
            lastSecond = now;
        }

        private void ShowQr(MfaAccount account)
        {
            try
            {
                var bitmap = CreateQr(account);
                var dialog = new MfaQrWindow(account.Name, bitmap);
                dialog.Disposed += delegate { bitmap.Dispose(); };
                dialog.ShowNonModal(this);
            }
            catch (Exception failure) { ReportError(failure); }
        }

        private sealed class MfaQrWindow : ThemeWindow
        {
            public MfaQrWindow(string accountName, Bitmap bitmap) : base(false)
            {
                Text = "添加到其他验证器";
                StartPosition = FormStartPosition.CenterParent;
                ShowInTaskbar = false;
                ClientSize = new Size(438, 465);
                var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(14, 0, 14, 9) };
                foreach (int height in new[] { 44, 28, 28, 317, 38 }) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
                layout.Controls.Add(Caption(Text, false), 0, 0);
                var title = Ui.Label(accountName, Ui.Ink);
                title.AutoSize = false;
                title.AutoEllipsis = true;
                title.Dock = DockStyle.Fill;
                layout.Controls.Add(title, 0, 1);
                layout.Controls.Add(Ui.Label("用验证器扫码添加。此二维码包含账号密钥。", Ui.Muted), 0, 2);
                layout.Controls.Add(new PictureBox { Anchor = AnchorStyles.None, Size = new Size(304, 304), Image = bitmap,
                    SizeMode = PictureBoxSizeMode.Zoom, AccessibleName = "账号添加二维码" }, 0, 3);
                var close = Ui.Button("完成", ButtonKind.Primary);
                close.Size = new Size(88, 30);
                close.Anchor = AnchorStyles.Right;
                close.DialogResult = DialogResult.OK;
                layout.Controls.Add(close, 0, 4);
                Controls.Add(layout);
                AcceptButton = CancelButton = close;
            }
        }

        private static Bitmap CreateQr(MfaAccount account)
        {
            var writer = new BarcodeWriter { Format = BarcodeFormat.QR_CODE };
            writer.Options.Width = writer.Options.Height = 304;
            writer.Options.Margin = 4;
            return writer.Write(account.ProvisioningUri());
        }

        private void CopyCode(MfaAccount account)
        {
            if (account == null) return;
            try
            {
                string code = account.Code(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                Clipboard.SetDataObject(new DataObject(DataFormats.UnicodeText, code), true, 8, 35);
                status.Text = "已复制当前验证码。";
            }
            catch (System.Runtime.InteropServices.ExternalException error) { ReportError(error); }
        }

        private void AddAccount()
        {
            var secret = new TextBox { UseSystemPasswordChar = true, MaxLength = 16384, AccessibleName = "MFA 链接或密钥" };
            var name = new TextBox { MaxLength = 120, AccessibleName = "账号名称" };
            var issuer = new TextBox { MaxLength = 120, AccessibleName = "服务名称" };
            var dialog = new MfaEntryWindow(secret, name, issuer);
            {
                dialog.Submit = delegate
                {
                    MfaAccount[] imported = new MfaAccount[0];
                    try
                    {
                        var migration = MfaMigration.IsLink(secret.Text) ? MfaMigration.Parse(secret.Text) : null;
                        imported = migration == null ? new[] { MfaAccount.Parse(secret.Text, name.Text, issuer.Text) } :
                            migration.Accounts.ToArray();
                        int added = store.Add(imported);
                        Reload();
                        if (migration == null) status.Text = added == 0 ? "此 MFA 账号已经存在。" : "已添加 MFA 账号。";
                        else
                        {
                            status.Text = "已添加 " + added + " 个账号，跳过 " + (imported.Length - added + migration.Skipped) + " 个。";
                            if (migration.BatchIndex + 1 < migration.BatchSize)
                                status.Text += " 请添加下一张迁移码（" + (migration.BatchIndex + 2) + "/" + migration.BatchSize + "）。";
                        }
                        return true;
                    }
                    catch (Exception error) { dialog.ShowError(error.Message); return false; }
                    finally { MfaStore.Clear(imported); }
                };
                dialog.FormClosed += delegate { secret.Clear(); };
                dialog.ShowNonModal(this);
            }
        }

        private void DeleteAccount(MfaAccount account)
        {
            if (account == null || MessageBox.Show(this, "删除「" + account.Name + "」的 MFA 验证器？", Text,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            try { store.Remove(account.Id); Reload(); }
            catch (Exception error) { ReportError(error); }
        }

        private async Task ImportBackup()
        {
            string path;
            using (var picker = new OpenFileDialog { Filter = BackupFilter, Title = "导入 MFA 加密备份" })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                path = picker.FileName;
            }
            string password = ReadPassword(false);
            if (password == null) return;
            await RunBackup("正在解锁 MFA 备份…", () =>
            {
                var imported = MfaBackup.Import(path, password);
                try { return "已导入 " + store.Add(imported) + " 个 MFA 账号，重复项已跳过。"; }
                finally { MfaStore.Clear(imported); }
            }, true);
        }

        private async Task ExportBackup()
        {
            if (accounts.Length == 0) { status.Text = "当前没有可备份的 MFA 账号。"; return; }
            string password = ReadPassword(true);
            if (password == null) return;
            string path;
            using (var picker = new SaveFileDialog { Filter = BackupFilter, DefaultExt = "stmfa", AddExtension = true,
                Title = "导出 MFA 加密备份", FileName = "SuperTerm-MFA-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".stmfa" })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                path = picker.FileName;
            }
            await RunBackup("正在加密 MFA 备份…", () =>
            {
                var snapshot = store.Load();
                try { MfaBackup.Export(path, snapshot, password); return "已导出 MFA 加密备份。"; }
                finally { MfaStore.Clear(snapshot); }
            }, false);
        }

        private string ReadPassword(bool creating)
        {
            using (var dialog = new SessionArchivePasswordWindow(creating,
                creating ? "请输入至少 12 个字符的 MFA 加密口令。" : "请输入导出此 MFA 备份时的口令。",
                creating ? (Func<string, bool>)MfaBackup.ValidPassword : null))
                return dialog.ShowDialog(this) == DialogResult.OK ? dialog.Password : null;
        }

        private async Task RunBackup(string progress, Func<string> operation, bool reload)
        {
            busy = true;
            actions.Enabled = false;
            status.Text = progress;
            try
            {
                string result = await Task.Run(operation);
                if (IsDisposed) return;
                if (reload) Reload();
                status.Text = result;
            }
            catch (Exception error) { if (!IsDisposed) ReportError(error); }
            finally { busy = false; if (!IsDisposed) actions.Enabled = true; }
        }

        private void ReportError(Exception error) { status.Text = error.Message; }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (busy && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { update.Dispose(); tips.Dispose(); actionTips.Dispose(); MfaStore.Clear(accounts); }
            base.Dispose(disposing);
            if (disposing) codeFont.Dispose();
        }
    }

    internal sealed class MfaCodeCard : ThemeFrame
    {
        private readonly MfaAccount account;
        private readonly ThemeButton code;
        private readonly Label remaining;
        private readonly Panel progress;
        private int seconds;

        public MfaCodeCard(MfaAccount account, Font codeFont, ToolTip tips, Action copy, Action qr, Action delete)
        {
            this.account = account;
            Dock = DockStyle.Fill;
            Height = 116;
            Margin = new Padding(0, 0, 0, 8);
            Padding = new Padding(10, 6, 10, 6);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = Ui.Field, Margin = Padding.Empty,
                ColumnCount = 2, RowCount = 3 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            foreach (int height in new[] { 28, 49, 25 }) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            var heading = Line(account.Issuer.Length == 0 ? account.Name : account.Issuer, Ui.Ink);
            layout.Controls.Add(heading, 0, 0);
            var cardActions = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, Margin = Padding.Empty };
            AddAction(cardActions, "二维码", qr);
            AddAction(cardActions, "删除", delete);
            layout.Controls.Add(cardActions, 1, 0);
            code = Ui.Button("", ButtonKind.Quiet);
            code.Font = codeFont;
            code.Active = true;
            code.Margin = new Padding(0, 1, 0, 1);
            code.Dock = DockStyle.Fill;
            code.AccessibleName = "复制验证码 · " + account.Name;
            code.Click += delegate { copy(); };
            tips.SetToolTip(code, "点击复制验证码");
            layout.Controls.Add(code, 0, 1);
            layout.SetColumnSpan(code, 2);
            var user = Line(account.Issuer.Length == 0 ? "" : account.Name, Ui.Muted);
            layout.Controls.Add(user, 0, 2);
            tips.SetToolTip(heading, heading.Text);
            if (user.Text.Length != 0) tips.SetToolTip(user, user.Text);
            var clock = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, Margin = Padding.Empty };
            progress = new Panel { Size = new Size(15, 15), Margin = new Padding(0, 3, 5, 0) };
            progress.Paint += delegate(object sender, PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                var ring = new Rectangle(2, 2, progress.Width - 5, progress.Height - 5);
                using (var track = new Pen(Ui.Line, 2)) e.Graphics.DrawEllipse(track, ring);
                using (var elapsed = new Pen(Ui.Accent, 2)) e.Graphics.DrawArc(elapsed, ring, -90, 360F * seconds / account.Period);
            };
            remaining = Ui.Label("", Ui.Muted);
            remaining.Margin = new Padding(0, 1, 0, 0);
            clock.Controls.AddRange(new Control[] { progress, remaining });
            layout.Controls.Add(clock, 1, 2);
            Controls.Add(layout);
        }

        public void RefreshCode(long now, long previous)
        {
            if (previous < 0 || previous / account.Period != now / account.Period) code.Text = account.Code(now);
            seconds = (int)(account.Period - now % account.Period);
            remaining.Text = seconds + " 秒";
            progress.Invalidate();
        }

        private static Label Line(string text, Color color)
        {
            var label = Ui.Label(text, color);
            label.AutoSize = false;
            label.AutoEllipsis = true;
            label.Dock = DockStyle.Fill;
            label.Margin = Padding.Empty;
            return label;
        }

        private static void AddAction(FlowLayoutPanel row, string text, Action action)
        {
            var button = Ui.Button(text, ButtonKind.Quiet);
            button.Size = new Size(TextRenderer.MeasureText(text, Ui.Font).Width + 14, 25);
            button.Margin = new Padding(2, 0, 0, 0);
            button.Click += delegate { action(); };
            row.Controls.Add(button);
        }
    }

    internal sealed class MfaEntryWindow : ThemeWindow
    {
        private readonly Label error = Ui.Label("", Ui.Red);
        private bool scanning;
        public Func<bool> Submit;

        public MfaEntryWindow(TextBox secret, TextBox account, TextBox issuer) : base(false)
        {
            Text = "添加 MFA 账号";
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            ClientSize = new Size(564, 342);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 8, Padding = new Padding(14, 0, 14, 9) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 105));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int height in new[] { 44, 35, 42, 42, 42, 40, 43, 42 })
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            AddWide(layout, Caption(Text, false), 0);
            AddWide(layout, Ui.Label("支持 TOTP 二维码、Google 验证器迁移码、链接和 Base32 密钥。", Ui.Muted), 1);
            SettingsWindow.AddRow(layout, 2, "链接或密钥", new DialogField(secret));
            SettingsWindow.AddRow(layout, 3, "账号", new DialogField(account));
            SettingsWindow.AddRow(layout, 4, "服务（可选）", new DialogField(issuer));
            var image = Ui.Button("读取二维码图片…", ButtonKind.Secondary, Glyph.Folder);
            image.Size = new Size(TextRenderer.MeasureText(image.Text, Font).Width + 48, 30);
            image.Click += delegate
            {
                try
                {
                    using (var picker = new OpenFileDialog { Title = "选择 MFA 二维码图片",
                        Filter = "图片文件|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff" })
                    {
                        if (picker.ShowDialog(this) != DialogResult.OK) return;
                        secret.Text = ReadQr(picker.FileName);
                    }
                }
                catch (Exception failure) { ShowError(failure.Message); }
            };
            var scan = Ui.Button("扫描屏幕…", ButtonKind.Secondary);
            scan.Size = new Size(TextRenderer.MeasureText(scan.Text, Font).Width + 26, 30);
            scan.Click += async delegate { await ScanScreen(secret); };
            var sources = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
            sources.Controls.AddRange(new Control[] { scan, image });
            layout.Controls.Add(sources, 1, 5);
            error.MaximumSize = new Size(530, 0);
            AddWide(layout, error, 6);
            secret.TextChanged += delegate
            {
                bool migration = MfaMigration.IsLink(secret.Text);
                account.Enabled = issuer.Enabled = !migration;
                error.ForeColor = Ui.Muted;
                error.Text = migration ? "已识别 Google 验证器迁移码，点击添加可导入其中的 TOTP 账号。" : "";
            };
            var footer = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, FlowDirection = FlowDirection.RightToLeft };
            var save = Ui.Button("添加", ButtonKind.Primary);
            var cancel = Ui.Button("取消", ButtonKind.Secondary);
            save.Size = cancel.Size = new Size(76, 30);
            cancel.DialogResult = DialogResult.Cancel;
            save.Click += delegate { if (Submit != null && Submit()) DialogResult = DialogResult.OK; };
            footer.Controls.AddRange(new Control[] { save, cancel });
            AddWide(layout, footer, 7);
            Controls.Add(layout);
            AcceptButton = save;
            CancelButton = cancel;
        }

        public void ShowError(string message) { error.ForeColor = Ui.Red; error.Text = message; }

        private async Task ScanScreen(TextBox secret)
        {
            if (scanning) return;
            scanning = true;
            Enabled = false;
            var windows = new Dictionary<Form, double>();
            for (Form form = this; form is MfaEntryWindow || form is MfaWindow || form is MainWindow; form = form.Owner)
            {
                windows.Add(form, form.Opacity);
                form.Opacity = 0;
                var main = form as MainWindow;
                if (main != null) main.UpdateTerminalBackdrop();
            }
            try
            {
                string value = await MfaScreenScan.Read();
                if (!IsDisposed)
                {
                    if (value != null) secret.Text = value;
                }
            }
            catch (Exception failure) { if (!IsDisposed) ShowError(failure.Message); }
            finally
            {
                foreach (var window in windows)
                {
                    if (window.Key.IsDisposed) continue;
                    window.Key.Opacity = window.Value;
                    var main = window.Key as MainWindow;
                    if (main != null) main.UpdateTerminalBackdrop();
                }
                scanning = false;
                if (!IsDisposed) { Enabled = true; Activate(); }
            }
        }

        internal static string ReadQr(string path)
        {
            using (var input = File.OpenRead(path))
            {
                if (input.Length > 20 * 1024 * 1024) throw new InvalidDataException("二维码图片超过 20 MB。");
                using (var image = Image.FromStream(input))
                {
                    if ((long)image.Width * image.Height > 16000000) throw new InvalidDataException("二维码图片分辨率过大。");
                    using (var bitmap = new Bitmap(image))
                    {
                        var codes = MfaScreenScan.Decode(bitmap);
                        if (codes.Length == 0)
                            throw new InvalidDataException("图片中未识别到 TOTP 或 Google 验证器迁移二维码。");
                        if (codes.Length > 1) throw new InvalidDataException("图片包含多个 MFA 二维码，请使用屏幕框选或裁剪后导入。");
                        return codes[0];
                    }
                }
            }
        }

        private static void AddWide(TableLayoutPanel layout, Control control, int row)
        {
            layout.Controls.Add(control, 0, row);
            layout.SetColumnSpan(control, 2);
        }
    }
}
