using System;
using System.Drawing;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed partial class MainWindow
    {
        private void AddTerminalArrangementMenu(Workspace workspace)
        {
            var menu = workspace.View.ContextMenuStrip;
            var layout = new ToolStripMenuItem("终端排列");
            var across = ArrangementItem(layout, "左右拆分", () => SplitTerminal(workspace, true));
            var down = ArrangementItem(layout, "上下拆分", () => SplitTerminal(workspace, false));
            var automatic = ArrangementItem(layout, "自动拆分", () =>
                SplitTerminal(workspace, workspace.View.Width >= workspace.View.Height * 1.35));
            layout.DropDownItems.Add(new ToolStripSeparator());
            var grid = ArrangementItem(layout, "网格排列", () => workspace.Page.ArrangePanes(PaneArrangement.Grid));
            var close = ArrangementItem(layout, "关闭当前分屏", () => CloseWorkspace(workspace));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(layout);
            var batch = new ToolStripMenuItem("批量执行命令…");
            batch.Click += delegate { ExecuteBatchCommand(); };
            menu.Items.Add(batch);
            var cancelArrangementItem = new ToolStripMenuItem("取消标签排列");
            cancelArrangementItem.Click += delegate { CancelTabArrangement(); };
            menu.Items.Add(cancelArrangementItem);
            menu.Opening += delegate
            {
                ActivateWorkspace(workspace);
                across.Enabled = down.Enabled = automatic.Enabled = CanSplitTerminal(workspace);
                grid.Enabled = close.Enabled = !workspace.Closing && workspace.Page.PaneCount > 1;
                batch.Visible = VisibleBatchTerminals().Length > 1;
                cancelArrangementItem.Visible = tabs.Arrangement != PaneArrangement.Single;
                layout.ToolTipText = workspace.Page.PaneCount >= PaneLayout.MaxPanes || tabs.VisiblePaneCount >= PaneLayout.MaxPanes
                    ? "最多同时排列 8 个终端" : "";
            };
        }

        private Workspace[] VisibleBatchTerminals()
        {
            return workspaces.Values.Where(item => item.View != null && !item.Closing && item.Pane.Visible)
                .OrderBy(item => item.Pane.PointToScreen(Point.Empty).Y)
                .ThenBy(item => item.Pane.PointToScreen(Point.Empty).X).ToArray();
        }

        private static bool CanExecuteBatch(Workspace item)
        {
            var ssh = item.InputProcess as SshTerminal;
            return CanInsertShortcut(item) && !item.AutoReconnecting && item.View.CanExecuteBatchCommand &&
                (ssh == null || (!ssh.AwaitingAuthentication && ssh.Zmodem == null));
        }

        private void ExecuteBatchCommand()
        {
            ExecuteBatchCommand(null);
        }

        private void ExecuteBatchCommand(CommandShortcut shortcut)
        {
            var terminals = VisibleBatchTerminals();
            if (terminals.Length < 2) return;
            bool terminalFlow = shortcut != null && shortcut.TerminalFlow;
            Func<Workspace, bool> ready = item => CanExecuteBatch(item) && (!terminalFlow || item.View.CanStartTerminalFlow);
            var eligible = terminals.Select(ready).ToArray();
            int listHeight = Math.Min(terminals.Length, PaneLayout.MaxPanes) * Math.Max(23, Font.Height + 5) + 8;
            int commandHeight = shortcut == null ? 37 : 100;
            int inputHeight = commandHeight + 40 + listHeight;
            var fields = new TableLayoutPanel { Height = inputHeight, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty };
            fields.RowStyles.Add(new RowStyle(SizeType.Absolute, commandHeight));
            fields.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));
            fields.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var command = new CommandTextBox { AccessibleName = "批量命令", MaxLength = CommandShortcut.CommandLimit };
            command.SetPlaceholder("输入要执行的一行命令");
            TextBoxBase preview = command;
            if (shortcut != null)
                preview = new RichTextBox { Text = shortcut.Command, ReadOnly = true, DetectUrls = false,
                    WordWrap = true, ScrollBars = RichTextBoxScrollBars.Vertical, AccessibleName = "批量命令预览" };
            fields.Controls.Add(new DialogField(preview) { Dock = DockStyle.Fill }, 0, 0);
            var choices = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false,
                AccessibleName = "选择执行命令的终端", BorderStyle = BorderStyle.None };
            for (int index = 0; index < terminals.Length; index++)
                choices.Items.Add((index + 1) + "  ·  " + terminals[index].Pane.Text +
                    (eligible[index] ? "" : "（尚未就绪）"), eligible[index]);
            choices.ItemCheck += delegate(object sender, ItemCheckEventArgs args)
            {
                if (!eligible[args.Index]) args.NewValue = CheckState.Unchecked;
            };
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, WrapContents = false };
            var selectAll = Ui.Button("全选", ButtonKind.Secondary);
            var clear = Ui.Button("清空", ButtonKind.Secondary);
            selectAll.Size = clear.Size = new Size(72, 27);
            selectAll.Click += delegate { for (int index = 0; index < eligible.Length; index++) choices.SetItemChecked(index, eligible[index]); };
            clear.Click += delegate { for (int index = 0; index < eligible.Length; index++) choices.SetItemChecked(index, false); };
            actions.Controls.AddRange(new Control[] { selectAll, clear });
            fields.Controls.Add(actions, 0, 1);
            var frame = new ThemeFrame { Dock = DockStyle.Fill };
            frame.Controls.Add(choices);
            fields.Controls.Add(frame, 0, 2);
            using (var dialog = new FolderDialog("批量执行命令", "勾选要执行命令的终端。默认选中当前可用的分屏。",
                fields, "执行", 505, inputHeight + 4))
            {
                dialog.Shown += delegate { preview.Focus(); };
                dialog.Submit = delegate
                {
                    if (shortcut == null && (String.IsNullOrWhiteSpace(command.Text) || !CommandShortcut.IsSingleLine(command.Text)))
                    { dialog.ShowError("请输入一行命令。"); return false; }
                    if (choices.CheckedItems.Count == 0)
                    { dialog.ShowError("请选择至少一个可用终端。"); return false; }
                    return true;
                };
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                var selected = choices.CheckedIndices.Cast<int>().Select(index => terminals[index]).ToArray();
                var targets = selected.Select(item => new { Workspace = item, Process = item.InputProcess,
                    Revision = item.View.ConnectionRevision }).ToArray();
                Func<Workspace, bool> stillReady = item => targets.Any(target => target.Workspace == item &&
                    CanUseShortcutTarget(item, target.Process, target.Revision)) && ready(item);
                if (shortcut == null)
                {
                    SendBatchCommand(selected, stillReady, view => view.ExecuteBatchCommand(command.Text));
                    return;
                }
                WithShortcutVariables(shortcut, true,
                    variables => SendBatchCommand(selected, stillReady, PrepareBatchShortcut(shortcut, variables)));
            }
        }

        private void SendBatchCommand(Workspace[] selected, Func<Workspace, bool> ready, Func<TerminalView, bool> execute)
        {
            if (execute == null) return;
            int sent = selected.Count(item => ready(item) && execute(item.View));
            status.Text = "已向 " + sent + " 个终端发送命令" +
                (sent == selected.Length ? "。" : "，" + (selected.Length - sent) + " 个终端未就绪。");
        }

        private Func<TerminalView, bool> PrepareBatchShortcut(CommandShortcut shortcut, Dictionary<string, string> variables)
        {
            if (shortcut.TerminalFlow)
            {
                try
                {
                    var flow = ShortcutTerminalFlow.Parse(shortcut.Command, variables);
                    return view => view.StartTerminalFlow(flow.NewRun(), false);
                }
                catch (InvalidDataException error) { Warn(error.Message); return null; }
            }
            var commands = shortcut.ExpandCommands(variables);
            if (commands == null)
            {
                Warn("替换变量后的命令为空或过长，请检查快捷命令。");
                return null;
            }
            if (commands.Length == 1) return view => view.ExecuteBatchCommand(commands[0]);
            return view => view.StartShortcutSequence(commands, true, false);
        }

        private ToolStripMenuItem TabArrangementMenu(PaneLayout source)
        {
            var layout = new ToolStripMenuItem("标签排列");
            var active = CurrentWorkspace(source);
            AddTabArrangement(layout, active, "左右并排", PaneArrangement.SideBySide);
            AddTabArrangement(layout, active, "上下排列", PaneArrangement.Stacked);
            AddTabArrangement(layout, active, "网格排列", PaneArrangement.Grid);
            layout.DropDownItems.Add(new ToolStripSeparator());
            var merge = ArrangementItem(layout, "合并标签组（取消排列）", CancelTabArrangement);
            merge.Enabled = tabs.Arrangement != PaneArrangement.Single;
            return layout;
        }

        private void AddTabArrangement(ToolStripMenuItem parent, Workspace source, string text, PaneArrangement arrangement)
        {
            var choice = ArrangementItem(parent, text, delegate
            {
                ActivateWorkspace(source);
                tabs.Arrange(arrangement);
                FocusWorkspace(Active);
                UpdateActions();
            });
            choice.Checked = tabs.Arrangement == arrangement;
            choice.Enabled = tabs.Count > 1;
        }

        private void CancelTabArrangement()
        {
            tabs.Arrange(PaneArrangement.Single);
            FocusWorkspace(Active);
            UpdateActions();
        }

        private static ToolStripMenuItem ArrangementItem(ToolStripMenuItem parent, string text, Action action)
        {
            var item = new ToolStripMenuItem(text);
            item.Click += delegate { action(); };
            parent.DropDownItems.Add(item);
            return item;
        }

        private bool CanSplitTerminal(Workspace workspace)
        {
            return !closing && !workspace.Closing && workspaces.ContainsKey(workspace.Pane) &&
                workspace.Page.PaneCount < PaneLayout.MaxPanes && tabs.VisiblePaneCount < PaneLayout.MaxPanes &&
                (workspace.Local || workspace.Serial != null || workspace.Process is TelnetTerminal ||
                    (workspace.Access != null && workspace.Process.Ready));
        }

        private void SplitTerminal(Workspace workspace, bool sideBySide)
        {
            if (!CanSplitTerminal(workspace)) return;
            try
            {
                if (workspace.Local)
                {
                    var shell = ((LocalTerminal)workspace.Process).Shell;
                    OpenProcess(LocalTabTitle(shell), new LocalTerminal(shell), null, null, workspace, sideBySide);
                }
                else if (workspace.Process is TelnetTerminal)
                    OpenProcess(workspace.Pane.Text, new TelnetTerminal(workspace.Profile), null, workspace.Profile.Copy(), workspace, sideBySide);
                else if (workspace.Serial != null)
                {
                    if (!ConfigureSerialSplit(workspace, sideBySide)) return;
                }
                else
                {
                    var access = workspace.Access.Retain();
                    try
                    {
                        OpenProcess(workspace.Pane.Text, new SshTerminal(access), access, workspace.Profile.Copy(), workspace, sideBySide);
                    }
                    catch { access.Dispose(); throw; }
                }
            }
            catch (Exception ex) { Warn(ex.Message); }
        }

        private bool ConfigureSerialSplit(Workspace source, bool sideBySide)
        {
            var profile = source.Serial.CaptureProfile(source.Pane.Text);
            using (var dialog = new ProfileDialog(profile, IsAvailablePort, "拆分 Console 终端"))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK || !CanSplitTerminal(source)) return false;
                OpenSerial(dialog.Profile, source, sideBySide);
                return true;
            }
        }
    }
}
