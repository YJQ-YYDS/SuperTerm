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

        private Control BuildCommandShortcutBar()
        {
            shortcutBar = new CommandShortcutBar(() => EditCommandShortcut(null)) { Visible = false };
            shortcutBar.Insert += InsertCommandShortcut;
            shortcutBar.MenuRequested += CommandShortcutMenu;
            shortcutBar.Reordered += (id, anchor) => ChangeCommandShortcuts(() => commandShortcuts.Move(id, anchor, false));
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
                shortcutBar.CommandsPerRow = AppPreferences.Load().CommandShortcutsPerRow;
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
            try
            {
                var id = CommandShortcutEditor.Edit(this, commandShortcuts, current);
                if (!id.HasValue) return;
                RefreshCommandShortcutWindows();
                shortcutBar.Reveal(id.Value);
            }
            catch (Exception error) { Warn(error.Message); }
        }

        private void ShowCommandShortcuts(IWin32Window owner)
        {
            try
            {
                using (var window = new CommandShortcutWindow(commandShortcuts, RefreshCommandShortcutWindows)) window.ShowDialog(owner);
            }
            catch (Exception error) { Warn(error.Message); }
        }

        private void CommandShortcutMenu(CommandShortcut entry, Point at)
        {
            var menu = Ui.FieldMenu(false);
            menu.Name = "CommandShortcutContextMenu";
            if (entry != null)
            {
                MenuItem(menu, "编辑…", () => EditCommandShortcut(entry));
                MenuItem(menu, "删除…", () => ChangeCommandShortcuts(() => CommandShortcutEditor.Delete(this, commandShortcuts, entry)));
                MenuItem(menu, "导出此快捷命令…", () => ExportCommandShortcut(entry.Id), !entry.ForAuthentication);
                menu.Items.Add(new ToolStripSeparator());
            }
            MenuItem(menu, "快捷命令管理…", () => ShowCommandShortcuts(this));
            // Activating a modal editor can reload the bar, so the menu uses the stable bar as owner.
            ShowMenu(menu, shortcutBar, at);
        }

        private void ExportCommandShortcut(Guid id)
        {
            try
            {
                var snapshot = commandShortcuts.Exportable(new HashSet<Guid> { id });
                if (snapshot.Length == 0) { status.Text = "快捷命令已删除或无法导出。"; return; }
                if (CommandShortcutWindow.ExportFile(this, snapshot)) status.Text = "已导出 1 条快捷命令";
            }
            catch (Exception error) { Warn(error.Message); }
        }

        private void InsertCommandShortcut(CommandShortcut entry)
        {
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
                    status.Text = view.SubmitPassword(entry.LoadPassword()) ? "已向当前终端提交密码。" : "当前终端无法提交密码。";
                }
                catch (CryptographicException) { status.Text = "当前 Windows 账户无法读取此密码，请编辑快捷项重新保存。"; }
                return;
            }
            Dictionary<string, string> variables;
            if (!CommandShortcut.TryReadVariables(entry.Variables, out variables))
            {
                status.Text = "快捷命令的变量配置无效。";
                return;
            }
            var missing = entry.UnfilledVariables(variables);
            if (missing.Length != 0)
            {
                using (var dialog = new ShortcutVariablesWindow(missing, variables, entry.StartsAutomatically))
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                if (Active != target || !CanInsertShortcut(target)) return;
            }
            if (entry.TerminalFlow)
            {
                try
                {
                    if (!view.StartTerminalFlow(ShortcutTerminalFlow.Parse(entry.Command, variables)))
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
                if (!view.StartShortcutSequence(commands, entry.AutoExecute))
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
                view.Focus();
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
            if (!view.InsertCommand(command, confirmed, entry.AutoExecute))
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
