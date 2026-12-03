using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed class ShortcutVariableFields : Panel
    {
        private readonly Dictionary<string, string> values;
        private readonly TableLayoutPanel fields;
        private string[] names = new string[0];

        public ShortcutVariableFields(string assignments)
        {
            CommandShortcut.TryReadVariables(assignments, out values);
            Dock = DockStyle.Fill;
            AutoScroll = true;
            AccessibleName = "变量";
            fields = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 27));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 73));
            Controls.Add(fields);
            ShowEmpty();
        }

        public void UpdateNames(string command, bool enabled)
        {
            string[] next = enabled ? CommandShortcut.TemplateVariable.Matches(command).Cast<Match>()
                .Select(CommandShortcut.ReferenceName).Distinct(StringComparer.Ordinal).ToArray() : new string[0];
            if (names.SequenceEqual(next)) return;
            names = next;
            fields.SuspendLayout();
            try
            {
                while (fields.Controls.Count != 0) fields.Controls[0].Dispose();
                fields.RowStyles.Clear();
                fields.RowCount = Math.Max(1, names.Length);
                if (names.Length == 0) ShowEmpty();
                for (int index = 0; index < names.Length; index++)
                {
                    string name = names[index];
                    string previous;
                    values.TryGetValue(name, out previous);
                    var input = new TextBox { Text = previous ?? "", AccessibleName = "$" + name,
                        MaxLength = CommandShortcut.CommandLimit };
                    input.TextChanged += delegate { values[name] = input.Text; };
                    fields.RowStyles.Add(new RowStyle(SizeType.Absolute, Math.Max(40, Font.Height + 20)));
                    SettingsWindow.AddRow(fields, index, "$" + name, new DialogField(input));
                }
            }
            finally { fields.ResumeLayout(true); }
        }

        private void ShowEmpty()
        {
            var hint = Ui.Label("在命令内容中输入 $SN 等变量名后填写。", Ui.Muted);
            hint.Margin = new Padding(4, 9, 4, 2);
            fields.Controls.Add(hint, 0, 0);
            fields.SetColumnSpan(hint, 2);
        }

        public string Assignments()
        {
            return String.Join("\n", names.Select(name =>
            {
                string value;
                return "$" + name + "=" + (values.TryGetValue(name, out value) ? value : "");
            }));
        }
    }
}
