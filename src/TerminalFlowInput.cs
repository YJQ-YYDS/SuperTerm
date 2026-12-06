using System;
using System.Drawing;
using System.Text.RegularExpressions;

namespace SuperTerm
{
    internal sealed partial class TerminalView
    {
        private static readonly Regex SshFailure = new Regex(
            @"(?:^|\n)(?:ssh:|[^\r\n]*Permission denied \(|Host key verification failed|Connection (?:closed|reset) by)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private ShortcutTerminalFlow terminalFlow;
        private string flowCommand, flowOriginalPrompt;
        private long flowStartRow;
        private int flowStartColumn, flowOutputAt;
        private bool flowInteracting, flowObservedOutput;

        internal bool CanStartTerminalFlow { get { return connected && TerminalPrompt.IsCleanPosixPrompt(buffer); } }

        public bool StartTerminalFlow(ShortcutTerminalFlow flow)
        {
            return StartTerminalFlow(flow, true);
        }

        internal bool StartTerminalFlow(ShortcutTerminalFlow flow, bool focus)
        {
            if (!CanStartTerminalFlow) return false;
            string command = flow.NextCommand(null);
            if (command == null) return false;
            CancelShortcutSequence(null);
            if (focus) Focus();
            terminalFlow = flow;
            SendFlowCommand(command);
            return true;
        }

        private void SendFlowCommand(string command)
        {
            flowCommand = command;
            flowStartRow = buffer.Shift + buffer.HistoryCount + buffer.Y;
            flowStartColumn = buffer.X;
            flowOriginalPrompt = CurrentFlowPrompt();
            flowInteracting = flowObservedOutput = false;
            flowOutputAt = Environment.TickCount;
            shortcutTimer.Start();
            SendTerminalInput(FormatCommandInput(command, true));
            ReportShortcutStatus("终端流程运行中，正在等待命令回显。");
        }

        private string CurrentFlowPrompt()
        {
            return TerminalPrompt.ReadBeforeCursor(buffer.GetRow(buffer.HistoryCount + buffer.Y), buffer.X);
        }

        private void ObserveFlowOutput()
        {
            if (buffer.Alternate || buffer.ScreenCleared)
            {
                CancelShortcutSequence("终端画面已切换，流程已停止。");
                return;
            }
            flowObservedOutput = true;
            flowOutputAt = Environment.TickCount;
            string prompt = CurrentFlowPrompt();
            bool interacting = ShortcutState == ShortcutPromptState.Protected ||
                prompt.IndexOf("yes/no", StringComparison.OrdinalIgnoreCase) >= 0;
            if (interacting && !flowInteracting)
                ReportShortcutStatus("请在终端完成交互输入，流程会等待命令提示符。");
            flowInteracting = interacting;
        }

        private void ObserveFlowInput(string value)
        {
            if (flowInteracting && value.IndexOf('\x03') < 0)
                flowOutputAt = Environment.TickCount;
            else
                CancelShortcutSequence("检测到手动输入，已停止终端流程。");
        }

        private void AdvanceTerminalFlow()
        {
            int quietTime = unchecked(Environment.TickCount - flowOutputAt);
            if (quietTime >= 120000)
            {
                CancelShortcutSequence("等待命令回显超时，流程已停止。");
                return;
            }
            if (!flowObservedOutput || flowInteracting || quietTime < 250 || !TerminalPrompt.CanInspect(buffer)) return;
            long first = flowStartRow - buffer.Shift;
            int promptRow = buffer.HistoryCount + buffer.Y;
            if (first < 0)
            {
                CancelShortcutSequence("本条命令的回显已超出终端保留范围，流程已停止。");
                return;
            }
            if (promptRow <= first) return;

            var line = buffer.GetRow(promptRow);
            for (int column = buffer.X; column < line.Length; column++)
                if (line[column].Trailing || !String.IsNullOrWhiteSpace(line[column].Text)) return;

            string prompt = CurrentFlowPrompt();
            int promptLineStart = promptRow;
            while (promptLineStart > first && buffer.ContinuesOnNextRow(buffer.GetDisplayRow(promptLineStart - 1)))
                promptLineStart--;
            if (promptLineStart < promptRow)
            {
                int column = promptLineStart == first ? flowStartColumn : 0;
                prompt = BuildCopyText(new Point(column, promptLineStart), new Point(0, promptRow - 1), true) + prompt;
            }
            string trailingOutput = "";
            // A command can print its last bytes without a newline, then the shell appends its prompt.
            // Only split the line when the exact prompt seen before sending the command is present.
            if (prompt.EndsWith(flowOriginalPrompt, StringComparison.Ordinal))
            {
                trailingOutput = prompt.Substring(0, prompt.Length - flowOriginalPrompt.Length);
                prompt = flowOriginalPrompt;
            }
            else
            {
                if (!TerminalPrompt.IsCleanPosixPrompt(buffer)) return;
                promptLineStart = promptRow;
                prompt = CurrentFlowPrompt();
            }

            string output = promptLineStart == first ? "" :
                BuildCopyText(new Point(flowStartColumn, (int)first), new Point(0, promptLineStart - 1), true);
            if (trailingOutput.Length != 0)
            {
                if (promptLineStart > first) output += "\n";
                output += trailingOutput;
            }
            int endOfFirstLine = output.IndexOf('\n');
            string firstLine = endOfFirstLine < 0 ? output : output.Substring(0, endOfFirstLine);
            if (firstLine.Trim() == flowCommand.Trim())
                output = endOfFirstLine < 0 ? "" : output.Substring(endOfFirstLine + 1);
            output = output.Replace("\r\n", "\n");
            if (QuickCommandHint.CommandWord(flowCommand).Equals("ssh", StringComparison.OrdinalIgnoreCase) &&
                (prompt.Trim() == flowOriginalPrompt.Trim() || SshFailure.IsMatch(output)))
            {
                CancelShortcutSequence("未确认 SSH 已进入目标终端，流程已停止。");
                return;
            }
            try
            {
                string next = terminalFlow.NextCommand(output);
                if (next == null) CancelShortcutSequence("终端流程已结束。");
                else SendFlowCommand(next);
            }
            catch (RegexMatchTimeoutException)
            {
                CancelShortcutSequence("匹配终端回显超时，流程已停止。");
            }
        }
    }
}
