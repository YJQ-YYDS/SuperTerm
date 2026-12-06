using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Renci.SshNet.Common;

namespace SuperTerm
{
    internal sealed class SshChallengeDialog : ThemeWindow
    {
        public SshChallengeDialog(string endpoint, AuthenticationPromptEventArgs challenge, CancellationToken cancellationToken)
            : this(endpoint, challenge, cancellationToken, null) { }

        public SshChallengeDialog(string endpoint, AuthenticationPromptEventArgs challenge, CancellationToken cancellationToken,
            string mfaNotice) : base(false)
        {
            Text = "SSH 交互认证";
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            var prompts = challenge.Prompts.ToArray();
            ClientSize = new Size(555, Math.Min(500, 154 + prompts.Length * 72 + (mfaNotice == null ? 0 : 42)));

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4,
                Padding = new Padding(16, 0, 16, 8) };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            layout.Controls.Add(Caption(Text, false), 0, 0);
            var user = Ui.Label(endpoint, Ui.Muted);
            user.AutoSize = false;
            user.AutoEllipsis = true;
            user.Dock = DockStyle.Fill;
            layout.Controls.Add(user, 0, 1);

            var fields = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
                WrapContents = false, AutoScroll = true, Padding = new Padding(0, 0, 8, 0) };
            layout.Controls.Add(fields, 0, 2);
            if (mfaNotice != null)
            {
                var notice = PromptLabel(mfaNotice);
                notice.ForeColor = Ui.Red;
                fields.Controls.Add(notice);
            }
            if (!String.IsNullOrWhiteSpace(challenge.Instruction))
                fields.Controls.Add(PromptLabel(challenge.Instruction));
            var responses = new TextBox[prompts.Length];
            for (int index = 0; index < prompts.Length; index++)
            {
                var item = prompts[index];
                fields.Controls.Add(PromptLabel(item.Request));
                var input = new TextBox { UseSystemPasswordChar = !item.IsEchoed,
                    MaxLength = 4096, AccessibleName = item.Request };
                responses[index] = input;
                fields.Controls.Add(new DialogField(input) { Anchor = AnchorStyles.Top | AnchorStyles.Left, Width = 485 });
            }

            var commands = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
            var submit = Ui.Button("继续", ButtonKind.Primary);
            var cancel = Ui.Button("取消", ButtonKind.Secondary);
            submit.Size = cancel.Size = new Size(80, 30);
            cancel.DialogResult = DialogResult.Cancel;
            cancel.Click += delegate { Close(); };
            submit.Click += delegate
            {
                if (cancellationToken.IsCancellationRequested) { Close(); return; }
                for (int index = 0; index < prompts.Length; index++) prompts[index].Response = responses[index].Text;
                DialogResult = DialogResult.OK;
                Close();
            };
            commands.Controls.AddRange(new Control[] { submit, cancel });
            layout.Controls.Add(commands, 0, 3);
            Controls.Add(layout);
            AcceptButton = submit;
            CancelButton = cancel;

            var checkCancellation = new System.Windows.Forms.Timer { Interval = 150 };
            checkCancellation.Tick += delegate
            {
                if (cancellationToken.IsCancellationRequested) Close();
            };
            Shown += delegate
            {
                checkCancellation.Start();
                responses[0].Focus();
            };
            Disposed += delegate { checkCancellation.Dispose(); };
        }

        private static Label PromptLabel(string text)
        {
            var label = Ui.Label(text, Ui.Muted);
            label.MaximumSize = new Size(485, 0);
            return label;
        }
    }
}
