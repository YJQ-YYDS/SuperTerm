using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace SuperTerm;

internal sealed partial class MainWindow
{
    private static Grid FileColumns() => new()
    {
        ColumnDefinitions = new ColumnDefinitions("2.6*,1.2*,*,1.35*"),
        ColumnSpacing = 5
    };

    private static TextBlock FileCell(string text) => new()
    {
        Text = text, FontSize = 11, VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis
    };

    private static Control FileListRow(FileRow file)
    {
        var row = FileColumns();
        row.Background = Brushes.Transparent;
        var name = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 5 };
        Add(name, FileIcon(file), 0);
        var title = FileCell(file.Name);
        Add(name, title, 1);
        Add(row, name, 0);
        Add(row, FileCell(file.Type), 1);
        var size = FileCell(file.Directory || file.Length < 0 ? "—" : FileSize(file.Length));
        size.TextAlignment = TextAlignment.Right;
        Add(row, size, 2);
        Add(row, FileCell(file.Modified?.ToString("MM-dd HH:mm") ?? "—"), 3);
        ToolTip.SetTip(row, string.Join("\n", file.Name, file.Type,
            file.Directory || file.Length < 0 ? "—" : $"{file.Length:N0} 字节",
            file.Modified?.ToString("yyyy-MM-dd HH:mm:ss") ?? "—"));
        return row;
    }

    private static readonly string[] FileSizeUnits = ["B", "KiB", "MiB", "GiB", "TiB", "PiB", "EiB"];

    private static string FileSize(decimal amount)
    {
        int unit = 0;
        while (amount >= 1024 && unit < FileSizeUnits.Length - 1)
        {
            amount /= 1024;
            unit++;
        }
        return amount.ToString(unit == 0 ? "N0" : "0.##") + " " + FileSizeUnits[unit];
    }

    private static Control FileIcon(FileRow file)
    {
        const string paper = "M 3,1 L 10,1 L 14,5 L 14,15 L 3,15 Z M 10,1 L 10,5 L 14,5";
        const string text = " M 5,9 L 12,9 M 5,12 L 10,12";
        const string code = " M 6,8 L 8,10 L 6,12 M 9,12 L 12,12";
        var (shape, color) = file.Link ? (paper + " M 6,13 L 11,8 M 7,8 L 11,8 L 11,12", "#9B7BD5") :
            file.Directory ? (WorkspaceStyle.Folder, "#DAA347") :
            Path.GetExtension(file.Name).ToLowerInvariant() switch
            {
                ".txt" or ".md" or ".rtf" or ".doc" or ".docx" or ".pdf" => (paper + text, "#609CDC"),
                ".log" or ".out" or ".trace" => (paper + " M 5,9 L 11,9 M 7,12 L 12,12", "#43A9AB"),
                ".sh" or ".bash" or ".ps1" or ".bat" or ".cmd" or ".py" or ".js" or ".ts" or ".c" or ".cpp" or ".cs" or
                    ".go" or ".rb" or ".pl" or ".lua" or ".html" => (paper + code, "#9C86DE"),
                ".conf" or ".config" or ".cfg" or ".ini" or ".env" or ".json" or ".xml" or ".properties" or
                    ".yaml" or ".yml" or ".toml" => (paper + text + " M 7,8 L 7,10 M 10,11 L 10,13", "#8495BD"),
                ".zip" or ".7z" or ".rar" or ".tar" or ".gz" or ".xz" or ".bz2" or ".tgz" or ".zst" or ".deb" or
                    ".rpm" => (paper + " M 7,6 L 9,6 M 8,8 L 10,8 M 7,10 L 9,10 M 8,12 L 10,12", "#D49A43"),
                ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".svg" or ".ico" =>
                    (paper + " M 5,12 L 7,9 L 9,11 L 11,8 L 12,12 Z", "#43AD8A"),
                ".mp3" or ".wav" or ".flac" or ".mp4" or ".mkv" or ".mov" or ".webm" =>
                    (paper + " M 6,7 L 12,10 L 6,13 Z", "#C37AB5"),
                ".pcap" or ".pcapng" or ".cap" => (paper + " M 5,10 L 7,10 L 8,7 L 9,12 L 11,10 L 12,10", "#4DABCF"),
                ".exe" or ".dll" or ".sys" or ".so" or ".bin" or ".elf" => (paper + code, "#D38065"),
                ".csv" or ".tsv" or ".xls" or ".xlsx" or ".ods" =>
                    (paper + " M 5,7 L 12,7 L 12,13 L 5,13 Z M 5,10 L 12,10 M 8,7 L 8,13", "#5BA979"),
                _ => (paper, "#8A9CB2")
            };
        var icon = (Avalonia.Controls.Shapes.Path)WorkspaceStyle.Icon(shape);
        icon.Stroke = WorkspaceStyle.Brush(color);
        return icon;
    }

    private sealed class FileSort
    {
        private int column;
        private bool descending;

        public Grid BuildHeader(Action changed)
        {
            var header = FileColumns();
            header.Margin = new Thickness(7, 0, 14, 0);
            string[] labels = ["名称", "类型", "大小", "修改时间"];
            var captions = labels.Select(FileCell).ToArray();
            for (int index = 0; index < labels.Length; index++)
            {
                int selected = index;
                var button = TransferButton(Button("", () =>
                {
                    descending = column == selected && !descending;
                    column = selected;
                    UpdateLabels();
                    changed();
                }));
                button.Content = captions[index];
                button.Padding = new Thickness(4, 1);
                button.HorizontalAlignment = HorizontalAlignment.Stretch;
                button.HorizontalContentAlignment = index == 2 ? HorizontalAlignment.Right : HorizontalAlignment.Left;
                Avalonia.Automation.AutomationProperties.SetName(button, "按" + labels[index] + "排序");
                Add(header, button, index);
            }
            UpdateLabels();
            return header;

            void UpdateLabels()
            {
                for (int index = 0; index < labels.Length; index++)
                    captions[index].Text = labels[index] + (column == index ? descending ? " ▾" : " ▴" : "");
            }
        }

        public int Compare(FileRow first, FileRow second)
        {
            int result = second.Directory.CompareTo(first.Directory);
            if (result != 0) return result;
            if (column == 2 && !first.Directory) result = (first.Length < 0).CompareTo(second.Length < 0);
            if (column == 3) result = (first.Modified == null).CompareTo(second.Modified == null);
            if (result != 0) return result;
            result = column switch
            {
                1 => StringComparer.CurrentCultureIgnoreCase.Compare(first.Type, second.Type),
                2 when !first.Directory => first.Length.CompareTo(second.Length),
                3 => Nullable.Compare(first.Modified, second.Modified),
                _ => 0
            };
            if (result == 0) result = StringComparer.OrdinalIgnoreCase.Compare(first.Name, second.Name);
            if (result == 0) result = StringComparer.Ordinal.Compare(first.Name, second.Name);
            return descending ? -result : result;
        }
    }
}
