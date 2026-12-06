using System;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed partial class TerminalView
    {
        private readonly Timer shortcutTimer = new Timer { Interval = 100 };
        private string[] shortcutCommands;
        private int nextShortcutCommand, shortcutOutputAt, shortcutRow;
        private long shortcutHistoryPosition;
        private bool shortcutWaitForEnter, shortcutReturned;
        private bool HasPendingShortcut { get { return shortcutCommands != null || terminalFlow != null; } }

        public event Action<string> ShortcutStatus;

        public bool StartShortcutSequence(string[] commands, bool execute)
        {
            return StartShortcutSequence(commands, execute, true);
        }

        internal bool StartShortcutSequence(string[] commands, bool execute, bool focus)
        {
            if (!connected || commands.Length < 2 || !TerminalPrompt.IsCleanShellPrompt(buffer)) return false;
            CancelShortcutSequence(null);
            if (focus) Focus();
            shortcutCommands = commands;
            nextShortcutCommand = 1;
            shortcutWaitForEnter = !execute;
            if (execute) WaitForShortcutPrompt();
            else ReportShortcutStatus("已填入第一条命令，按 Enter 开始依次执行。");
            SendTerminalInput(FormatCommandInput(commands[0], execute));
            return true;
        }

        private void WaitForShortcutPrompt()
        {
            shortcutRow = buffer.Y;
            shortcutHistoryPosition = buffer.Shift + buffer.HistoryCount;
            shortcutReturned = false;
            shortcutWaitForEnter = false;
            shortcutTimer.Stop();
            ReportShortcutStatus("已发送第 " + nextShortcutCommand + " / " + shortcutCommands.Length + " 条命令，等待终端提示符。");
        }

        private void ObserveShortcutOutput()
        {
            if (terminalFlow != null)
            {
                ObserveFlowOutput();
                return;
            }
            if (shortcutCommands == null) return;
            if (buffer.Alternate || buffer.ApplicationCursor || ShortcutState == ShortcutPromptState.Protected)
            {
                CancelShortcutSequence("终端已进入交互输入，已停止剩余快捷命令。");
                return;
            }
            if (shortcutWaitForEnter) return;
            // At the bottom of the screen, the next prompt can arrive on the same row as history grows.
            shortcutReturned |= buffer.Y != shortcutRow ||
                buffer.Shift + buffer.HistoryCount != shortcutHistoryPosition;
            shortcutOutputAt = Environment.TickCount;
            if (shortcutReturned && TerminalPrompt.IsCleanShellPrompt(buffer)) shortcutTimer.Start();
            else shortcutTimer.Stop();
        }

        private void AdvanceShortcutSequence()
        {
            if (terminalFlow != null)
            {
                AdvanceTerminalFlow();
                return;
            }
            if (unchecked(Environment.TickCount - shortcutOutputAt) < 100) return;
            shortcutTimer.Stop();
            if (shortcutCommands == null || !TerminalPrompt.IsCleanShellPrompt(buffer)) return;
            string command = shortcutCommands[nextShortcutCommand++];
            if (nextShortcutCommand == shortcutCommands.Length)
            {
                CancelShortcutSequence(null);
                ReportShortcutStatus("已发送全部快捷命令。");
            }
            else WaitForShortcutPrompt();
            SendTerminalInput(FormatCommandInput(command, true));
        }

        private void ObserveShortcutInput(string value)
        {
            if (terminalFlow != null)
            {
                ObserveFlowInput(value);
                return;
            }
            if (shortcutCommands == null) return;
            if (shortcutWaitForEnter && value == enter) WaitForShortcutPrompt();
            else CancelShortcutSequence("已停止剩余快捷命令。");
        }

        private void CancelShortcutSequence(string message)
        {
            if (!HasPendingShortcut) return;
            shortcutCommands = null;
            terminalFlow = null;
            shortcutTimer.Stop();
            if (message != null) ReportShortcutStatus(message);
        }

        private string FormatCommandInput(string text, bool execute)
        {
            string input = buffer.BracketedPaste ? "\x1b[200~" + text + "\x1b[201~" : text;
            return execute ? input + enter : input;
        }

        private void ReportShortcutStatus(string message)
        {
            if (ShortcutStatus != null) ShortcutStatus(message);
        }
    }
}
