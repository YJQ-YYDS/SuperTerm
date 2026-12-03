using System;
using System.Drawing;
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
            RefreshCommandShortcuts();
            return shortcutBar;
        }

        private void UpdateCommandShortcutVisibility(Workspace workspace)
        {
            bool visible = !hideCommandShortcutBar && workspace != null && workspace.View != null && !workspace.Closing;
            if (shortcutBar == null || shortcutBarVisible == visible) return;
            shortcutBarVisible = visible;
            shortcutBar.Visible = visible;
            shortcutRow.Height = visible ? Math.Max(48, Font.Height * 2 + SystemInformation.HorizontalScrollBarHeight) : 0;
        }

        private void RefreshCommandShortcuts()
        {
            if (shortcutBar == null || closing) return;
            try { shortcutBar.SetEntries(commandShortcuts.Load()); }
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

        private void CommandShortcutMenu(ThemeButton source, CommandShortcut entry, Point at)
        {
            var menu = Ui.FieldMenu(false);
            MenuItem(menu, "编辑…", () => EditCommandShortcut(entry));
            MenuItem(menu, "删除…", () => ChangeCommandShortcuts(() => CommandShortcutEditor.Delete(this, commandShortcuts, entry)));
            menu.Items.Add(new ToolStripSeparator());
            MenuItem(menu, "快捷命令管理…", () => ShowCommandShortcuts(this));
            // Activating a modal editor can reload the bar, so the menu uses the stable bar as owner.
            ShowMenu(menu, shortcutBar, shortcutBar.PointToClient(source.PointToScreen(at)));
        }

        private void InsertCommandShortcut(CommandShortcut entry)
        {
            var target = Active;
            if (!CanInsertShortcut(target))
            {
                status.Text = "当前终端无法填入命令。";
                return;
            }
            var view = target.View;
            if (entry.ForAuthentication)
            {
                if (!view.CanSubmitPassword)
                {
                    status.Text = "请在终端出现密码提示时点击此快捷项。";
                    return;
                }
                try
                {
                    status.Text = view.SubmitPassword(entry.LoadPassword()) ? "已提交密码。" : "请在终端出现密码提示时点击此快捷项。";
                }
                catch (CryptographicException) { status.Text = "当前 Windows 账户无法读取此密码，请编辑快捷项重新保存。"; }
                return;
            }
            if (view.ShortcutState == ShortcutPromptState.Protected)
            {
                if (MessageBox.Show(this, "终端正在等待密码、口令或验证码。将这条快捷命令的内容填到当前认证提示？\r\n\r\n填入后请按回车提交。",
                        "填入认证提示", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    return;
                if (Active == target && CanInsertShortcut(target) && view.InsertAuthenticationInput(entry.Command))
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
                using (var preview = new TextBox { Text = entry.Command, ReadOnly = true, Multiline = true,
                    ScrollBars = ScrollBars.Vertical, Height = 33, AccessibleName = "快捷命令预览" })
                using (var dialog = new FolderDialog("快捷命令预览", "请确认当前终端已回到命令行提示符。", new DialogField(preview),
                    entry.AutoExecute ? "执行" : "填入"))
                    confirmed = dialog.ShowDialog(this) == DialogResult.OK;
                if (!confirmed || Active != target || !CanInsertShortcut(target)) return;
            }
            if (!view.InsertCommand(entry.Command, confirmed, entry.AutoExecute))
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
