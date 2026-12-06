using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace SuperTerm
{
    internal enum ZFrame : byte
    {
        Request, Ready, SenderInit, Ack, File, Skip, Nak, Abort, Finish, Position, Data, End, FileError,
        Crc, Challenge, Complete, Cancel, FreeSpace, Command, Stderr
    }

    internal struct ZHeader
    {
        public ZFrame Frame;
        public uint Value;
        public bool Crc32;
    }

    internal sealed class ZmodemWire
    {
        private const byte Escape = 0x18, Pad = 0x2a;
        private static readonly byte[] HexPrefix = { Pad, Pad, Escape, (byte)'B' };
        private static readonly uint[] Crc32Table = MakeCrc32Table();
        private readonly Stream stream;
        private readonly Func<bool> available, closed, stopping;
        private readonly byte[] input = new byte[16384];
        private int first, last, lastRead, candidateAt, cancelBytes;
        public Func<bool> Cancelled;

        public ZmodemWire(Stream stream, Func<bool> available, Func<bool> closed, Func<bool> stopping)
        {
            this.stream = stream;
            this.available = available;
            this.closed = closed;
            this.stopping = stopping;
        }

        public void CheckCancellation()
        {
            if (stopping() || (Cancelled != null && Cancelled())) throw new OperationCanceledException();
            if (closed() && first == last && !available()) throw new EndOfStreamException();
        }

        private void Fill()
        {
            if (last == input.Length && first != 0)
            {
                Buffer.BlockCopy(input, first, input, 0, last - first);
                last -= first;
                first = 0;
            }
            if (first == last) first = last = 0;
            if (last < input.Length && available())
            {
                int count = stream.Read(input, last, input.Length - last);
                if (count != 0) lastRead = Environment.TickCount;
                last += count;
            }
        }

        // Keep a partial header across SSH reads. Ordinary output goes straight to the UTF-8 decoder.
        public bool ReadTerminal(Action<byte[], int, int> text, out ZHeader header)
        {
            Fill();
            int start = first;
            header = new ZHeader();
            while (first < last)
            {
                int star = Array.IndexOf(input, Pad, first, last - first);
                if (star < 0) { first = last; break; }
                first = star;
                int prefix = 0;
                while (prefix < HexPrefix.Length && first + prefix < last &&
                    input[first + prefix] == HexPrefix[prefix]) prefix++;
                if (prefix == HexPrefix.Length)
                {
                    int ending = first + 18;
                    if (ending < last && (input[ending] & 0x7f) == 13) ending++;
                    if (ending < last && (input[ending] & 0x7f) == 10 &&
                        TryHexHeader(input, first + 4, out header) &&
                        (header.Frame == ZFrame.Request || header.Frame == ZFrame.Ready))
                    {
                        if (first > start) text(input, start, first - start);
                        first = ending + 1;
                        candidateAt = 0;
                        return true;
                    }
                    if (ending >= last && CanWaitForPrefix(1000)) break;
                }
                else if (first + prefix == last && CanWaitForPrefix(prefix > 2 ? 1000 : 100)) break;
                candidateAt = 0;
                first++;
            }
            if (first > start) text(input, start, first - start);
            return false;
        }

        private bool CanWaitForPrefix(int milliseconds)
        {
            if (closed()) return false;
            if (candidateAt == 0) candidateAt = Environment.TickCount;
            return unchecked(Environment.TickCount - candidateAt) < milliseconds;
        }

        public void Begin()
        {
            lastRead = Environment.TickCount;
            cancelBytes = 0;
        }

        private int Next()
        {
            while (first == last)
            {
                CheckCancellation();
                Fill();
                if (first < last) break;
                if (unchecked(Environment.TickCount - lastRead) >= 20000)
                    throw new IOException("ZMODEM 等待远端响应超时。");
                Thread.Sleep(10);
            }
            int value = input[first++];
            cancelBytes = value == Escape ? cancelBytes + 1 : 0;
            if (cancelBytes >= 5) throw new OperationCanceledException();
            return value;
        }

        private int NextContent()
        {
            int value;
            do { value = Next(); } while ((value & 0x7f) == 0x11 || (value & 0x7f) == 0x13);
            return value;
        }

        private int Unescape()
        {
            int value = NextContent();
            if (value != Escape) return value;
            value = NextContent();
            while (value == Escape) value = NextContent();
            if (value >= 'h' && value <= 'k') return value + 256;
            if (value == 'l') return 0x7f;
            if (value == 'm') return 0xff;
            if ((value & 0x60) == 0x40) return value ^ 0x40;
            throw new InvalidDataException("ZMODEM 转义字节无效。");
        }

        public ZHeader ReadHeader()
        {
            byte[] bytes = new byte[14];
            int scanned = 0;
            while (scanned++ < 65536)
            {
                CheckCancellation();
                if (NextContent() != Pad) continue;
                int value;
                do { value = NextContent(); } while (value == Pad);
                if (value != Escape) continue;
                int format = NextContent();
                if (format == 'B')
                {
                    for (int i = 0; i < 14; i++) bytes[i] = (byte)NextContent();
                    int ending = NextContent() & 0x7f;
                    if (ending == 13) ending = NextContent() & 0x7f;
                    ZHeader hex;
                    if (ending == 10 && TryHexHeader(bytes, 0, out hex)) return hex;
                    throw new InvalidDataException("ZMODEM 帧头校验失败。");
                }
                if (format != 'A' && format != 'C') continue;
                bool crc32 = format == 'C';
                for (int i = 0; i < 5; i++) bytes[i] = ReadEscapedByte();
                VerifyCrc(bytes, 5, crc32);
                return Header(bytes, crc32);
            }
            throw new InvalidDataException("无法找到 ZMODEM 帧头。");
        }

        private byte ReadEscapedByte()
        {
            int value = Unescape();
            if (value > 255) throw new InvalidDataException("ZMODEM 数据帧提前结束。");
            return (byte)value;
        }

        public int ReadPacket(byte[] buffer, bool crc32, out int ending)
        {
            CheckCancellation();
            int count = 0, value;
            while ((value = Unescape()) <= 255)
            {
                if (count == buffer.Length - 1) throw new InvalidDataException("ZMODEM 数据包过长。");
                buffer[count++] = (byte)value;
            }
            ending = value - 256;
            buffer[count] = (byte)ending;
            VerifyCrc(buffer, count + 1, crc32);
            return count;
        }

        private void VerifyCrc(byte[] bytes, int length, bool crc32)
        {
            uint expected = crc32 ? Crc32(bytes, length) : Crc16(bytes, length);
            uint received = ReadEscapedByte();
            if (crc32)
            {
                for (int i = 1; i < 4; i++) received |= (uint)ReadEscapedByte() << (8 * i);
            }
            else received = (received << 8) | ReadEscapedByte();
            if (expected != received) throw new InvalidDataException("ZMODEM 数据校验失败。");
        }

        private static bool TryHexHeader(byte[] source, int start, out ZHeader header)
        {
            header = new ZHeader();
            var bytes = new byte[7];
            for (int i = 0; i < bytes.Length; i++)
            {
                int high = HexValue(source[start + 2 * i]), low = HexValue(source[start + 2 * i + 1]);
                if (high < 0 || low < 0) return false;
                bytes[i] = (byte)((high << 4) | low);
            }
            if (Crc16(bytes, 5) != ((uint)bytes[5] << 8 | bytes[6])) return false;
            header = Header(bytes, false);
            return true;
        }

        private static int HexValue(byte value)
        {
            if (value >= '0' && value <= '9') return value - '0';
            value = (byte)(value | 0x20);
            return value >= 'a' && value <= 'f' ? value - 'a' + 10 : -1;
        }

        private static ZHeader Header(byte[] bytes, bool crc32)
        {
            return new ZHeader { Frame = (ZFrame)bytes[0], Crc32 = crc32,
                Value = bytes[1] | (uint)bytes[2] << 8 | (uint)bytes[3] << 16 | (uint)bytes[4] << 24 };
        }

        private static byte[] HeaderBytes(ZFrame frame, uint value)
        {
            return new[] { (byte)frame, (byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24) };
        }

        public void SendHex(ZFrame frame, uint value = 0)
        {
            byte[] bytes = HeaderBytes(frame, value);
            uint crc = Crc16(bytes, bytes.Length);
            var text = new StringBuilder("**\u0018B");
            foreach (byte item in bytes) text.Append(item.ToString("x2", CultureInfo.InvariantCulture));
            text.Append(crc.ToString("x4", CultureInfo.InvariantCulture)).Append("\r\n");
            if (frame != ZFrame.Finish && frame != ZFrame.Ack) text.Append('\x11');
            Write(Encoding.ASCII.GetBytes(text.ToString()));
        }

        public void SendBinary(ZFrame frame, uint value, bool crc32)
        {
            byte[] bytes = HeaderBytes(frame, value);
            using (var frameBytes = new MemoryStream(24))
            {
                frameBytes.WriteByte(Pad);
                frameBytes.WriteByte(Escape);
                frameBytes.WriteByte((byte)(crc32 ? 'C' : 'A'));
                foreach (byte item in bytes) EscapeByte(frameBytes, item);
                WriteCrc(frameBytes, bytes, bytes.Length, crc32);
                Write(frameBytes.ToArray());
            }
        }

        public void SendPacket(byte[] bytes, int length, byte ending, bool crc32)
        {
            bytes[length] = ending;
            using (var packet = new MemoryStream(2 * length + 12))
            {
                for (int i = 0; i < length; i++) EscapeByte(packet, bytes[i]);
                packet.WriteByte(Escape);
                packet.WriteByte(ending);
                WriteCrc(packet, bytes, length + 1, crc32);
                if (ending == 'k') packet.WriteByte(0x11);
                Write(packet.ToArray());
            }
        }

        private static void WriteCrc(Stream output, byte[] bytes, int length, bool crc32)
        {
            uint crc = crc32 ? Crc32(bytes, length) : Crc16(bytes, length);
            if (crc32)
                for (int i = 0; i < 4; i++) EscapeByte(output, (byte)(crc >> (8 * i)));
            else
            {
                EscapeByte(output, (byte)(crc >> 8));
                EscapeByte(output, (byte)crc);
            }
        }

        private static void EscapeByte(Stream output, byte value)
        {
            if ((value & 0x60) == 0)
            {
                output.WriteByte(Escape);
                value ^= 0x40;
            }
            output.WriteByte(value);
        }

        public void Write(byte[] bytes)
        {
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush();
        }

        public void ReadFinish()
        {
            // The files are already verified when the peer sends ZFIN. Keep any shell output
            // that arrives in place of the optional final "OO" from the sender.
            int started = Environment.TickCount;
            int offset = 0;
            while (offset < 32)
            {
                int value = PeekFinishByte(offset, started);
                if (value < 0) return;
                int original = value & 0x7f;
                if (original != 13 && original != 10 && original != 0x11 && original != 0x13) break;
                offset++;
            }
            if (offset < 32 && PeekFinishByte(offset, started) == 'O' && PeekFinishByte(offset + 1, started) == 'O')
                first += offset + 2;
        }

        private int PeekFinishByte(int offset, int started)
        {
            while (last - first <= offset)
            {
                if (stopping() || (Cancelled != null && Cancelled())) return -1;
                Fill();
                if (last - first > offset) break;
                if (closed() || unchecked(Environment.TickCount - started) >= 1000) return -1;
                Thread.Sleep(10);
            }
            return input[first + offset];
        }

        public void Abort()
        {
            if (!closed() && !stopping())
                Write(new byte[] { 24, 24, 24, 24, 24, 24, 24, 24, 8, 8, 8, 8, 8, 8, 8, 8 });
            // Discard unread bytes belonging to the aborted transfer.
            first = last;
        }

        private static uint Crc16(byte[] bytes, int length)
        {
            uint crc = 0;
            for (int i = 0; i < length; i++)
            {
                crc ^= (uint)bytes[i] << 8;
                for (int bit = 0; bit < 8; bit++) crc = (crc << 1) ^ ((crc & 0x8000) != 0 ? 0x1021u : 0);
            }
            return crc & 0xffff;
        }

        private static uint[] MakeCrc32Table()
        {
            var table = new uint[256];
            for (uint index = 0; index < table.Length; index++)
            {
                uint value = index;
                for (int bit = 0; bit < 8; bit++) value = (value >> 1) ^ ((value & 1) != 0 ? 0xedb88320u : 0);
                table[index] = value;
            }
            return table;
        }

        private static uint Crc32(byte[] bytes, int length)
        {
            uint crc = uint.MaxValue;
            for (int i = 0; i < length; i++) crc = (crc >> 8) ^ Crc32Table[(byte)(crc ^ bytes[i])];
            return ~crc;
        }
    }
}
