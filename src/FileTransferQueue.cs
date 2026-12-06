using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using CancellationToken = System.Threading.CancellationToken;
using CancellationTokenSource = System.Threading.CancellationTokenSource;

namespace SuperTerm
{
    internal sealed partial class FileTransferPane
    {
        private readonly Queue<TransferJob> pendingTransfers = new Queue<TransferJob>();
        private readonly ListView transferList = new TransferListView { Dock = DockStyle.Fill, View = View.Details,
            FullRowSelect = true, MultiSelect = false, HeaderStyle = ColumnHeaderStyle.Nonclickable, BorderStyle = BorderStyle.None,
            AccessibleName = "传输任务", ShowItemToolTips = true };
        private readonly ThemeButton transferToggle = Ui.Button("传输队列", ButtonKind.Secondary, Glyph.FileTransfer);
        private readonly Timer transferTimer = new Timer { Interval = 250 };
        private TransferJob activeTransfer;
        private bool queueExpanded, transferQueueRunning, deferredBrowse;
        private string deferredDirectory;

        private sealed class TransferJob
        {
            private readonly object progressLock = new object();
            private long bytes, total;
            public readonly bool Upload;
            public readonly ListViewItem Row;
            public readonly Action<TransferJob> Execute;
            private readonly string name, source, target;
            public readonly Stopwatch Clock = new Stopwatch();
            public readonly TaskCompletionSource<int> Completion = new TaskCompletionSource<int>();
            private readonly CancellationTokenSource cancellation = new CancellationTokenSource();
            private Task cancelTask;
            public CancellationToken Cancellation { get; private set; }
            public bool Finished;
            public bool CancelRequested;
            public bool Retryable;
            public bool SkippedFile;
            public int SkippedLinks { get; private set; }
            public readonly List<string> SkippedLinkPaths = new List<string>();

            public TransferJob(bool upload, string name, string source, string target, long size, Action<TransferJob> execute)
            {
                Upload = upload;
                this.name = name;
                this.source = source;
                this.target = target;
                Cancellation = cancellation.Token;
                total = size;
                Execute = execute;
                Row = new ListViewItem(new[] { upload ? "上传" : "下载", name, "等待中", "—", "—", "—", target });
                Row.ToolTipText = source + "\r\n→ " + target;
                Row.Tag = this;
            }

            public void Cancel()
            {
                if (CancelRequested) return;
                CancelRequested = true;
                cancelTask = Task.Run(delegate
                {
                    try { cancellation.Cancel(); }
                    catch (ObjectDisposedException) { }
                });
            }

            public void SkipLink(string path)
            {
                SkippedLinks++;
                if (SkippedLinkPaths.Count < 8) SkippedLinkPaths.Add(path);
            }

            public void Finish()
            {
                Finished = true;
                if (cancelTask == null) cancellation.Dispose();
                else cancelTask.ContinueWith(task => cancellation.Dispose(), TaskScheduler.Default);
                Completion.TrySetResult(0);
            }

            public Action<long, long> FileProgress(bool folder = false)
            {
                long offset;
                lock (progressLock) offset = bytes;
                return (transferred, length) =>
                {
                    lock (progressLock)
                    {
                        bytes = Math.Max(bytes, offset + transferred);
                        if (!folder && length >= 0) total = length;
                    }
                };
            }

            public void ReadProgress(out long transferred, out long size)
            {
                lock (progressLock) { transferred = bytes; size = total; }
            }

            public TransferJob Retry()
            {
                long transferred, size;
                ReadProgress(out transferred, out size);
                return new TransferJob(Upload, name, source, target, size, Execute);
            }
        }

        private Control BuildTransferQueue()
        {
            transferList.Columns.Add("操作", 54);
            transferList.Columns.Add("文件", 197);
            transferList.Columns.Add("进度", 92);
            transferList.Columns.Add("已传输", 153);
            transferList.Columns.Add("速度", 94);
            transferList.Columns.Add("用时", 80);
            transferList.Columns.Add("目标", 225);
            var menu = Ui.FieldMenu(false);
            var cancel = new ToolStripMenuItem("取消任务");
            var retry = new ToolStripMenuItem("重试任务");
            transferList.MouseDown += delegate(object sender, MouseEventArgs args)
            {
                if (args.Button != MouseButtons.Right) return;
                var row = transferList.GetItemAt(args.X, args.Y);
                transferList.SelectedIndices.Clear();
                if (row == null) return;
                row.Selected = row.Focused = true;
            };
            cancel.Click += delegate
            {
                if (transferList.SelectedItems.Count == 0) return;
                var job = (TransferJob)transferList.SelectedItems[0].Tag;
                if (job.Finished || job.CancelRequested) return;
                if (job == activeTransfer) CancelActiveTransfer();
                else
                {
                    var remaining = pendingTransfers.Where(item => item != job).ToArray();
                    pendingTransfers.Clear();
                    foreach (var waiting in remaining) pendingTransfers.Enqueue(waiting);
                    job.Row.SubItems[2].Text = "已取消";
                    job.Finish();
                    UpdateQueueButton();
                }
            };
            menu.Items.Add(cancel);
            menu.Items.Add(retry);
            retry.Click += delegate
            {
                if (transferList.SelectedItems.Count == 0) return;
                var job = (TransferJob)transferList.SelectedItems[0].Tag;
                if (job.Finished && job.Retryable && remoteConnected && !closing)
                    EnqueueTransfers(new[] { job.Retry() });
            };
            menu.Opening += delegate
            {
                var job = transferList.SelectedItems.Count == 0 ? null : (TransferJob)transferList.SelectedItems[0].Tag;
                cancel.Enabled = job != null && !job.Finished && !job.CancelRequested;
                retry.Enabled = job != null && job.Finished && job.Retryable && remoteConnected && !closing;
            };
            transferList.ContextMenuStrip = menu;
            transferList.Disposed += delegate { menu.Dispose(); };
            transferTimer.Tick += delegate
            {
                if (activeTransfer != null) ShowTransferProgress(activeTransfer, false);
                UpdateQueueButton();
            };
            var frame = new ThemeFrame { Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 3) };
            frame.Controls.Add(transferList);
            return frame;
        }

        private void UpdateQueueButton()
        {
            int count = pendingTransfers.Count + (activeTransfer == null ? 0 : 1);
            string summary = count == 0 ? "传输队列" : "队列 " + count + " 项";
            long bytes, total;
            if (activeTransfer != null)
            {
                activeTransfer.ReadProgress(out bytes, out total);
                if (total > 0) summary += " · " + (int)Math.Min(99, bytes * 100D / total) + "%";
            }
            else if (transferList.Items.Cast<ListViewItem>().Any(item => ((TransferJob)item.Tag).Retryable))
                summary += " · 可重试";
            if (transferToggle.Text != summary) transferToggle.Text = summary;
            transferToggle.Active = queueExpanded;
        }

        private Task EnqueueTransfers(TransferJob[] jobs)
        {
            if (closing || !remoteConnected || jobs.Length == 0) return Task.FromResult(0);
            foreach (var job in jobs)
            {
                pendingTransfers.Enqueue(job);
                transferList.Items.Add(job.Row);
            }
            // Retain the most recent finished jobs while keeping every active and waiting job.
            int remove = transferList.Items.Count - pendingTransfers.Count - 100 - (activeTransfer == null ? 0 : 1);
            if (remove > 0)
                foreach (var row in transferList.Items.Cast<ListViewItem>().Where(item => ((TransferJob)item.Tag).Finished).Take(remove).ToArray())
                    transferList.Items.Remove(row);
            if (!queueExpanded) transferToggle.PerformClick();
            UpdateQueueButton();
            StartTransferQueue();
            return Task.WhenAll(jobs.Select(job => job.Completion.Task));
        }

        private sealed class TransferBatch
        {
            public int Uploaded, Downloaded, SkippedLinks, SkippedFiles;
            public Exception LastError;
        }

        private void StartTransferQueue()
        {
            if (busy || closing || !remoteConnected || pendingTransfers.Count == 0) return;
            busy = true;
            transferQueueRunning = true;
            protocol.Enabled = false;
            status.ForeColor = Ui.Muted;
            status.Text = "正在传输文件…";
            RunNextTransfer(new TransferBatch());
        }

        private void RunNextTransfer(TransferBatch batch)
        {
            if (closing || !remoteConnected || pendingTransfers.Count == 0)
            {
                if (closing || !remoteConnected || batch.Uploaded == 0 || deferredBrowse)
                {
                    FinishTransferBatch(batch);
                    return;
                }
                var selectedProtocol = SelectedProtocol;
                string directory = current;
                Queue(() => remote.List(directory, selectedProtocol, browseToken), (entries, error) =>
                {
                    if (!closing)
                    {
                        if (error != null) TransferFailed(batch, error);
                        else ApplyDirectory(entries);
                    }
                    FinishTransferBatch(batch);
                });
                return;
            }

            var job = activeTransfer = pendingTransfers.Dequeue();
            UpdateQueueButton();
            job.Clock.Start();
            ShowTransferProgress(job, false);
            transferTimer.Start();
            Queue(delegate { job.Cancellation.ThrowIfCancellationRequested(); job.Execute(job); return true; }, (result, error) =>
            {
                job.Clock.Stop();
                transferTimer.Stop();
                ShowTransferProgress(job, error == null && !job.SkippedFile);
                if (error == null && job.SkippedFile)
                {
                    batch.SkippedFiles++;
                    job.Row.SubItems[2].Text = "已跳过";
                    job.Row.ForeColor = Ui.Muted;
                }
                else if (error == null)
                {
                    if (job.Upload) batch.Uploaded++;
                    else batch.Downloaded++;
                    if (job.SkippedLinks != 0)
                    {
                        batch.SkippedLinks += job.SkippedLinks;
                        string skipped = "跳过 " + job.SkippedLinks + " 个链接";
                        job.Row.SubItems[2].Text = "部分完成";
                        job.Row.ForeColor = Ui.Muted;
                        job.Row.ToolTipText += "\r\n" + skipped + "\r\n" + String.Join("\r\n", job.SkippedLinkPaths);
                    }
                }
                else if (job.CancelRequested || error is OperationCanceledException)
                {
                    job.Row.SubItems[2].Text = "已取消";
                    job.Retryable = true;
                }
                else
                {
                    TransferFailed(batch, error);
                    job.Row.SubItems[2].Text = "失败";
                    job.Row.ForeColor = Ui.Red;
                    job.Row.ToolTipText += "\r\n" + error.Message;
                    job.Retryable = true;
                }
                activeTransfer = null;
                job.Finish();
                RunNextTransfer(batch);
            });
        }

        private void TransferFailed(TransferBatch batch, Exception error)
        {
            if (IsConnectionFailure(error)) remoteConnected = false;
            batch.LastError = error;
        }

        private void FinishTransferBatch(TransferBatch batch)
        {
            if (closing || !remoteConnected) EndWaitingTransfers(closing ? "已取消" : "连接中断");
            busy = false;
            transferQueueRunning = false;
            protocol.Enabled = address.Enabled = !closing;
            UpdateQueueButton();
            UpdateTransferButtons();
            if (closing) return;

            if (batch.Downloaded != 0 && localDirectory != null) BrowseLocal(localDirectory);
            if (batch.LastError != null) ShowError(batch.LastError);
            else if (batch.Uploaded != 0 || batch.Downloaded != 0)
            {
                string up = batch.Uploaded == 0 ? "" : "已上传 " + batch.Uploaded + " 个文件";
                string down = batch.Downloaded == 0 ? "" : "已下载 " + batch.Downloaded + " 个文件";
                status.Text = idleText = batch.Uploaded == 0 || batch.Downloaded == 0 ? up + down : up + " · " + down;
                if (batch.SkippedLinks != 0)
                    status.Text = idleText = idleText + " · 跳过 " + batch.SkippedLinks + " 个链接";
            }
            if (remoteConnected && deferredBrowse)
            {
                deferredBrowse = false;
                Browse(deferredDirectory);
            }
            else
            {
                deferredBrowse = false;
                if (batch.LastError == null && batch.SkippedFiles > 0)
                    status.Text = idleText = (batch.Uploaded == 0 && batch.Downloaded == 0 ? "" : idleText + " · ") +
                        "已跳过 " + batch.SkippedFiles + " 个同名文件";
                else if (batch.LastError == null && batch.Uploaded == 0 && batch.Downloaded == 0)
                    status.Text = idleText = "已取消传输。";
                StartTransferQueue();
            }
        }

        private void EndWaitingTransfers(string state)
        {
            while (pendingTransfers.Count != 0)
            {
                var job = pendingTransfers.Dequeue();
                job.Row.SubItems[2].Text = state;
                job.Retryable = !closing;
                job.Finish();
            }
        }

        private void CancelActiveTransfer()
        {
            if (activeTransfer == null) return;
            activeTransfer.Cancel();
            activeTransfer.Row.SubItems[2].Text = "正在取消…";
            status.Text = "正在取消当前传输…";
        }

        private static void ShowTransferProgress(TransferJob job, bool complete)
        {
            long bytes, total;
            job.ReadProgress(out bytes, out total);
            if (complete && total >= 0) bytes = Math.Max(bytes, total);
            TimeSpan elapsed = job.Clock.Elapsed;
            var cells = job.Row.SubItems;
            cells[2].Text = complete ? "完成 · 100%" : job.CancelRequested ? "正在取消…" : total > 0 && bytes > 0
                ? "传输中 · " + (int)Math.Min(99, bytes * 100D / total) + "%" : "传输中";
            cells[3].Text = total < 0 ? FormatSize(bytes) : FormatSize(bytes) + " / " + FormatSize(total);
            cells[4].Text = elapsed.TotalSeconds > 0.25 && bytes > 0
                ? FormatSize((long)(bytes / elapsed.TotalSeconds)) + "/s" : "—";
            cells[5].Text = ((int)elapsed.TotalHours).ToString("00") + elapsed.ToString(@"\:mm\:ss");
        }
    }
}
