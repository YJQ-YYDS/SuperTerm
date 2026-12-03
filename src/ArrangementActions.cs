using System;
using System.Drawing;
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
            var cancelArrangementItem = new ToolStripMenuItem("取消标签排列");
            cancelArrangementItem.Click += delegate { CancelTabArrangement(); };
            menu.Items.Add(cancelArrangementItem);
            menu.Opening += delegate
            {
                ActivateWorkspace(workspace);
                across.Enabled = down.Enabled = automatic.Enabled = CanSplitTerminal(workspace);
                grid.Enabled = close.Enabled = !workspace.Closing && workspace.Page.PaneCount > 1;
                cancelArrangementItem.Visible = tabs.Arrangement != PaneArrangement.Single;
                layout.ToolTipText = workspace.Page.PaneCount >= PaneLayout.MaxPanes || tabs.VisiblePaneCount >= PaneLayout.MaxPanes
                    ? "最多同时排列 8 个终端" : "";
            };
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
