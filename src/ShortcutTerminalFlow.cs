using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace SuperTerm
{
    internal sealed class ShortcutTerminalFlow
    {
        private enum Kind { Command, Contains, Matches, Jump, Stop }

        private sealed class Step
        {
            public Kind Kind;
            public string Text;
            public Regex Pattern;
            public int Target;
        }

        private sealed class Branch
        {
            public Step Condition;
            public readonly List<Step> Exits = new List<Step>();
        }

        private readonly List<Step> steps;
        private int position;

        private ShortcutTerminalFlow(List<Step> steps) { this.steps = steps; }

        public ShortcutTerminalFlow NewRun() { return new ShortcutTerminalFlow(steps); }

        public static ShortcutTerminalFlow Parse(string text, Dictionary<string, string> variables)
        {
            var steps = new List<Step>();
            var branches = new Stack<Branch>();
            bool hasCommand = false;
            int number = 0;
            foreach (string source in text.Split('\n'))
            {
                number++;
                string line = source.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                if (line[0] != '@')
                {
                    if (variables != null) line = SubstituteCommand(line, variables);
                    if (!CommandShortcut.IsSingleLine(line) || line.Length > CommandShortcut.CommandLimit)
                        throw InvalidLine(number, "命令过长或包含控制字符。");
                    steps.Add(new Step { Kind = Kind.Command, Text = line });
                    hasCommand = true;
                    continue;
                }

                string word = QuickCommandHint.CommandWord(line);
                string argument = line.Substring(word.Length).Trim();
                switch (word)
                {
                    case "@if":
                        branches.Push(new Branch { Condition = AddCondition(steps, argument, number) });
                        break;
                    case "@elif":
                    case "@else":
                        if (branches.Count == 0 || branches.Peek().Condition == null)
                            throw InvalidLine(number, "分支需位于 @if 内，且 @else 后只能结束该分支。");
                        var branch = branches.Peek();
                        var exit = new Step { Kind = Kind.Jump };
                        branch.Exits.Add(exit);
                        steps.Add(exit);
                        branch.Condition.Target = steps.Count;
                        if (word == "@else")
                        {
                            if (argument.Length != 0) throw InvalidLine(number, "@else 后无需参数。");
                            branch.Condition = null;
                        }
                        else branch.Condition = AddCondition(steps, argument, number);
                        break;
                    case "@endif":
                        if (branches.Count == 0 || argument.Length != 0)
                            throw InvalidLine(number, "@endif 需对应一个 @if，后面无需参数。");
                        var closed = branches.Pop();
                        if (closed.Condition != null) closed.Condition.Target = steps.Count;
                        foreach (var jump in closed.Exits) jump.Target = steps.Count;
                        break;
                    case "@stop":
                        if (argument.Length != 0) throw InvalidLine(number, "@stop 后无需参数。");
                        steps.Add(new Step { Kind = Kind.Stop });
                        break;
                    default:
                        throw InvalidLine(number, "未知流程指令 " + word + "。");
                }
            }
            if (branches.Count != 0) throw InvalidLine(number, "缺少 @endif。");
            if (!hasCommand) throw InvalidLine(number, "请至少填写一条终端命令。");
            return new ShortcutTerminalFlow(steps);
        }

        private static Step AddCondition(List<Step> steps, string argument, int number)
        {
            string word = QuickCommandHint.CommandWord(argument);
            string value = argument.Substring(word.Length).TrimStart();
            if (value.Length == 0 || (word != "contains" && word != "matches"))
                throw InvalidLine(number, "请输入 contains 文本 或 matches 正则表达式。");
            var step = new Step { Kind = Kind.Contains, Text = value };
            if (word == "matches")
            {
                try { step.Pattern = new Regex(value, RegexOptions.Multiline | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(150)); }
                catch (ArgumentException) { throw InvalidLine(number, "正则表达式无效。"); }
                step.Kind = Kind.Matches;
            }
            steps.Add(step);
            return step;
        }

        public string NextCommand(string output)
        {
            while (position < steps.Count)
            {
                var step = steps[position++];
                switch (step.Kind)
                {
                    case Kind.Command: return step.Text;
                    case Kind.Contains:
                        if (output == null || output.IndexOf(step.Text, StringComparison.Ordinal) < 0) position = step.Target;
                        break;
                    case Kind.Matches:
                        if (output == null || !step.Pattern.IsMatch(output)) position = step.Target;
                        break;
                    case Kind.Jump: position = step.Target; break;
                    case Kind.Stop: position = steps.Count; return null;
                }
            }
            return null;
        }

        private static InvalidDataException InvalidLine(int line, string error)
        {
            return new InvalidDataException("第 " + line + " 行 · " + error);
        }

        private static string SubstituteCommand(string command, Dictionary<string, string> variables)
        {
            if (variables.Count == 0) return command;
            var result = new StringBuilder();
            char quote = '\0';
            int position = 0;
            foreach (Match token in Regex.Matches(command, @"\\.|['""]|\$(?:\{([A-Za-z_][A-Za-z0-9_]*)\}|([A-Za-z_][A-Za-z0-9_]*))"))
            {
                result.Append(command, position, token.Index - position);
                string name = CommandShortcut.ReferenceName(token);
                string value;
                if (name.Length != 0 && quote != '\'' && variables.TryGetValue(name, out value))
                {
                    if (!CommandShortcut.IsSingleLine(value)) throw new InvalidDataException("终端流程变量请输入单行文本。");
                    if (quote == '"')
                        result.Append('"').Append(Quote(value)).Append('"');
                    else
                        result.Append(Quote(value));
                }
                else
                {
                    if (token.Length == 1 && (token.Value[0] == '\'' || token.Value[0] == '"'))
                    {
                        if (quote == '\0') quote = token.Value[0];
                        else if (quote == token.Value[0]) quote = '\0';
                    }
                    result.Append(token.Value);
                }
                position = token.Index + token.Length;
            }
            return result.Append(command, position, command.Length - position).ToString();
        }

        private static string Quote(string text) { return "'" + text.Replace("'", "'\"'\"'") + "'"; }
    }
}
