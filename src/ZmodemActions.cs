using System;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed partial class MainWindow
    {
        private bool choosingZmodem;

        private void ShowZmodemRequest(Workspace workspace, SshTerminal ssh)
        {
            var request = ssh.Zmodem;
            if (closing || choosingZmodem || request == null || request.Shown || request.Cancelled) return;
            request.Shown = true;
            choosingZmodem = true;
            BeginInvoke(new Action(() =>
            {
                try
                {
                    if (closing || workspace.Closing || ssh.Zmodem != request || request.Cancelled) return;
                    ActivateWorkspace(workspace);
                    string[] selected = null;
                    if (request.Upload)
                    {
                        using (var files = new OpenFileDialog { Multiselect = true, CheckFileExists = true, Title = "ZMODEM · 选择要上传的文件" })
                            if (files.ShowDialog(this) == DialogResult.OK) selected = files.FileNames;
                    }
                    else
                    {
                        using (var folder = new FolderBrowserDialog { Description = "ZMODEM · 选择下载文件的保存目录" })
                            if (folder.ShowDialog(this) == DialogResult.OK) selected = new[] { folder.SelectedPath };
                    }
                    if (selected == null) request.Cancelled = true;
                    else if (ssh.Zmodem == request && !request.Cancelled) request.Selection = selected;
                }
                finally { choosingZmodem = false; }
            }));
        }
    }
}
