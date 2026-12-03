using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

namespace SuperTerm
{
    internal static class StartMenuShortcut
    {
        private const string Description = "SuperTerm 便携版";

        public static void Apply(bool enabled)
        {
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            using (var user = WindowsIdentity.GetCurrent())
            using (var mutex = new Mutex(false, @"Local\SuperTerm.StartMenu." + user.User.Value))
            {
                bool acquired;
                try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(3)); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired) throw new IOException("开始菜单快捷方式正在更新，请稍后重试。");
                try { Synchronize(programs, Application.ExecutablePath, enabled); }
                finally { mutex.ReleaseMutex(); }
            }
        }

        internal static void Synchronize(string programs, string executable, bool enabled)
        {
            if (String.IsNullOrEmpty(programs)) throw new IOException("找不到当前用户的开始菜单目录。");
            if (!enabled && !Directory.Exists(programs)) return;
            string primary = Path.Combine(programs, "SuperTerm.lnk");
            string alternate = Path.Combine(programs, "SuperTerm 便携版.lnk");
            if (!enabled && !File.Exists(primary) && !File.Exists(alternate)) return;

            object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
            try
            {
                string primaryTarget = ManagedTarget(shell, primary);
                string alternateTarget = ManagedTarget(shell, alternate);
                bool primaryOwned = primaryTarget != null;
                bool alternateOwned = alternateTarget != null;
                if (!enabled)
                {
                    if (primaryOwned) File.Delete(primary);
                    if (alternateOwned) File.Delete(alternate);
                    return;
                }

                string shortcut = primaryOwned ? primary : alternateOwned ? alternate : !File.Exists(primary) ? primary : alternate;
                if (shortcut == alternate && !alternateOwned && File.Exists(alternate))
                    throw new IOException("开始菜单中已有同名快捷方式，请先重命名已有快捷方式。");
                Directory.CreateDirectory(programs);
                string preferred = PreferredTarget(primaryTarget, alternateTarget);
                Write(shell, shortcut, PreferredTarget(preferred, executable));
                if (shortcut == primary && alternateOwned) File.Delete(alternate);
            }
            finally { Marshal.FinalReleaseComObject(shell); }
        }

        private static string ManagedTarget(dynamic shell, string path)
        {
            if (!File.Exists(path)) return null;
            object shortcut = shell.CreateShortcut(path);
            try
            {
                dynamic link = shortcut;
                return String.Equals((string)link.Description, Description, StringComparison.Ordinal)
                    ? (string)link.TargetPath ?? "" : null;
            }
            finally { Marshal.FinalReleaseComObject(shortcut); }
        }

        private static string PreferredTarget(string first, string second)
        {
            Version firstVersion = ProgramVersion(first);
            Version secondVersion = ProgramVersion(second);
            return firstVersion != null && (secondVersion == null || firstVersion >= secondVersion) ? first : second;
        }

        private static Version ProgramVersion(string path)
        {
            if (!File.Exists(path)) return null;
            try
            {
                var info = FileVersionInfo.GetVersionInfo(path);
                return String.Equals(info.ProductName, Program.DisplayName, StringComparison.Ordinal)
                    ? new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart) : null;
            }
            catch (IOException) { return null; }
            catch (System.ComponentModel.Win32Exception) { return null; }
        }

        private static void Write(dynamic shell, string path, string executable)
        {
            object shortcut = shell.CreateShortcut(path);
            try
            {
                dynamic link = shortcut;
                string folder = Path.GetDirectoryName(executable);
                if (String.Equals((string)link.TargetPath, executable, StringComparison.OrdinalIgnoreCase) &&
                    String.Equals((string)link.WorkingDirectory, folder, StringComparison.OrdinalIgnoreCase)) return;
                link.TargetPath = executable;
                link.WorkingDirectory = folder;
                link.IconLocation = executable + ",0";
                link.Description = Description;
                link.Arguments = "";
                link.Save();
            }
            finally { Marshal.FinalReleaseComObject(shortcut); }
        }
    }
}
