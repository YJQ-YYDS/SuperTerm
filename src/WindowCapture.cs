using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace SuperTerm
{
    internal sealed class WindowCapture : IDisposable
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int Open(IntPtr window, out IntPtr capture);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int Next(IntPtr capture, out int width, out int height);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int Read(IntPtr capture, int x, int y, int width, int height, IntPtr buffer, int stride);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void Close(IntPtr capture);

        private IntPtr library, session;
        private string path;
        private Next next;
        private Read read;
        private Close close;

        public WindowCapture(IntPtr window)
        {
            try
            {
                string architecture = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? "x64" :
                    RuntimeInformation.ProcessArchitecture == Architecture.X86 ? "x86" : null;
                if (architecture == null) throw new PlatformNotSupportedException("程序画面录制需要 x64 或 x86 版 Windows。");
                string resource = "SuperTerm.WindowCapture-" + architecture + ".dll";
                path = Path.Combine(Path.GetTempPath(), "SuperTerm-capture-" + Guid.NewGuid().ToString("N") + ".dll");
                using (var source = typeof(WindowCapture).Assembly.GetManifestResourceStream(resource))
                using (var destination = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    source.CopyTo(destination);
                const uint searchSystem32 = 0x800;
                library = LoadLibraryEx(path, IntPtr.Zero, searchSystem32);
                if (library == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
                close = (Close)Resolve("WindowCaptureClose", typeof(Close));
                next = (Next)Resolve("WindowCaptureNext", typeof(Next));
                read = (Read)Resolve("WindowCaptureRead", typeof(Read));
                var open = (Open)Resolve("WindowCaptureOpen", typeof(Open));
                Marshal.ThrowExceptionForHR(open(window, out session));
            }
            catch { Dispose(); throw; }
        }

        public Bitmap ReadFrame(Rectangle selection, Size reference)
        {
            int width, height;
            int result = next(session, out width, out height);
            Marshal.ThrowExceptionForHR(result);
            if (result != 0) return null;
            var area = new Rectangle(0, 0, width, height);
            if (!selection.IsEmpty)
            {
                double sx = (double)width / reference.Width, sy = (double)height / reference.Height;
                area = Rectangle.FromLTRB((int)(selection.Left * sx), (int)(selection.Top * sy),
                    (int)Math.Ceiling(selection.Right * sx), (int)Math.Ceiling(selection.Bottom * sy));
                area = Rectangle.Intersect(area, new Rectangle(0, 0, width, height));
            }
            if (area.Width == 0 || area.Height == 0) return null;
            var image = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppRgb);
            try
            {
                var bits = image.LockBits(new Rectangle(Point.Empty, image.Size), ImageLockMode.WriteOnly, image.PixelFormat);
                try { Marshal.ThrowExceptionForHR(read(session, area.X, area.Y, area.Width, area.Height, bits.Scan0, bits.Stride)); }
                finally { image.UnlockBits(bits); }
                return image;
            }
            catch { image.Dispose(); throw; }
        }

        private Delegate Resolve(string name, Type type)
        {
            var address = GetProcAddress(library, name);
            if (address == IntPtr.Zero) throw new EntryPointNotFoundException(name);
            return Marshal.GetDelegateForFunctionPointer(address, type);
        }

        public void Dispose()
        {
            if (session != IntPtr.Zero) { close(session); session = IntPtr.Zero; }
            if (library != IntPtr.Zero) { FreeLibrary(library); library = IntPtr.Zero; }
            if (path != null)
            {
                try { File.Delete(path); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                path = null;
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
        private static extern IntPtr GetProcAddress(IntPtr module, string name);
        [DllImport("kernel32.dll")]
        private static extern bool FreeLibrary(IntPtr module);
    }
}
