using System.IO.Ports;
using System.Text;

namespace SuperTerm
{
    internal sealed class SerialSession
    {
        private const int ChunkSize = 4096;
        private const int PendingLimit = 512 * 1024;
        private const int DisplayBatchSize = 16 * 1024;
        private readonly SerialWriteQueue outgoing = new SerialWriteQueue(PendingLimit);
        private readonly object wakeLock = new object();
        private readonly AutoResetEvent wake = new AutoResetEvent(false);
        private readonly object receivedLock = new object();
        private readonly StringBuilder received = new StringBuilder();
        private readonly string portName;
        private readonly SerialSettings settings;
        private readonly Encoding encoding;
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

        public bool Send(string content, bool paced = false, bool reply = false)
        {
            if (!Open || stop || content.Length > PendingLimit)
                return false;

            if (!outgoing.Enqueue(encoding.GetBytes(content), paced, reply)) return false;
            WakeWorker();
            return true;
        }

        public string TakeReceived(out bool overflow, out bool remaining, out int badBytes)
        {
            lock (receivedLock)
            {
                int count = Math.Min(received.Length, DisplayBatchSize);
                string result = received.ToString(0, count);
                received.Remove(0, count);
                remaining = received.Length != 0;
                overflow = receiveOverflow;
                receiveOverflow = false;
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

        private void ReadAndWrite(SerialPort port)
        {
            var bytes = new byte[ChunkSize];
            var decoder = new SerialReceiveDecoder(encoding, bytes.Length);
            while (!stop)
            {
                int wait;
                var pending = outgoing.Next(Environment.TickCount, out wait);
                if (pending.Count != 0)
                    port.Write(pending.Array, pending.Offset, pending.Count);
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
                else if (pending.Count == 0)
                    wake.WaitOne(wait); // Also check drivers that delay the data event.
            }
        }
    }
}
