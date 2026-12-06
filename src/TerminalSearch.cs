using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed partial class TerminalView
    {
        private Control searchBar;
        private TextBox searchInput;
        private Label searchStatus;
        private string lastSearch;

        public void SetHistoryLimit(int limit)
        {
            int dropped = buffer.SetHistoryLimit(limit);
            if (dropped == 0) return;
            retainedLineCount = -1;
            ClearHistoryImages();
            if (!buffer.Alternate)
            {
                firstRow = Math.Max(0, Math.Min(LastScrollRow, firstRow - dropped));
                if (selected)
                {
                    selected = anchor.Y >= dropped && selection.Y >= dropped;
                    if (selected) { anchor.Y -= dropped; selection.Y -= dropped; }
                }
                if (followCursor) RevealCursor();
                Invalidate();
            }
        }

        internal void ShowOutputSearch()
        {
            if (searchBar == null)
            {
                var panel = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    BackColor = Ui.Shell, Padding = new Padding(5), WrapContents = false,
                    Font = Ui.Font, AccessibleName = "查找终端输出" };
                searchInput = new TextBox { Width = 155, AccessibleName = "搜索终端输出" };
                panel.Controls.Add(searchInput);
                searchStatus = Ui.Label("", Ui.Muted);
                foreach (var label in new[] { "上一个", "下一个", "关闭" })
                {
                    var button = Ui.Button(label, ButtonKind.Quiet);
                    button.Size = new Size(58, 28);
                    button.Click += delegate
                    {
                        if (label == "关闭") CloseOutputSearch();
                        else FindOutput(label == "上一个");
                    };
                    panel.Controls.Add(button);
                }
                panel.Controls.Add(searchStatus);
                searchInput.TextChanged += delegate { searchStatus.Text = ""; };
                searchInput.KeyDown += delegate(object sender, KeyEventArgs e)
                {
                    if (e.KeyCode == Keys.Escape) CloseOutputSearch();
                    else if (e.KeyCode == Keys.Enter) FindOutput(e.Shift);
                    else return;
                    e.SuppressKeyPress = true;
                };
                searchBar = panel;
                Controls.Add(searchBar);
            }
            searchBar.Location = new Point(Math.Max(0, Width - searchBar.Width - 8), 4);
            searchBar.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            searchBar.Show();
            searchBar.BringToFront();
            searchInput.Focus();
            searchInput.SelectAll();
        }

        private void CloseOutputSearch()
        {
            searchBar.Hide();
            Focus();
        }

        private void FindOutput(bool backwards)
        {
            string query = searchInput.Text;
            if (query.Length == 0) return;
            Point? boundary = selected && !allSelected && lastSearch == query ? (Point?)anchor : null;
            Point? first = null, last = null, next = null;
            Point firstEnd = Point.Empty, lastEnd = Point.Empty, nextEnd = Point.Empty;
            var text = new StringBuilder();
            var cells = new List<Point>();
            int rows = buffer.HistoryCount + buffer.Rows;
            for (int row = 0; row < rows; row++)
            {
                var line = buffer.GetDisplayRow(row);
                bool wrapped = buffer.ContinuesOnNextRow(line);
                int end = line.Length;
                while (!wrapped && end > 0 && line[end - 1].Text == null) end--;
                for (int column = 0; column < end; column++)
                {
                    if (line[column].Trailing) continue;
                    string cell = line[column].Text ?? " ";
                    text.Append(cell);
                    for (int i = 0; i < cell.Length; i++) cells.Add(new Point(column, row));
                }
                if (wrapped && row + 1 < rows) continue;
                string logicalLine = text.ToString();
                for (int index = logicalLine.IndexOf(query, StringComparison.OrdinalIgnoreCase); index >= 0;
                    index = logicalLine.IndexOf(query, index + Math.Max(1, query.Length), StringComparison.OrdinalIgnoreCase))
                {
                    var start = cells[index];
                    var finish = cells[index + query.Length - 1];
                    if (!first.HasValue) { first = start; firstEnd = finish; }
                    last = start;
                    lastEnd = finish;
                    if (!backwards && (!boundary.HasValue || Compare(start, boundary.Value) > 0))
                    {
                        next = start;
                        nextEnd = finish;
                        break;
                    }
                    if (backwards && (!boundary.HasValue || Compare(start, boundary.Value) < 0))
                    {
                        next = start;
                        nextEnd = finish;
                    }
                }
                if (!backwards && next.HasValue) break;
                text.Clear();
                cells.Clear();
            }
            if (!first.HasValue) { searchStatus.Text = "未找到"; return; }
            anchor = next ?? (backwards ? last.Value : first.Value);
            selection = next.HasValue ? nextEnd : backwards ? lastEnd : firstEnd;
            lastSearch = query;
            selected = true;
            allSelected = false;
            searchStatus.Text = "";
            PanTo(anchor.Y - VisibleRows / 2, Math.Max(0, anchor.X - VisibleColumns / 3));
            Invalidate();
        }
    }
}
