using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace SuperTerm
{
    internal static class TransferFileIcons
    {
        private enum Kind { File, Folder, Link, Text, Log, Code, Config, Archive, Image, Media, Capture, Binary, Sheet }
        private static readonly Color[] Colors = Array.ConvertAll(new[] {
            "#60748D", "#AC7417", "#7654AD", "#3374B5", "#087579", "#6951AD", "#526886",
            "#A66B15", "#197C62", "#9A4F91", "#0B759E", "#B35136", "#247445"
        }, ColorTranslator.FromHtml);

        public static ImageList Create(float scale)
        {
            var result = new ImageList { ImageSize = new Size((int)Math.Round(19 * scale), (int)Math.Round(20 * scale)),
                ColorDepth = ColorDepth.Depth32Bit };
            var handle = result.Handle;
            foreach (Kind kind in Enum.GetValues(typeof(Kind)))
            {
                using (var bitmap = new Bitmap(result.ImageSize.Width, result.ImageSize.Height))
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    graphics.ScaleTransform(scale, scale);
                    graphics.TranslateTransform(1, 2);
                    Draw(graphics, kind, Colors[(int)kind]);
                    result.Images.Add(bitmap);
                }
            }
            return result;
        }

        public static int ForFile(RemoteFile file)
        {
            if (file.Link) return (int)Kind.Link;
            if (file.Directory) return (int)Kind.Folder;
            int dot = file.Name.LastIndexOf('.');
            string extension = dot >= 0 ? file.Name.Substring(dot + 1).ToLowerInvariant() : "";
            switch (extension)
            {
                case "txt": case "md": case "rtf": case "doc": case "docx": case "pdf": return (int)Kind.Text;
                case "log": case "out": case "trace": return (int)Kind.Log;
                case "sh": case "bash": case "ps1": case "bat": case "cmd": case "py": case "js": case "ts":
                case "c": case "cpp": case "cs": case "go": case "rb": case "pl": case "lua": case "html": return (int)Kind.Code;
                case "conf": case "config": case "cfg": case "ini": case "env": case "json": case "xml":
                case "properties": case "yaml": case "yml": case "toml": return (int)Kind.Config;
                case "zip": case "7z": case "rar": case "tar": case "gz": case "xz": case "bz2":
                case "tgz": case "zst": case "deb": case "rpm": return (int)Kind.Archive;
                case "png": case "jpg": case "jpeg": case "gif": case "bmp": case "webp": case "svg": case "ico": return (int)Kind.Image;
                case "mp3": case "wav": case "flac": case "mp4": case "mkv": case "mov": case "webm": return (int)Kind.Media;
                case "pcap": case "pcapng": case "cap": return (int)Kind.Capture;
                case "exe": case "dll": case "sys": case "so": case "bin": case "elf": return (int)Kind.Binary;
                case "csv": case "tsv": case "xls": case "xlsx": case "ods": return (int)Kind.Sheet;
                default: return (int)Kind.File;
            }
        }

        private static void Draw(Graphics graphics, Kind kind, Color ink)
        {
            using (var outline = new Pen(ink, 1.1F) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var fill = new SolidBrush(Color.FromArgb(kind == Kind.Folder ? 108 : 38, ink)))
            {
                if (kind == Kind.Folder)
                {
                    var folder = new[] { new Point(1, 4), new Point(6, 4), new Point(8, 6), new Point(15, 6),
                        new Point(15, 14), new Point(1, 14) };
                    graphics.FillPolygon(fill, folder);
                    graphics.DrawPolygon(outline, folder);
                    return;
                }

                var paper = new[] { new Point(3, 1), new Point(10, 1), new Point(14, 5), new Point(14, 15), new Point(3, 15) };
                graphics.FillPolygon(fill, paper);
                graphics.DrawPolygon(outline, paper);
                graphics.DrawLines(outline, new[] { new Point(10, 1), new Point(10, 5), new Point(14, 5) });
                switch (kind)
                {
                    case Kind.Link:
                        graphics.DrawLine(outline, 6, 13, 11, 8);
                        graphics.DrawLines(outline, new[] { new Point(7, 8), new Point(11, 8), new Point(11, 12) });
                        break;
                    case Kind.Code:
                    case Kind.Binary:
                        graphics.DrawLines(outline, new[] { new Point(6, 8), new Point(8, 10), new Point(6, 12) });
                        graphics.DrawLine(outline, 9, 12, 12, 12);
                        break;
                    case Kind.Config:
                        graphics.DrawLine(outline, 5, 8, 12, 8);
                        graphics.DrawLine(outline, 5, 12, 12, 12);
                        graphics.DrawLine(outline, 7, 7, 7, 9);
                        graphics.DrawLine(outline, 10, 11, 10, 13);
                        break;
                    case Kind.Archive:
                        for (int y = 6; y <= 12; y += 2) graphics.DrawLine(outline, 7 + y % 4 / 2, y, 9 + y % 4 / 2, y);
                        break;
                    case Kind.Image:
                        graphics.DrawEllipse(outline, 6, 7, 1, 1);
                        graphics.DrawLines(outline, new[] { new Point(5, 13), new Point(8, 10), new Point(10, 12), new Point(12, 10) });
                        break;
                    case Kind.Media:
                        graphics.DrawPolygon(outline, new[] { new Point(7, 7), new Point(12, 10), new Point(7, 13) });
                        break;
                    case Kind.Capture:
                        graphics.DrawLines(outline, new[] { new Point(5, 11), new Point(7, 11), new Point(8, 7), new Point(10, 13), new Point(11, 10), new Point(12, 10) });
                        break;
                    case Kind.Sheet:
                        graphics.DrawRectangle(outline, 5, 7, 7, 6);
                        graphics.DrawLine(outline, 5, 10, 12, 10);
                        graphics.DrawLine(outline, 8, 7, 8, 13);
                        break;
                    case Kind.Log:
                        graphics.DrawLine(outline, 5, 9, 12, 9);
                        graphics.DrawLine(outline, 7, 12, 12, 12);
                        break;
                    case Kind.Text:
                        graphics.DrawLine(outline, 5, 9, 12, 9);
                        graphics.DrawLine(outline, 5, 12, 10, 12);
                        break;
                }
            }
        }
    }
}
