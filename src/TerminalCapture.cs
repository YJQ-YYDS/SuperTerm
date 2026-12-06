using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed partial class TerminalView
    {
        private StreamWriter outputArchive;
        private string archivePath;
        private Exception archiveError;
        private bool recordingFrames;
        private Bitmap paintedFrame;
        private bool paintedFrameReady;
        public int RecordingFrameVersion { get; private set; }

        public void StartRecordingFrames()
        {
            recordingFrames = true;
            Invalidate();
        }

        public void StopRecordingFrames()
        {
            recordingFrames = false;
            paintedFrameReady = false;
            if (paintedFrame == null) return;
            paintedFrame.Dispose();
            paintedFrame = null;
        }

        public Bitmap CopyRecordingFrame()
        {
            return !paintedFrameReady ? null :
                paintedFrame.Clone(new Rectangle(Point.Empty, paintedFrame.Size), PixelFormat.Format24bppRgb);
        }

        private void CacheRecordingPixels(PaintEventArgs source)
        {
            var bounds = ClientRectangle;
            var clip = Rectangle.Intersect(bounds, source.ClipRectangle);
            if (clip.Width <= 0 || clip.Height <= 0) return;
            if (paintedFrame == null || paintedFrame.Size != bounds.Size)
            {
                if (paintedFrame != null) paintedFrame.Dispose();
                paintedFrame = CreateScreenBitmap(bounds.Size);
                paintedFrameReady = false;
            }
            if (!paintedFrameReady && clip != bounds)
            {
                Invalidate();
                return;
            }
            // Copy the dirty region from the control's WinForms paint buffer, including
            // its background and cursor. The normal paint never renders into the recorder.
            using (var destination = Graphics.FromImage(paintedFrame))
            {
                var sourceDc = source.Graphics.GetHdc();
                try
                {
                    var destinationDc = destination.GetHdc();
                    try
                    {
                        const int sourceCopy = 0x00CC0020;
                        if (BitBlt(destinationDc, clip.X, clip.Y, clip.Width, clip.Height,
                            sourceDc, clip.X, clip.Y, sourceCopy))
                        {
                            paintedFrameReady = true;
                            RecordingFrameVersion++;
                        }
                    }
                    finally { destination.ReleaseHdc(destinationDc); }
                }
                finally { source.Graphics.ReleaseHdc(sourceDc); }
            }
        }

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool BitBlt(IntPtr destination, int x, int y, int width, int height,
            IntPtr source, int sourceX, int sourceY, int operation);

        private Bitmap CreateScreenBitmap(Size size)
        {
            var image = new Bitmap(size.Width, size.Height, PixelFormat.Format24bppRgb);
            if (dpiX > 0 && dpiY > 0) image.SetResolution(dpiX, dpiY);
            return image;
        }

        public Bitmap CaptureScreen()
        {
            Size size = ClientSize;
            if (size.Width < 1 || size.Height < 1) return null;
            var image = CreateScreenBitmap(size);
            try
            {
                using (var graphics = Graphics.FromImage(image))
                {
                    graphics.Clear(appearance.Background);
                    using (var paint = new PaintEventArgs(graphics, new Rectangle(Point.Empty, size)))
                        PaintTerminal(paint);
                }
                return image;
            }
            catch { image.Dispose(); throw; }
        }

        private string RetainedText()
        {
            int last = LastContentRow();
            return last < 0 ? "" : BuildCopyText(Point.Empty, new Point(0, last), true);
        }

        private void ArchiveOutputRow(Cell[] row, bool wraps)
        {
            if (archiveError != null) return;
            try
            {
                if (outputArchive == null)
                {
                    archivePath = Path.Combine(Path.GetTempPath(), "SuperTerm-output-" + Guid.NewGuid().ToString("N") + ".tmp");
                    outputArchive = new StreamWriter(new FileStream(archivePath, FileMode.CreateNew, FileAccess.Write,
                        FileShare.Read | FileShare.Delete, 65536, FileOptions.DeleteOnClose), new UTF8Encoding(false), 16384);
                }
                int last = row.Length - 1;
                while (last >= 0 && (row[last].Trailing || row[last].Text == null || (!wraps && row[last].Text == " "))) last--;
                for (int index = 0; index <= last; index++)
                    if (!row[index].Trailing) outputArchive.Write(row[index].Text ?? " ");
                if (!wraps) outputArchive.WriteLine();
            }
            catch (IOException error) { archiveError = error; }
            catch (UnauthorizedAccessException error) { archiveError = error; }
        }

        public TerminalTextSnapshot CaptureText()
        {
            if (archiveError != null) throw new IOException("无法读取已归档的终端输出。", archiveError);
            string text;
            if (!buffer.Alternate) text = RetainedText();
            else
            {
                int mainEnd = FindLastContentRow(0, true);
                string main = mainEnd < 0 ? "" : BuildCopyText(Point.Empty, new Point(0, mainEnd), true, true);
                string editor = RetainedText();
                text = main.Length == 0 ? editor : editor.Length == 0 ? main : main + Environment.NewLine + editor;
            }
            if (outputArchive == null) return new TerminalTextSnapshot(null, text);
            outputArchive.Flush();
            var prefix = new FileStream(archivePath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.SequentialScan);
            return new TerminalTextSnapshot(prefix, text);
        }
    }

    internal sealed class TerminalTextSnapshot : IDisposable
    {
        private readonly FileStream prefix;
        private readonly long prefixLength;
        private readonly string retained;

        public TerminalTextSnapshot(FileStream prefix, string retained)
        {
            this.prefix = prefix;
            prefixLength = prefix == null ? 0 : prefix.Length;
            this.retained = retained;
        }

        public void Write(Stream destination)
        {
            var encoding = new UTF8Encoding(true);
            byte[] bom = encoding.GetPreamble();
            destination.Write(bom, 0, bom.Length);
            if (prefix != null)
            {
                prefix.Position = 0;
                var bytes = new byte[65536];
                long remaining = prefixLength;
                while (remaining != 0)
                {
                    int count = prefix.Read(bytes, 0, (int)Math.Min(remaining, bytes.Length));
                    if (count == 0) throw new EndOfStreamException();
                    destination.Write(bytes, 0, count);
                    remaining -= count;
                }
            }
            using (var writer = new StreamWriter(destination, new UTF8Encoding(false), 16384, true))
                writer.Write(retained);
        }

        public void Dispose() { if (prefix != null) prefix.Dispose(); }
    }
}
