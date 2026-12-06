using System;
using System.Text;
using System.Text.RegularExpressions;

namespace SuperTerm
{
    // Match only the command issued by the current request. Keep all unmatched device output.
    internal sealed class SerialSizeEcho
    {
        private static readonly Regex KernelLine = new Regex(@"\A\[[ \t]*\d+\.\d+\][ \t]");
        private readonly string command;
        private readonly string prompt;
        private readonly string marker;
        private readonly StringBuilder pending = new StringBuilder();
        private readonly StringBuilder interruption = new StringBuilder();
        private int position;
        private bool commandMatched, interrupted, done;

        public SerialSizeEcho(string command, string prompt, string token)
        {
            this.command = command;
            this.prompt = prompt;
            marker = "\x001b]1337;STSize=" + token + ":";
        }

        public string Filter(string input)
        {
            if (done) return input;
            var visible = new StringBuilder(input.Length);
            int index = 0;
            for (; index < input.Length && !commandMatched; index++)
            {
                char value = input[index];
                if (interruption.Length != 0 || value == '[' && position >= 16 && value != command[position])
                {
                    interruption.Append(value);
                    if (value == '\n' || interruption.Length >= 2048)
                    {
                        string line = interruption.ToString();
                        interruption.Clear();
                        if (KernelLine.IsMatch(line))
                        {
                            interrupted = true;
                            visible.Append(line);
                        }
                        else
                        {
                            visible.Append(pending);
                            visible.Append(line);
                            pending.Clear();
                            position = 0;
                        }
                    }
                    continue;
                }
                if (value == command[position])
                {
                    pending.Append(value);
                    position++;
                    if (position == command.Length)
                    {
                        pending.Clear();
                        commandMatched = true;
                    }
                }
                else if (position != 0 && (value == '\r' || value == '\n') &&
                    pending.Length < command.Length * 3)
                {
                    pending.Append(value);
                }
                else if (position > 1 && value == command[position - 1] &&
                    pending.Length != 0 && pending[pending.Length - 1] == '\r')
                {
                    // Readline can reprint the first character after a wrap.
                    pending.Append(value);
                }
                else
                {
                    visible.Append(pending);
                    pending.Clear();
                    position = 0;
                    if (value == command[0])
                    {
                        pending.Append(value);
                        position = 1;
                    }
                    else visible.Append(value);
                }
            }
            if (!commandMatched) return visible.ToString();
            if (interrupted)
            {
                visible.Append(input, index, input.Length - index);
                done = true;
                return visible.ToString();
            }

            pending.Append(input, index, input.Length - index);
            StringBuilder controls;
            int consumed;
            if (MatchPrompt(out controls, out consumed))
            {
                visible.Append(controls);
                visible.Append(pending.ToString(consumed, pending.Length - consumed));
                pending.Clear();
                done = true;
            }
            else if (consumed < 0)
            {
                visible.Append(Flush());
            }
            return visible.ToString();
        }

        public string Flush()
        {
            done = true;
            string output = pending.ToString() + interruption.ToString();
            pending.Clear();
            interruption.Clear();
            return output;
        }

        private bool MatchPrompt(out StringBuilder controls, out int consumed)
        {
            controls = new StringBuilder();
            consumed = 0;
            if (pending.Length > 1024) { consumed = -1; return false; }
            int promptIndex = 0;
            bool lineBreak = false;
            bool confirmed = false;
            for (int index = 0; index < pending.Length;)
            {
                char value = pending[index];
                if (promptIndex == 0 && (value == '\r' || value == '\n'))
                {
                    lineBreak = true;
                    index++;
                }
                else if (value == '\x1b')
                {
                    if (index + 1 == pending.Length) return false;
                    char kind = pending[index + 1];
                    int end = index + 2;
                    if (kind == ']')
                    {
                        int available = Math.Min(pending.Length - index, marker.Length);
                        if (!String.Equals(pending.ToString(index, available), marker.Substring(0, available),
                            StringComparison.Ordinal)) break;
                        while (end < pending.Length && pending[end] != '\a') end++;
                        if (end == pending.Length) return false;
                        confirmed = true;
                    }
                    else if (kind == '[')
                    {
                        while (end < pending.Length && pending[end] >= ' ' && pending[end] < '@') end++;
                        if (end == pending.Length) return false;
                        string sequence = pending.ToString(index, end - index + 1);
                        if (pending[end] != 'm' && sequence != "\x001b[?2004h" && sequence != "\x001b[?2004l") break;
                    }
                    else break;
                    controls.Append(pending.ToString(index, end - index + 1));
                    index = end + 1;
                }
                else if (lineBreak && confirmed && promptIndex < prompt.Length && value == prompt[promptIndex])
                {
                    promptIndex++;
                    index++;
                    if (promptIndex == prompt.Length)
                    {
                        consumed = index;
                        return true;
                    }
                }
                else break;

                if (index == pending.Length) return false;
            }
            if (pending.Length != 0) consumed = -1;
            return false;
        }
    }
}
