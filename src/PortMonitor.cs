using System;
using System.IO;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed class PortMonitor
    {
        private static PortMonitor shared;
        public static PortMonitor Shared { get { return shared ?? (shared = new PortMonitor()); } }
        public static void Start() { if (shared == null) shared = new PortMonitor(); }
        private readonly Timer timer = new Timer { Interval = 3000 };
        public event Action Changed;
        public PortItem[] Ports { get; private set; }
        public bool Failed { get; private set; }

        private PortMonitor()
        {
            Ports = new PortItem[0];
            Scan();
            timer.Tick += delegate { Scan(); };
            timer.Start();
        }

        private void Scan()
        {
            try { Ports = PortItem.List(); Failed = false; }
            catch (IOException) { Failed = true; }
            catch (UnauthorizedAccessException) { Failed = true; }
            catch (System.Security.SecurityException) { Failed = true; }
            if (Changed != null) Changed();
        }
    }
}
