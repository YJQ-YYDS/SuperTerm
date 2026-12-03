using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using ZXing;

namespace SuperTerm
{
    internal static class MfaScreenScan
    {
        public static async Task<string> Read()
        {
            await Task.Delay(150);
            var desktop = SystemInformation.VirtualScreen;
            if ((long)desktop.Width * desktop.Height > 48000000)
                desktop = Screen.FromPoint(Cursor.Position).Bounds;
            using (var snapshot = new Bitmap(desktop.Width, desktop.Height, PixelFormat.Format24bppRgb))
            {
                using (var graphics = Graphics.FromImage(snapshot))
                    graphics.CopyFromScreen(desktop.Location, Point.Empty, desktop.Size);
                var regions = Screen.AllScreens.Select(screen => Rectangle.Intersect(desktop, screen.Bounds))
                    .Where(region => region.Width > 0 && region.Height > 0).ToArray();
                var detected = await Task.Run(() => regions.SelectMany(region => DecodeRegion(snapshot,
                    new Rectangle(region.X - desktop.X, region.Y - desktop.Y, region.Width, region.Height))).ToArray());
                if (detected.Length == 1) return detected[0];

                using (var picker = new SelectionWindow(snapshot, desktop, detected.Length > 1))
                {
                    if (picker.ShowDialog() != DialogResult.OK) return null;
                    var chosen = await Task.Run(() => DecodeRegion(snapshot, picker.RegionBounds));
                    if (chosen.Length == 1) return chosen[0];
                    throw new InvalidDataException(chosen.Length == 0 ? "所选区域未识别到 TOTP 或 Google 验证器迁移二维码。" :
                        "所选区域有多个 MFA 二维码，请缩小框选范围。");
                }
            }
        }

        private static string[] DecodeRegion(Bitmap image, Rectangle region)
        {
            using (var cropped = image.Clone(region, PixelFormat.Format24bppRgb)) return Decode(cropped);
        }

        public static string[] Decode(Bitmap image)
        {
            var reader = new BarcodeReader { AutoRotate = true };
            reader.Options.TryHarder = true;
            reader.Options.PossibleFormats = new[] { BarcodeFormat.QR_CODE };
            return (reader.DecodeMultiple(image) ?? new Result[0]).Select(result => result.Text)
                .Where(text => text.StartsWith("otpauth://totp/", StringComparison.OrdinalIgnoreCase) || MfaMigration.IsLink(text)).ToArray();
        }

        private sealed class SelectionWindow : Form
        {
            private readonly Bitmap snapshot;
            private readonly string hint;
            private Point start;
            private bool dragging;
            public Rectangle RegionBounds { get; private set; }

            public SelectionWindow(Bitmap snapshot, Rectangle desktop, bool multiple)
            {
                this.snapshot = snapshot;
                hint = multiple ? "发现多个二维码 · 拖动框选一个 · Esc 取消" : "拖动框选 MFA 二维码 · Esc 取消";
                AutoScaleMode = AutoScaleMode.None;
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                ShowInTaskbar = false;
                TopMost = true;
                Cursor = Cursors.Cross;
                DoubleBuffered = true;
                Bounds = desktop;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.DrawImageUnscaled(snapshot, Point.Empty);
                using (var shade = new SolidBrush(Color.FromArgb(115, Color.Black)))
                    e.Graphics.FillRectangle(shade, ClientRectangle);
                if (RegionBounds.Width > 0 && RegionBounds.Height > 0)
                {
                    e.Graphics.DrawImage(snapshot, RegionBounds, RegionBounds, GraphicsUnit.Pixel);
                    using (var outline = new Pen(Ui.Accent, 2)) e.Graphics.DrawRectangle(outline, RegionBounds);
                }
                var screen = Screen.FromPoint(Cursor.Position).WorkingArea;
                var origin = PointToClient(screen.Location);
                var label = new Rectangle(origin.X + 12, origin.Y + 12, 415, 40);
                using (var surface = new SolidBrush(Ui.Ink)) e.Graphics.FillRectangle(surface, label);
                TextRenderer.DrawText(e.Graphics, hint, Ui.Font, label, Color.White, Ui.TextFlags | TextFormatFlags.HorizontalCenter);
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button == MouseButtons.Right) { DialogResult = DialogResult.Cancel; return; }
                if (e.Button != MouseButtons.Left) return;
                start = e.Location;
                dragging = true;
                Capture = true;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (!dragging) return;
                RegionBounds = Rectangle.Intersect(ClientRectangle, Rectangle.FromLTRB(Math.Min(start.X, e.X),
                    Math.Min(start.Y, e.Y), Math.Max(start.X, e.X), Math.Max(start.Y, e.Y)));
                Invalidate();
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                if (!dragging || e.Button != MouseButtons.Left) return;
                OnMouseMove(e);
                dragging = false;
                Capture = false;
                if (RegionBounds.Width >= 20 && RegionBounds.Height >= 20) DialogResult = DialogResult.OK;
            }

            protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
            {
                if (keyData != Keys.Escape) return base.ProcessCmdKey(ref msg, keyData);
                DialogResult = DialogResult.Cancel;
                return true;
            }
        }
    }
}
