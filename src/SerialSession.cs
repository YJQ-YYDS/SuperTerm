using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace SuperTerm
{
    [DataContract]
    internal sealed class SerialSettings
    {
        [DataMember] public int Baud = 115200;
        [DataMember] public int DataBits = 8;
        [DataMember] public Parity Parity = Parity.None;
        [DataMember] public StopBits StopBits = StopBits.One;
        [DataMember] public Handshake Flow = Handshake.None;
        [DataMember] public bool Dtr;
        [DataMember] public bool Rts;
        [DataMember] public bool Echo;
        [DataMember] public bool EnableIme = true;
        [DataMember] public string EncodingName = "UTF-8";
        [DataMember] public string Enter = "CR";

        public static bool ValidEncoding(string name)
        {
            return name == "UTF-8" || name == "GB18030" || name == "ASCII";
        }

        public Encoding Encoding
        {
            get
            {
                if (EncodingName == "ASCII")
                    return Encoding.GetEncoding(20127, EncoderFallback.ExceptionFallback, DecoderFallback.ReplacementFallback);
                return Encoding.GetEncoding(EncodingName == "GB18030" ? 54936 : 65001);
            }
        }

        public string NewLine
        {
            get { return Enter == "CRLF" ? "\r\n" : Enter == "LF" ? "\n" : "\r"; }
        }

        public string Summary
        {
            get
            {
                string stop = StopBits == StopBits.OnePointFive ? "1.5" : StopBits == StopBits.Two ? "2" : "1";
                return DataBits.ToString(CultureInfo.InvariantCulture) + Parity.ToString()[0] + stop + "  ·  " + EncodingName;
            }
        }

        public SerialSettings Copy()
        {
            return (SerialSettings)MemberwiseClone();
        }

        public static string ProfilePath
        {
            get { return Path.Combine(ProfileStore.DataDirectory, "serial.txt"); }
        }

        public static SerialSettings Load(out string port)
        {
            port = null;
            var settings = new SerialSettings();
            try
            {
                string[] values = File.ReadAllLines(ProfilePath);
                if (values.Length != 11 && values.Length != 12)
                    return settings;

                int baud, bits;
                Parity parity;
                StopBits stop;
                Handshake flow;
                if (Int32.TryParse(values[1], out baud) && baud > 0 && baud <= 4000000)
                    settings.Baud = baud;
                if (Int32.TryParse(values[2], out bits) && bits >= 5 && bits <= 8)
                    settings.DataBits = bits;
                if (Enum.TryParse(values[3], out parity) && Enum.IsDefined(typeof(Parity), parity))
                    settings.Parity = parity;
                if (Enum.TryParse(values[4], out stop) && Enum.IsDefined(typeof(StopBits), stop) && stop != StopBits.None)
                    settings.StopBits = stop;
                if (Enum.TryParse(values[5], out flow) && Enum.IsDefined(typeof(Handshake), flow))
                    settings.Flow = flow;
                settings.Dtr = values[6] == "1";
                settings.Rts = values[7] == "1";
                settings.Echo = values[8] == "1";
                settings.EncodingName = ValidEncoding(values[9]) ? values[9] : "UTF-8";
                if (values[10] == "LF" || values[10] == "CRLF")
                    settings.Enter = values[10];
                if (values.Length == 12 && (values[11] == "0" || values[11] == "1"))
                    settings.EnableIme = values[11] == "1";
                port = values[0];
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return settings;
        }

        public void Save(string port)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ProfilePath));
                File.WriteAllLines(ProfilePath, new[] {
                    port, Baud.ToString(CultureInfo.InvariantCulture), DataBits.ToString(CultureInfo.InvariantCulture),
                    Parity.ToString(), StopBits.ToString(), Flow.ToString(), Dtr ? "1" : "0",
                    Rts ? "1" : "0", Echo ? "1" : "0", EncodingName, Enter, EnableIme ? "1" : "0"
                });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal sealed class PortItem
    {
        public readonly string Name;
        public readonly string Description;

        public PortItem(string name, string description)
        {
            Name = name;
            Description = description;
        }

        public override string ToString()
        {
            return String.IsNullOrEmpty(Description) ? Name : Name + "  ·  " + Description;
        }

        public static PortItem[] List()
        {
            string[] ports = SerialPort.GetPortNames();
            var descriptions = DeviceDescriptions();
            return ports.Where(port => Regex.IsMatch(port, @"^COM[0-9]+$", RegexOptions.IgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(port => port.Length).ThenBy(port => port, StringComparer.OrdinalIgnoreCase)
                .Select(port => new PortItem(port, descriptions.ContainsKey(port) ? descriptions[port] : null))
                .ToArray();
        }

        private static Dictionary<string, string> DeviceDescriptions()
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var portsClass = new Guid("4d36e978-e325-11ce-bfc1-08002be10318");
            IntPtr devices = SetupDiGetClassDevs(ref portsClass, null, IntPtr.Zero, 2);
            if (devices == new IntPtr(-1))
                return result;

            try
            {
                var data = new DeviceInfo { Size = Marshal.SizeOf(typeof(DeviceInfo)) };
                var name = new byte[2048];
                for (uint index = 0; SetupDiEnumDeviceInfo(devices, index, ref data); index++)
                {
                    uint type, length;
                    if (!SetupDiGetDeviceRegistryProperty(devices, ref data, 12, out type, name, (uint)name.Length, out length) ||
                        length < 2 || length > name.Length)
                        continue;
                    string friendly = Encoding.Unicode.GetString(name, 0, (int)length).TrimEnd('\0');
                    Match match = Regex.Match(friendly, @"\s*\((COM[0-9]+)\)\s*$", RegexOptions.IgnoreCase);
                    if (match.Success)
                        result[match.Groups[1].Value] = friendly.Substring(0, match.Index).Trim();
                }
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(devices);
            }
            return result;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DeviceInfo
        {
            public int Size;
            public Guid ClassGuid;
            public uint DevInst;
            public IntPtr Reserved;
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, string enumerator, IntPtr parent, uint flags);

        [DllImport("setupapi.dll")]
        private static extern bool SetupDiEnumDeviceInfo(IntPtr devices, uint index, ref DeviceInfo info);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
        private static extern bool SetupDiGetDeviceRegistryProperty(IntPtr devices, ref DeviceInfo info, uint property,
            out uint type, byte[] buffer, uint size, out uint length);

        [DllImport("setupapi.dll")]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr devices);
    }

    internal sealed class SerialSession
    {
        private const int ChunkSize = 4096;
        private const int PendingLimit = 512 * 1024;
        private const int DisplayBatchSize = 16 * 1024;
        private readonly ConcurrentQueue<byte[]> outgoing = new ConcurrentQueue<byte[]>();
        private readonly object wakeLock = new object();
        private readonly AutoResetEvent wake = new AutoResetEvent(false);
        private readonly object receivedLock = new object();
        private readonly StringBuilder received = new StringBuilder();
        private readonly string portName;
        private readonly SerialSettings settings;
        private readonly Encoding encoding;
        private int queuedBytes;
        private SerialError receiveErrors;
        private int undecodableBytes;
        private bool receiveOverflow;
        private bool wakeClosed;
        private volatile bool stop;
        public volatile bool Open;
        public volatile bool Finished;
        public string Error;

        public SerialSession(string portName, SerialSettings settings)
        {
            this.portName = portName;
            this.settings = settings.Copy();
            encoding = settings.Encoding;
        }

        public void Start()
        {
            new Thread(Run) { IsBackground = true, Name = "串口通信" }.Start();
        }

        public void Stop()
        {
            stop = true;
            WakeWorker();
        }

        public bool Send(string content)
        {
            if (!Open || stop || content.Length > PendingLimit)
                return false;

            byte[] bytes = encoding.GetBytes(content);
            if (Interlocked.Add(ref queuedBytes, bytes.Length) > PendingLimit)
            {
                Interlocked.Add(ref queuedBytes, -bytes.Length);
                return false;
            }

            for (int offset = 0; offset < bytes.Length; offset += ChunkSize)
            {
                var chunk = new byte[Math.Min(ChunkSize, bytes.Length - offset)];
                Buffer.BlockCopy(bytes, offset, chunk, 0, chunk.Length);
                outgoing.Enqueue(chunk);
            }
            WakeWorker();
            return true;
        }

        public string TakeReceived(out bool overflow, out SerialError errors, out bool remaining, out int badBytes)
        {
            lock (receivedLock)
            {
                int count = Math.Min(received.Length, DisplayBatchSize);
                string result = received.ToString(0, count);
                received.Remove(0, count);
                remaining = received.Length != 0;
                overflow = receiveOverflow;
                receiveOverflow = false;
                errors = receiveErrors;
                receiveErrors = 0;
                badBytes = undecodableBytes;
                undecodableBytes = 0;
                return result;
            }
        }

        private void Run()
        {
            try
            {
                using (var port = new SerialPort(portName, settings.Baud, settings.Parity, settings.DataBits, settings.StopBits))
                {
                    port.Handshake = settings.Flow;
                    port.DtrEnable = settings.Dtr;
                    if (settings.Flow != Handshake.RequestToSend && settings.Flow != Handshake.RequestToSendXOnXOff)
                        port.RtsEnable = settings.Rts;
                    port.ReadTimeout = 30;
                    port.WriteTimeout = 1000;
                    port.ReadBufferSize = 65536;
                    port.ParityReplace = 0;
                    port.ErrorReceived += RecordReceiveError;
                    port.DataReceived += delegate { WakeWorker(); };
                    port.Open();
                    Open = true;
                    ReadAndWrite(port);
                    Open = false;
                }
            }
            catch (UnauthorizedAccessException)
            {
                Error = "无法访问串口。请检查该端口是否被其他程序占用。";
            }
            catch (TimeoutException)
            {
                Error = "串口发送超时。请检查设备连接和流控设置。";
            }
            catch (IOException ex)
            {
                Error = "串口通信失败。请检查设备连接。\n" + ex.Message;
            }
            catch (Exception ex)
            {
                Error = ex.Message;
            }
            finally
            {
                Open = false;
                lock (wakeLock)
                {
                    wakeClosed = true;
                    wake.Dispose();
                }
                Finished = true;
            }
        }

        private void WakeWorker()
        {
            lock (wakeLock)
                if (!wakeClosed)
                    wake.Set();
        }

        private void RecordReceiveError(object sender, SerialErrorReceivedEventArgs e)
        {
            lock (receivedLock)
                receiveErrors |= e.EventType;
        }

        private void ReadAndWrite(SerialPort port)
        {
            var bytes = new byte[ChunkSize];
            var decoder = new SerialReceiveDecoder(encoding, bytes.Length);
            while (!stop)
            {
                byte[] pending;
                bool sent = outgoing.TryDequeue(out pending);
                if (sent)
                {
                    Interlocked.Add(ref queuedBytes, -pending.Length);
                    port.Write(pending, 0, pending.Length);
                }
                int available = port.BytesToRead;
                if (available > 0)
                {
                    try
                    {
                        int count = port.Read(bytes, 0, Math.Min(available, bytes.Length));
                        int badBytes;
                        string text = decoder.Decode(bytes, count, out badBytes);
                        lock (receivedLock)
                        {
                            undecodableBytes += badBytes;
                            if (!receiveOverflow && received.Length + text.Length <= PendingLimit)
                                received.Append(text);
                            else
                                receiveOverflow = true;
                        }
                    }
                    catch (TimeoutException)
                    {
                        // The driver can report input that disappears before the read.
                    }
                }
                else if (!sent)
                    wake.WaitOne(40); // Also check drivers that delay the data event.
            }
        }
    }
}
