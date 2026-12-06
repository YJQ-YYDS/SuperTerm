using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed partial class MainWindow
    {
        private readonly Timer captureTimer = new Timer { Interval = 200 };
        private readonly Stopwatch captureClock = new Stopwatch();
        private TerminalVideo terminalVideo;
        private TerminalVideo unsavedVideo;
        private bool confirmingCaptureExit, allowCaptureExit;
        private Workspace[] recordedTerminals;
        private Task<bool> captureFrame;
        private bool startingCapture, finishingCapture;
        private Rectangle[] recordedLayout;
        private Rectangle recordedRegion;
        private int?[] lastFrameVersions;
        private WindowCapture programCapture;
        private Rectangle programSelection;
        private Size programReferenceSize;

        private enum CaptureMode { Terminals, EntireWindow, WindowRegion }

        private Workspace[] PickCaptureTerminals(string title, bool recording, out CaptureMode mode)
        {
            mode = CaptureMode.Terminals;
            var terminals = workspaces.Values.Where(item => item.View != null && !item.Closing)
                .Where(item => !recording || item.View.Visible)
                .OrderBy(item => tabs.NumberOf(item.Page))
                .ThenBy(item => item.Page.Panes.ToList().IndexOf(item.Pane)).ToArray();
            if (!recording && terminals.Length < 2) return terminals;
            var choices = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false,
                BorderStyle = BorderStyle.None, AccessibleName = "选择终端" };
            foreach (var item in terminals)
            {
                string number = tabs.NumberOf(item.Page).ToString();
                if (item.Page.PaneCount > 1) number += "." + (item.Page.Panes.ToList().IndexOf(item.Pane) + 1);
                choices.Items.Add(number + "  ·  " + item.Pane.Text, true);
            }
            var captureMode = recording ? Ui.Choice("录制所选终端", "录制整个 SuperTerm 窗口", "框选 SuperTerm 窗口区域") : null;
            var panel = new ThemeFrame { Height = Math.Min(230, 16 + terminals.Length * Math.Max(23, Font.Height + 5)) +
                (recording ? 48 : 0) };
            panel.Controls.Add(choices);
            if (recording)
            {
                captureMode.Dock = DockStyle.Top;
                captureMode.AccessibleName = "录制范围";
                bool[] checkedTerminals = terminals.Select(item => true).ToArray();
                captureMode.SelectedIndexChanged += delegate
                {
                    bool selectPanes = captureMode.SelectedIndex == (int)CaptureMode.Terminals;
                    if (!selectPanes && choices.Enabled)
                        for (int index = 0; index < choices.Items.Count; index++)
                            checkedTerminals[index] = choices.GetItemChecked(index);
                    for (int index = 0; index < choices.Items.Count; index++)
                        choices.SetItemChecked(index, selectPanes && checkedTerminals[index]);
                    choices.Enabled = selectPanes;
                };
                panel.Controls.Add(captureMode);
                captureMode.SelectedIndex = terminals.Length == 0 ? (int)CaptureMode.EntireWindow : (int)CaptureMode.Terminals;
            }
            else
            {
                var selection = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 38, WrapContents = false,
                    Padding = new Padding(4, 3, 0, 0), Margin = Padding.Empty };
                var selectAll = Ui.Button("全选", ButtonKind.Secondary);
                var deselectAll = Ui.Button("取消全选", ButtonKind.Secondary);
                selectAll.Size = new Size(70, 28);
                deselectAll.Size = new Size(94, 28);
                selectAll.Click += delegate { SetCaptureSelection(choices, true); };
                deselectAll.Click += delegate { SetCaptureSelection(choices, false); };
                selection.Controls.AddRange(new Control[] { selectAll, deselectAll });
                panel.Controls.Add(selection);
                panel.Height += selection.Height;
            }
            string detail = recording ? "选择录制范围。录制终端时默认选中当前显示的终端。" :
                "选择要包含的终端。默认选中全部终端。";
            using (var dialog = new FolderDialog(title, detail, panel, "确定", 475, panel.Height + 6))
            {
                dialog.Submit = delegate
                {
                    if ((recording && captureMode.SelectedIndex != (int)CaptureMode.Terminals) ||
                        choices.CheckedItems.Count != 0) return true;
                    dialog.ShowError("请至少选择一个终端。");
                    return false;
                };
                if (dialog.ShowDialog(this) != DialogResult.OK) return null;
                if (recording) mode = (CaptureMode)captureMode.SelectedIndex;
                return choices.CheckedIndices.Cast<int>().Select(index => terminals[index]).ToArray();
            }
        }

        private static void SetCaptureSelection(CheckedListBox choices, bool selected)
        {
            choices.BeginUpdate();
            try
            {
                for (int index = 0; index < choices.Items.Count; index++) choices.SetItemChecked(index, selected);
            }
            finally { choices.EndUpdate(); }
        }

        private void BindTerminalCapture()
        {
            UpdateCaptureButton();
            exportTerminal.AccessibleName = "导出终端输出为 TXT 文件";
            hints.SetToolTip(exportTerminal, exportTerminal.AccessibleName);
            captureTimer.Tick += CaptureTick;
            recordTerminal.Click += async delegate
            {
                if (startingCapture || finishingCapture || confirmingCaptureExit) return;
                if (unsavedVideo != null) await SavePendingCapture();
                else if (terminalVideo == null) await StartCapture();
                else
                {
                    await FinishCapture();
                    FocusWorkspace(Active);
                }
            };
            exportTerminal.Click += async delegate
            {
                await ExportTerminalText();
                FocusWorkspace(Active);
            };
        }

        private void UpdateCaptureButton()
        {
            bool active = terminalVideo != null;
            var description = active ? "结束终端录制" : unsavedVideo != null ? "保存录制" : "录制终端操作";
            if (recordTerminal.AccessibleName != description)
            {
                recordTerminal.IconGlyph = active ? Glyph.StopRecording : unsavedVideo != null ? Glyph.Save : Glyph.Record;
                recordTerminal.AccessibleName = description;
                hints.SetToolTip(recordTerminal, description);
            }
            recordTerminal.Enabled = !startingCapture && !finishingCapture && !closing;
            exportTerminal.Enabled = workspaces.Values.Any(item => item.View != null && !item.Closing);
        }

        private async Task StartCapture()
        {
            CaptureMode mode;
            var targets = PickCaptureTerminals("录制终端", true, out mode);
            if (closing) return;
            FocusWorkspace(Active);
            if (targets == null) return;
            startingCapture = true;
            UpdateCaptureButton();
            try
            {
                if (mode != CaptureMode.Terminals)
                {
                    await StartProgramRecording(mode);
                    return;
                }
                recordedTerminals = targets;
                var rectangles = targets.Select(item => item.View.RectangleToScreen(item.View.ClientRectangle)).ToArray();
                var bounds = rectangles.Aggregate(Rectangle.Union);
                double scale = Math.Min(1, Math.Min(1600d / bounds.Width, 1000d / bounds.Height));
                recordedLayout = rectangles.Select(rectangle => new Rectangle(
                    (int)((rectangle.Left - bounds.Left) * scale), (int)((rectangle.Top - bounds.Top) * scale),
                    Math.Max(1, (int)(rectangle.Width * scale)), Math.Max(1, (int)(rectangle.Height * scale)))).ToArray();
                recordedRegion = recordedLayout.Aggregate(Rectangle.Union);
                terminalVideo = new TerminalVideo(recordedRegion.Size);
                foreach (var target in recordedTerminals) target.View.StartRecordingFrames();
                captureFrame = null;
                lastFrameVersions = null;
                captureClock.Restart();
                captureTimer.Start();
                UpdateCaptureButton();
                status.Text = "正在录制 " + targets.Length + " 个终端";
            }
            catch (Exception error)
            {
                ReleaseCapture();
                if (!closing && !IsDisposed) Warn("无法开始录制。\r\n" + error.Message);
            }
            finally
            {
                startingCapture = false;
                if (!IsDisposed) UpdateCaptureButton();
            }
        }

        private async Task StartProgramRecording(CaptureMode mode)
        {
            IntPtr window = Handle;
            var source = await Task.Run(() => new WindowCapture(window));
            Bitmap preview = null;
            TerminalVideo video = null;
            try
            {
                preview = await Task.Run(() =>
                {
                    var wait = Stopwatch.StartNew();
                    while (wait.ElapsedMilliseconds < 1800)
                    {
                        var frame = source.ReadFrame(Rectangle.Empty, Size.Empty);
                        if (frame != null) return frame;
                        System.Threading.Thread.Sleep(30);
                    }
                    return null;
                });
                if (closing || IsDisposed) return;
                if (preview == null) throw new IOException("Windows 未返回 SuperTerm 窗口画面。");
                programReferenceSize = preview.Size;
                programSelection = Rectangle.Empty;
                if (mode == CaptureMode.WindowRegion)
                {
                    NativeWindowBounds frameBounds;
                    const int extendedFrameBounds = 9;
                    var bounds = DwmGetWindowAttribute(window, extendedFrameBounds, out frameBounds,
                        Marshal.SizeOf(typeof(NativeWindowBounds))) == 0
                        ? Rectangle.FromLTRB(frameBounds.Left, frameBounds.Top, frameBounds.Right, frameBounds.Bottom)
                        : RectangleToScreen(ClientRectangle);
                    using (var overlay = new TerminalRecordingRegion(preview, bounds))
                    {
                        var result = overlay.ShowDialog(this);
                        FocusWorkspace(Active);
                        if (result != DialogResult.OK || closing) return;
                        programSelection = overlay.Selection;
                    }
                }
                var selection = programSelection;
                captureClock.Restart();
                video = await Task.Run(() => PrepareWindowVideo(preview, selection));
                if (closing || IsDisposed) return;
                programCapture = source;
                source = null;
                terminalVideo = video;
                video = null;
                captureFrame = Task.FromResult(true);
                captureTimer.Start();
                status.Text = mode == CaptureMode.EntireWindow ? "正在录制 SuperTerm 窗口" : "正在录制 SuperTerm 窗口选区";
            }
            finally
            {
                if (video != null) video.Dispose();
                if (preview != null) preview.Dispose();
                if (source != null) DisposeWindowCapture(source);
            }
        }

        private static TerminalVideo PrepareWindowVideo(Bitmap preview, Rectangle selection)
        {
            var size = selection.IsEmpty ? preview.Size : selection.Size;
            double scale = Math.Min(1, Math.Min(1600d / size.Width, 1000d / size.Height));
            var video = new TerminalVideo(new Size(Math.Max(1, (int)(size.Width * scale)), Math.Max(1, (int)(size.Height * scale))));
            try
            {
                if (selection.IsEmpty) AddWindowFrame(video, preview, 0);
                else
                {
                    using (var firstFrame = preview.Clone(selection, preview.PixelFormat))
                        AddWindowFrame(video, firstFrame, 0);
                }
                return video;
            }
            catch { video.Dispose(); throw; }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeWindowBounds { public int Left, Top, Right, Bottom; }

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out NativeWindowBounds bounds, int size);

        private async void CaptureTick(object sender, EventArgs args)
        {
            try
            {
                if (captureFrame != null && !captureFrame.IsCompleted) return;
                if (captureFrame != null && !await captureFrame)
                {
                    status.Text = "录制已达到文件大小上限";
                    await FinishCapture();
                    return;
                }
                if (programCapture == null && recordedTerminals.All(item => item.Closing || item.View.IsDisposed))
                {
                    await FinishCapture();
                    return;
                }
                QueueCaptureFrame();
            }
            catch (Exception error)
            {
                ReleaseCapture();
                if (!closing && !IsDisposed) Warn("终端录制已停止。\r\n" + error.Message);
            }
        }

        private void QueueCaptureFrame(bool ensureFirstFrame = false)
        {
            var video = terminalVideo;
            int index = (int)(captureClock.ElapsedMilliseconds * TerminalVideo.FramesPerSecond / 1000);
            var capture = programCapture;
            if (capture != null)
            {
                var selection = programSelection;
                var reference = programReferenceSize;
                captureFrame = Task.Run(() =>
                {
                    using (var screen = capture.ReadFrame(selection, reference))
                        return screen == null || AddWindowFrame(video, screen, index);
                });
                return;
            }
            var region = recordedRegion;
            var layout = recordedLayout;
            var versions = new int?[recordedTerminals.Length];
            for (int pane = 0; pane < recordedTerminals.Length; pane++)
            {
                var workspace = recordedTerminals[pane];
                if (!workspace.Closing && !workspace.View.IsDisposed && layout[pane].IntersectsWith(region))
                    versions[pane] = workspace.View.RecordingFrameVersion;
            }
            if (lastFrameVersions != null && versions.SequenceEqual(lastFrameVersions)) return;
            var screens = ReadCaptureScreens(region, true);
            if (ensureFirstFrame && screens.All(screen => screen == null))
                screens = ReadCaptureScreens(region, false);
            if (screens.All(screen => screen == null)) return;
            lastFrameVersions = versions;
            captureFrame = Task.Run(() =>
            {
                using (var frame = CombineCaptureScreens(region, layout, screens))
                    return video.AddFrame(frame, index);
            });
        }

        private static bool AddWindowFrame(TerminalVideo video, Bitmap screen, int index)
        {
            if (screen.Size == video.Size) return video.AddFrame(screen, index);
            using (var frame = new Bitmap(video.Size.Width, video.Size.Height))
            using (var graphics = Graphics.FromImage(frame))
            {
                graphics.Clear(Ui.Surface);
                double scale = Math.Min((double)frame.Width / screen.Width, (double)frame.Height / screen.Height);
                var size = new Size(Math.Max(1, (int)(screen.Width * scale)), Math.Max(1, (int)(screen.Height * scale)));
                graphics.DrawImage(screen, (frame.Width - size.Width) / 2, (frame.Height - size.Height) / 2, size.Width, size.Height);
                return video.AddFrame(frame, index);
            }
        }

        private Bitmap[] ReadCaptureScreens(Rectangle region, bool fromPaint)
        {
            var screens = new Bitmap[recordedTerminals.Length];
            try
            {
                for (int index = 0; index < screens.Length; index++)
                {
                    var workspace = recordedTerminals[index];
                    if (recordedLayout[index].IntersectsWith(region) && !workspace.View.IsDisposed && !workspace.Closing)
                        screens[index] = fromPaint ? workspace.View.CopyRecordingFrame() : workspace.View.CaptureScreen();
                }
                return screens;
            }
            catch
            {
                foreach (var screen in screens) if (screen != null) screen.Dispose();
                throw;
            }
        }

        private static Bitmap CombineCaptureScreens(Rectangle region, Rectangle[] layout, Bitmap[] screens)
        {
            if (screens.Length == 1 && screens[0] != null && region == layout[0] && region.Size == screens[0].Size)
                return screens[0];
            Bitmap frame = null;
            try
            {
                frame = new Bitmap(region.Width, region.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
                using (var graphics = Graphics.FromImage(frame))
                {
                    graphics.Clear(Ui.Surface);
                    for (int index = 0; index < screens.Length; index++)
                    {
                        var screen = screens[index];
                        if (screen == null) continue;
                        var slot = layout[index];
                        double scale = Math.Min((double)slot.Width / screen.Width, (double)slot.Height / screen.Height);
                        int width = Math.Max(1, (int)(screen.Width * scale));
                        int height = Math.Max(1, (int)(screen.Height * scale));
                        graphics.DrawImage(screen, slot.Left - region.Left + (slot.Width - width) / 2,
                            slot.Top - region.Top + (slot.Height - height) / 2, width, height);
                    }
                }
                return frame;
            }
            catch { if (frame != null) frame.Dispose(); throw; }
            finally { foreach (var screen in screens) if (screen != null) screen.Dispose(); }
        }

        private bool DeferExitForCapture()
        {
            if (allowCaptureExit) return false;
            if (startingCapture || finishingCapture || confirmingCaptureExit) return true;
            if (terminalVideo == null && unsavedVideo == null) return false;
            confirmingCaptureExit = true;
            BeginInvoke(new Action(ConfirmCaptureExit));
            return true;
        }

        private async void ConfirmCaptureExit()
        {
            try
            {
                string detail = unsavedVideo == null ? "当前正在录制。" : "本次录制尚未保存。";
                var choice = MessageBox.Show(this, detail + "\r\n选择“是”保存后退出，“否”放弃录制，“取消”返回程序。",
                    Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1);
                if (choice == DialogResult.Cancel) return;
                if (choice == DialogResult.Yes &&
                    !await (unsavedVideo == null ? FinishCapture(true) : SavePendingCapture())) return;
                allowCaptureExit = true;
                Close();
            }
            finally { confirmingCaptureExit = false; }
        }

        private async Task<bool> FinishCapture(bool keepUnsaved = false)
        {
            if (terminalVideo == null || finishingCapture) return false;
            finishingCapture = true;
            captureTimer.Stop();
            captureClock.Stop();
            var video = terminalVideo;
            var capture = programCapture;
            programCapture = null;
            int frames = Math.Max(1, (int)Math.Ceiling(captureClock.Elapsed.TotalSeconds * TerminalVideo.FramesPerSecond));
            try
            {
                if (captureFrame == null) QueueCaptureFrame(true);
                terminalVideo = null;
                StopRecordingFrames();
                UpdateCaptureButton();
                if (captureFrame != null) await captureFrame;
                if (capture != null)
                {
                    DisposeWindowCapture(capture);
                    capture = null;
                }
                if (closing || IsDisposed) return false;
                if (captureFrame == null)
                {
                    status.Text = "录制时间太短，未捕获到画面";
                    return false;
                }
                await Task.Run(() => video.Complete(frames));
                if (closing || IsDisposed) return false;
                if (keepUnsaved) unsavedVideo = video;
                if (await SaveCaptureVideo(video))
                {
                    unsavedVideo = null;
                    return true;
                }
                status.Text = keepUnsaved ? "录制已停止，点击保存图标可重试" : "已取消保存录制";
                return false;
            }
            catch (Exception error)
            {
                if (!closing && !IsDisposed) Warn("无法完成终端录制。\r\n" + error.Message);
                return false;
            }
            finally
            {
                terminalVideo = null;
                StopRecordingFrames();
                if (unsavedVideo != video) video.Dispose();
                if (capture != null) DisposeWindowCapture(capture);
                recordedTerminals = null;
                finishingCapture = false;
                if (!IsDisposed) UpdateCaptureButton();
            }
        }

        private async Task<bool> SavePendingCapture()
        {
            var video = unsavedVideo;
            finishingCapture = true;
            UpdateCaptureButton();
            try
            {
                if (!await SaveCaptureVideo(video)) return false;
                unsavedVideo = null;
                video.Dispose();
                return true;
            }
            catch (Exception error)
            {
                if (!closing && !IsDisposed) Warn("无法保存录制。\r\n" + error.Message);
                return false;
            }
            finally
            {
                finishingCapture = false;
                if (!IsDisposed) UpdateCaptureButton();
            }
        }

        private async Task<bool> SaveCaptureVideo(TerminalVideo video)
        {
            var preferences = AppPreferences.Load();
            string directory = preferences.RecordingDirectory;
            string name = "SuperTerm-录制_" + CaptureTimestamp() + ".avi";
            if (directory.Length != 0 && Directory.Exists(directory))
            {
                try
                {
                    await Task.Run(() => video.Save(AvailableCapturePath(directory, name)));
                    status.Text = "终端录制已保存到 " + directory;
                    OpenSavedCaptureFolder(directory, preferences);
                    return true;
                }
                catch (Exception error) { Warn("预设录制目录无法保存。\r\n" + error.Message); }
            }
            else if (directory.Length != 0) Warn("预设录制目录已不可用，请另选保存位置。");
            using (var dialog = new SaveFileDialog { Title = "保存终端录制", Filter = "AVI 视频 (*.avi)|*.avi",
                FileName = name, DefaultExt = "avi", AddExtension = true, RestoreDirectory = true })
            {
                while (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    string path = dialog.FileName;
                    try
                    {
                        await Task.Run(() => video.Save(path));
                        status.Text = "终端录制已保存到 " + path;
                        OpenSavedCaptureFolder(Path.GetDirectoryName(path), preferences);
                        return true;
                    }
                    catch (Exception error) { Warn("无法保存终端录制。\r\n" + error.Message); }
                }
            }
            return false;
        }

        private void ReleaseCapture()
        {
            captureTimer.Stop();
            captureClock.Stop();
            var video = terminalVideo;
            var capture = programCapture;
            programCapture = null;
            terminalVideo = null;
            if (unsavedVideo != null)
            {
                unsavedVideo.Dispose();
                unsavedVideo = null;
            }
            StopRecordingFrames();
            if (video != null)
            {
                var pending = captureFrame;
                if (pending == null)
                {
                    video.Dispose();
                    if (capture != null) DisposeWindowCapture(capture);
                }
                else pending.ContinueWith(task =>
                {
                    if (task.IsFaulted) task.Exception.Handle(error => true);
                    video.Dispose();
                    if (capture != null) capture.Dispose();
                }, TaskScheduler.Default);
            }
            recordedTerminals = null;
            UpdateCaptureButton();
        }

        private void StopRecordingFrames()
        {
            if (recordedTerminals == null) return;
            foreach (var workspace in recordedTerminals) workspace.View.StopRecordingFrames();
        }

        private static void DisposeWindowCapture(WindowCapture capture)
        {
            Task.Run(() => capture.Dispose());
        }

        private async Task ExportTerminalText()
        {
            CaptureMode mode;
            var selected = PickCaptureTerminals("导出终端 TXT", false, out mode);
            if (selected == null || selected.Length == 0 || closing) return;
            var preferences = AppPreferences.Load();
            string directory = preferences.TextExportDirectory;
            if (directory.Length == 0 || !Directory.Exists(directory))
            {
                if (directory.Length != 0) Warn("预设 TXT 导出目录已不可用，请另选保存位置。");
                using (var dialog = new FolderBrowserDialog { Description = "选择保存终端 TXT 的目录", ShowNewFolderButton = true })
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    directory = dialog.SelectedPath;
                }
            }
            var snapshots = new List<KeyValuePair<string, TerminalTextSnapshot>>();
            try
            {
                string timestamp = CaptureTimestamp();
                foreach (var workspace in selected.Where(item => !item.Closing && !item.View.IsDisposed))
                {
                    string name = String.Join("_", workspace.Pane.Text.Split(Path.GetInvalidFileNameChars())).Trim(' ', '.');
                    if (name.Length == 0) name = "终端";
                    if (name.Length > 200)
                        name = name.Substring(0, Char.IsHighSurrogate(name[199]) ? 199 : 200);
                    snapshots.Add(new KeyValuePair<string, TerminalTextSnapshot>(name + "_" + timestamp + ".txt",
                        workspace.View.CaptureText()));
                }
                await Task.Run(() =>
                {
                    foreach (var snapshot in snapshots)
                    {
                        WriteTerminalText(directory, snapshot.Key, snapshot.Value);
                    }
                });
                if (!IsDisposed)
                {
                    status.Text = "已导出 " + snapshots.Count + " 个 TXT 文件到 " + directory;
                    if (snapshots.Count != 0) OpenSavedCaptureFolder(directory, preferences);
                }
            }
            catch (Exception error)
            {
                if (!closing && !IsDisposed) Warn("导出终端 TXT 时遇到问题。\r\n" + error.Message);
            }
            finally { foreach (var snapshot in snapshots) snapshot.Value.Dispose(); }
        }

        private static string CaptureTimestamp()
        {
            return DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture);
        }

        private void OpenSavedCaptureFolder(string directory, AppPreferences preferences)
        {
            if (!preferences.OpenCaptureFolderAfterSave || closing || IsDisposed) return;
            try
            {
                using (Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true, Verb = "open" })) { }
            }
            catch (System.ComponentModel.Win32Exception) { status.Text += " · 无法打开目录"; }
            catch (InvalidOperationException) { status.Text += " · 无法打开目录"; }
        }

        private static void WriteTerminalText(string directory, string name, TerminalTextSnapshot text)
        {
            string temporary = Path.Combine(directory, ".SuperTerm-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew)) text.Write(stream);
                while (true)
                {
                    string path = AvailableCapturePath(directory, name);
                    try { File.Move(temporary, path); return; }
                    catch (IOException) { if (!File.Exists(path)) throw; }
                }
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        private static string AvailableCapturePath(string directory, string name)
        {
            string path = Path.Combine(directory, name);
            for (int index = 1; File.Exists(path); index++)
                path = Path.Combine(directory, Path.GetFileNameWithoutExtension(name) + "（" + index + "）" + Path.GetExtension(name));
            return path;
        }
    }
}
