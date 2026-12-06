using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed partial class MainWindow
    {
        private readonly CommandShortcutStore commandShortcuts = new CommandShortcutStore(ProfileStore.DataDirectory);
        private CommandShortcutBar shortcutBar;
        private RowStyle shortcutRow;
        private bool shortcutBarVisible;
        private bool hideCommandShortcutBar;
        private ShortcutVariablesWindow shortcutVariablesWindow;
        private CommandShortcutWindow shortcutManager;

        private Control BuildCommandShortcutBar()
        {
            shortcutBar = new CommandShortcutBar(() => EditCommandShortcut(null)) { Visible = false };
            shortcutBar.Insert += InsertCommandShortcut;
            shortcutBar.CreateContextMenu = CommandShortcutMenu;
            shortcutBar.Moved += (id, parent, anchor, after) =>
                ChangeCommandShortcuts(() => commandShortcuts.MoveTo(id, parent, anchor, after));
            shortcutBar.PreferredHeightChanged += UpdateShortcutBarHeight;
            RefreshCommandShortcuts();
            return shortcutBar;
        }

        private void UpdateCommandShortcutVisibility(Workspace workspace)
        {
            bool visible = !hideCommandShortcutBar && workspace != null && workspace.View != null && !workspace.Closing;
            if (shortcutBar == null || shortcutBarVisible == visible) return;
            shortcutBarVisible = visible;
            UpdateShortcutBarHeight();
            shortcutBar.Visible = visible;
        }

        private void UpdateShortcutBarHeight()
        {
            int height = shortcutBarVisible ? shortcutBar.ToolbarHeight : 0;
            if (shortcutRow.Height == height) return;
            shortcutRow.Height = height;
            if (shortcutBar.Parent != null) shortcutBar.Parent.PerformLayout();
        }

        private void RefreshCommandShortcuts()
        {
            if (shortcutBar == null || closing) return;
            try
            {
                var preferences = AppPreferences.Load();
                shortcutBar.CommandsPerRow = preferences.CommandShortcutsPerRow;
                shortcutBar.ShowCommandContent = preferences.ShowShortcutCommandContent;
                shortcutBar.SetEntries(commandShortcuts.Load());
            }
            catch (Exception error) { status.Text = "读取快捷命令失败 · " + error.Message; }
        }

        private static void RefreshCommandShortcutWindows()
        {
            foreach (var window in Application.OpenForms.OfType<MainWindow>().ToArray()) window.RefreshCommandShortcuts();
        }

        private void ChangeCommandShortcuts(Action edit)
        {
            try { edit(); RefreshCommandShortcutWindows(); }
            catch (Exception error) { Warn(error.Message); }
        }

        private void EditCommandShortcut(CommandShortcut current)
        {
            EditCommandShortcut(current, Guid.Empty);
        }

        private void EditCommandShortcut(CommandShortcut current, Guid parent)
        {
            try
            {
                CommandShortcutEditor.Edit(this, commandShortcuts, current, parent, id =>
                {
                    RefreshCommandShortcutWindows();
                    if (!closing && shortcutBar != null && !shortcutBar.IsDisposed) shortcutBar.Reveal(id);
                });
            }
            catch (Exception error) { Warn(error.Message); }
        }

        private void ShowCommandShortcuts(IWin32Window owner)
        {
            try
            {
                if (shortcutManager != null)
                {
                    shortcutManager.Activate();
                    return;
                }
                var window = new CommandShortcutWindow(commandShortcuts, RefreshCommandShortcutWindows);
                window.FormClosed += delegate { shortcutManager = null; };
                window.ShowNonModal(this);
                shortcutManager = window;
            }
            catch (Exception error) { Warn(error.Message); }
        }

        private ContextMenuStrip CommandShortcutMenu(CommandShortcut entry)
        {
            var menu = Ui.FieldMenu(false);
            menu.Name = "CommandShortcutContextMenu";
            if (entry != null && entry.IsFolder)
            {
                MenuItem(menu, "在此添加命令…", () => EditCommandShortcut(null, entry.Id));
                MenuItem(menu, "在此新建目录…", () => EditCommandFolder(null, entry.Id));
                MenuItem(menu, "重命名目录…", () => EditCommandFolder(entry, entry.ParentId));
                MenuItem(menu, "导出目录…", () => ExportCommandShortcut(entry.Id, true));
                MenuItem(menu, "删除目录…", () => ChangeCommandShortcuts(() => CommandShortcutWindow.DeleteFolder(this, commandShortcuts, entry)));
                menu.Items.Add(new ToolStripSeparator());
            }
            else if (entry != null)
            {
                if (VisibleBatchTerminals().Length > 1 && !entry.ForAuthentication && !entry.ShellScript)
                    MenuItem(menu, "批量执行命令…", () => ExecuteBatchCommand(entry));
                MenuItem(menu, "编辑…", () => EditCommandShortcut(entry));
                MenuItem(menu, "删除…", () => ChangeCommandShortcuts(() => CommandShortcutEditor.Delete(this, commandShortcuts, entry)));
                MenuItem(menu, "导出此快捷命令…", () => ExportCommandShortcut(entry.Id), !entry.ForAuthentication);
                menu.Items.Add(new ToolStripSeparator());
            }
            else
            {
                MenuItem(menu, "新建快捷命令…", () => EditCommandShortcut(null));
                MenuItem(menu, "新建命令目录…", () => EditCommandFolder(null, Guid.Empty));
                menu.Items.Add(new ToolStripSeparator());
            }
            MenuItem(menu, "快捷命令管理…", () => ShowCommandShortcuts(this));
            return menu;
        }

        private void EditCommandFolder(CommandShortcut folder, Guid parent)
        {
            ChangeCommandShortcuts(() => CommandShortcutWindow.EditFolder(this, commandShortcuts, folder, parent,
                delegate(Guid? id) { if (id.HasValue) { RefreshCommandShortcutWindows(); shortcutBar.Reveal(id.Value); } }));
        }

        private void ExportCommandShortcut(Guid id, bool folder = false)
        {
            try
            {
                var snapshot = commandShortcuts.Exportable(new HashSet<Guid> { id });
                if (snapshot.Length == 0) { status.Text = "快捷命令已删除或无法导出。"; return; }
                if (CommandShortcutWindow.ExportFile(this, snapshot, folder))
                    status.Text = folder ? "已导出命令目录" : "已导出 1 条快捷命令";
            }
            catch (Exception error) { Warn(error.Message); }
        }

        private void InsertCommandShortcut(CommandShortcut entry, bool focusTerminal)
        {
            if (entry.IsFolder) return;
            if (entry.ShellScript)
            {
                status.Text = "此快捷项使用旧版 Shell 脚本，请编辑为逐行命令或终端流程后再运行。";
                return;
            }
            var target = Active;
            if (!CanInsertShortcut(target))
            {
                status.Text = "当前终端无法填入命令。";
                return;
            }
            var view = target.View;
            if (entry.ForAuthentication)
            {
                try
                {
                    status.Text = view.SubmitPassword(entry.LoadPassword(), focusTerminal) ? "已向当前终端提交密码。" : "当前终端无法提交密码。";
                }
                catch (CryptographicException) { status.Text = "当前 Windows 账户无法读取此密码，请编辑快捷项重新保存。"; }
                return;
            }
            var process = target.InputProcess;
            int revision = view.ConnectionRevision;
            WithShortcutVariables(entry, entry.StartsAutomatically, delegate(Dictionary<string, string> variables)
            {
                if (!CanUseShortcutTarget(target, process, revision))
                {
                    status.Text = "原终端已关闭或连接已变化，请重新选择快捷命令。";
                    return;
                }
                if (focusTerminal || Active != target) ActivateWorkspace(target);
                SubmitCommandShortcut(entry, target, variables, focusTerminal);
            });
        }

        private void WithShortcutVariables(CommandShortcut entry, bool execute, Action<Dictionary<string, string>> submit)
        {
            if (closing) return;
            Dictionary<string, string> variables;
            if (!CommandShortcut.TryReadVariables(entry.Variables, out variables))
            {
                status.Text = "快捷命令的变量配置无效。";
                return;
            }
            var missing = entry.UnfilledVariables(variables);
            if (missing.Length == 0)
            {
                submit(variables);
                return;
            }
            if (shortcutVariablesWindow != null)
            {
                shortcutVariablesWindow.Activate();
                return;
            }

            var dialog = new ShortcutVariablesWindow(missing, variables, execute);
            shortcutVariablesWindow = dialog;
            dialog.FormClosed += delegate
            {
                shortcutVariablesWindow = null;
                if (dialog.Submitted && IsHandleCreated && !Disposing && !closing)
                    BeginInvoke(new Action(() => { if (!closing && !IsDisposed) submit(variables); }));
            };
            dialog.Show(this);
        }

        private bool CanUseShortcutTarget(Workspace target, InteractiveSession process, int revision)
        {
            return !closing && CanInsertShortcut(target) && workspaces.ContainsKey(target.Pane) &&
                target.InputProcess == process && target.View.ConnectionRevision == revision;
        }

        private void SubmitCommandShortcut(CommandShortcut entry, Workspace target, Dictionary<string, string> variables, bool focusTerminal)
        {
            var view = target.View;
            if (entry.TerminalFlow)
            {
                try
                {
                    if (!view.StartTerminalFlow(ShortcutTerminalFlow.Parse(entry.Command, variables), focusTerminal))
                        status.Text = "请在没有输入内容的 Bash 或 sh 命令提示符处启动终端流程。";
                }
                catch (InvalidDataException error) { status.Text = error.Message; }
                return;
            }
            var commands = entry.ExpandCommands(variables);
            if (commands == null)
            {
                status.Text = "替换变量后的命令为空或过长，请检查快捷命令。";
                return;
            }
            if (commands.Length > 1)
            {
                if (!view.StartShortcutSequence(commands, entry.AutoExecute, focusTerminal))
                    status.Text = "请在没有输入内容的命令行提示符处启动多条命令。";
                return;
            }
            string command = commands[0];
            if (view.ShortcutState == ShortcutPromptState.Protected)
            {
                if (MessageBox.Show(this, "终端正在等待密码、口令或验证码。将这条快捷命令的内容填到当前认证提示？\r\n\r\n填入后请按回车提交。",
                        "填入认证提示", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    return;
                if (Active == target && CanInsertShortcut(target) && view.InsertAuthenticationInput(command))
                    status.Text = "已填入认证内容，按回车提交。";
                else status.Text = "当前认证提示已变化，请重新检查。";
                return;
            }
            if (entry.AutoExecute && view.HasShortcutDraft)
            {
                status.Text = "请先清空当前命令行，再执行快捷命令。";
                if (focusTerminal) view.Focus();
                return;
            }
            bool confirmed = false;
            if (view.ShortcutState == ShortcutPromptState.Uncertain)
            {
                const int previewHeight = 106;
                using (var preview = new RichTextBox { Text = command, ReadOnly = true, DetectUrls = false,
                    WordWrap = true, ScrollBars = RichTextBoxScrollBars.Vertical, AccessibleName = "快捷命令预览" })
                using (var dialog = new FolderDialog("快捷命令预览", "请确认当前终端已回到命令行提示符。",
                    new DialogField(preview) { Height = previewHeight }, entry.AutoExecute ? "执行" : "填入", 550, previewHeight + 4))
                    confirmed = dialog.ShowDialog(this) == DialogResult.OK;
                if (!confirmed || Active != target || !CanInsertShortcut(target)) return;
            }
            if (!view.InsertCommand(command, confirmed, entry.AutoExecute, focusTerminal))
            {
                status.Text = "当前终端无法填入命令。";
                return;
            }
            status.Text = entry.AutoExecute ? "已发送快捷命令。" : "已填入命令，按回车执行。";
        }

        private static bool CanInsertShortcut(Workspace target)
        {
            return target != null && target.View != null && !target.Closing && !target.Reconnecting &&
                (target.Serial != null ? target.Serial.TabState == SessionTabState.Ready :
                    target.InputProcess.Ready && (target.Fallback != null || !target.Ended));
        }
    }
}
