using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace SuperTerm
{
    internal sealed class TelnetTerminal : InteractiveSession
    {
        private const byte Iac = 255, Do = 253, Dont = 254, Will = 251, Wont = 252, Sb = 250, Se = 240;
        private const byte Echo = 1, SuppressGoAhead = 3, TerminalType = 24, WindowSize = 31;
        private readonly string host;
        private readonly int port;
        private readonly Encoding encoding;
        protected override Encoding InputEncoding { get { return encoding; } }
        private readonly bool[] local = new bool[256];
        private readonly bool[] remote = new bool[256];
        private readonly List<byte> sub = new List<byte>();
        private int state;
        private byte verb;
        private bool incomingCr;

        public TelnetTerminal(SessionProfile profile)
        {
            host = profile.Host;
            port = profile.Port;
            encoding = profile.TelnetEncoding;
        }

        protected override string ExplainError(Exception error)
        {
            if (WasReady && (error is SocketException || error is IOException)) TransportLost = true;
            return error.Message;
        }

        protected override void Run()
        {
            using (var client = new TcpClient())
            {
                IAsyncResult connect = client.BeginConnect(host, port, null, null);
                using (var wait = connect.AsyncWaitHandle)
                {
                    var timeout = Stopwatch.StartNew();
                    while (!wait.WaitOne(50))
                    {
                        if (Stopping) return;
                        if (timeout.ElapsedMilliseconds > 12000) throw new IOException("Telnet 连接超时。");
                    }
                }
                client.EndConnect(connect);
                client.NoDelay = true;
                client.SendTimeout = 5000;
                using (var stream = client.GetStream())
                {
                    WasReady = Ready = true;
                    var buffer = new byte[8192];
                    var payload = new byte[buffer.Length];
                    var chars = new char[encoding.GetMaxCharCount(buffer.Length)];
                    var decoder = encoding.GetDecoder();
                    var applied = Dimensions;
                    while (!Stopping)
                    {
                        if (client.Client.Poll(10000, SelectMode.SelectRead))
                        {
                            int read = stream.Read(buffer, 0, buffer.Length);
                            if (read == 0) break;
                            int length = 0;
                            for (int i = 0; i < read; i++)
                                if (Consume(stream, buffer[i])) payload[length++] = buffer[i];
                            if (length != 0) Append(chars, decoder.GetChars(payload, 0, length, chars, 0));
                        }
                        WritePending(stream);
                        if (local[WindowSize] && applied != Dimensions)
                        {
                            applied = Dimensions;
                            SendSize(stream);
                        }
                    }
                }
            }
        }

        private bool Consume(Stream stream, byte value)
        {
            switch (state)
            {
                case 0:
                    if (value == Iac) { state = 1; return false; }
                    bool padding = incomingCr && value == 0;
                    incomingCr = value == 13;
                    return !padding;
                case 1:
                    state = 0;
                    if (value == Iac) return true;
                    if (value >= Will && value <= Dont) { verb = value; state = 2; }
                    else if (value == Sb) { sub.Clear(); state = 3; }
                    return false;
                case 2:
                    state = 0;
                    Negotiate(stream, value);
                    return false;
                case 3:
                    if (value == Iac) state = 4;
                    else if (sub.Count < 512) sub.Add(value);
                    return false;
                default:
                    if (value == Se)
                    {
                        state = 0;
                        if (sub.Count >= 2 && sub[0] == TerminalType && sub[1] == 1 && local[TerminalType])
                        {
                            var type = new List<byte> { TerminalType, 0 };
                            type.AddRange(Encoding.ASCII.GetBytes("XTERM-256COLOR"));
                            SendSub(stream, type);
                        }
                    }
                    else
                    {
                        if (value == Iac && sub.Count < 512) sub.Add(value);
                        state = 3;
                    }
                    return false;
            }
        }

        private void Negotiate(Stream stream, byte option)
        {
            if (verb == Do)
            {
                bool supported = option == SuppressGoAhead || option == TerminalType || option == WindowSize;
                if (!supported || !local[option]) Send(stream, Iac, supported ? Will : Wont, option);
                local[option] = supported;
                if (option == WindowSize && supported) SendSize(stream);
            }
            else if (verb == Will)
            {
                bool supported = option == Echo || option == SuppressGoAhead;
                if (!supported || !remote[option]) Send(stream, Iac, supported ? Do : Dont, option);
                remote[option] = supported;
            }
            else if (verb == Dont)
            {
                if (local[option]) Send(stream, Iac, Wont, option);
                local[option] = false;
            }
            else
            {
                if (remote[option]) Send(stream, Iac, Dont, option);
                remote[option] = false;
            }
        }

        private void SendSize(Stream stream)
        {
            var size = Dimensions;
            SendSub(stream, new byte[] { WindowSize, (byte)(size.Width >> 8), (byte)size.Width,
                (byte)(size.Height >> 8), (byte)size.Height });
        }

        private static void SendSub(Stream stream, IEnumerable<byte> payload)
        {
            var packet = new List<byte> { Iac, Sb };
            foreach (byte value in payload)
            {
                packet.Add(value);
                if (value == Iac) packet.Add(Iac);
            }
            packet.Add(Iac);
            packet.Add(Se);
            var data = packet.ToArray();
            stream.Write(data, 0, data.Length);
        }

        private static void Send(Stream stream, byte first, byte second, byte third)
        {
            stream.Write(new[] { first, second, third }, 0, 3);
        }
    }
}
