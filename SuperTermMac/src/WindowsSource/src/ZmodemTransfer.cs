using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace SuperTerm
{
    internal sealed class ZmodemRequest
    {
        public readonly bool Upload;
        public volatile string[] Selection;
        public volatile bool Cancelled;
        public bool Shown;

        public ZmodemRequest(bool upload) { Upload = upload; }
    }

    internal sealed class ZmodemTransfer
    {
        private const uint ReceiverFlags = 0x23000000;
        private const int PacketSize = 8192;
        private readonly byte[] buffer = new byte[65537];
        private readonly ZmodemWire wire;
        private readonly Action<string> report;

        public ZmodemTransfer(ZmodemWire wire, Action<string> report)
        {
            this.wire = wire;
            this.report = report;
        }

        public void Download(string directory)
        {
            wire.SendHex(ZFrame.Ready, ReceiverFlags);
            while (true)
            {
                ZHeader header = wire.ReadHeader();
                int ending;
                switch (header.Frame)
                {
                    case ZFrame.Request:
                        wire.SendHex(ZFrame.Ready, ReceiverFlags);
                        break;
                    case ZFrame.SenderInit:
                        wire.ReadPacket(buffer, header.Crc32, out ending);
                        wire.SendHex(ZFrame.Ack);
                        break;
                    case ZFrame.File:
                        ReceiveFile(directory, wire.ReadPacket(buffer, header.Crc32, out ending));
                        wire.SendHex(ZFrame.Ready, ReceiverFlags);
                        break;
                    case ZFrame.FreeSpace:
                        wire.SendHex(ZFrame.Ack, uint.MaxValue);
                        break;
                    case ZFrame.Finish:
                        wire.SendHex(ZFrame.Finish);
                        wire.ReadFinish();
                        return;
                    default:
                        throw Unexpected(header);
                }
            }
        }

        private void ReceiveFile(string directory, int metadataLength)
        {
            int separator = Array.IndexOf(buffer, (byte)0, 0, metadataLength);
            if (separator <= 0) throw new InvalidDataException("ZMODEM 文件名无效。");
            string name = SafeName(Encoding.UTF8.GetString(buffer, 0, separator));
            string size = Encoding.ASCII.GetString(buffer, separator + 1, metadataLength - separator - 1);
            int sizeEnd = size.IndexOfAny(new[] { '\0', ' ' });
            if (sizeEnd >= 0) size = size.Substring(0, sizeEnd);
            uint expectedSize;
            bool hasSize = UInt32.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out expectedSize);
            if (size.Length != 0 && !hasSize) throw new InvalidDataException("ZMODEM 文件大小无效或超过 4 GiB 协议范围。");
            string partial = Path.Combine(directory, ".superterm-" + Guid.NewGuid().ToString("N") + ".part");
            try
            {
                using (var file = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    wire.SendHex(ZFrame.Position);
                    while (true)
                    {
                        ZHeader header = wire.ReadHeader();
                        if (header.Frame == ZFrame.End && header.Value == file.Position)
                        {
                            if (hasSize && file.Position != expectedSize)
                                throw new InvalidDataException("ZMODEM 下载大小与远端声明不一致。");
                            break;
                        }
                        if (header.Frame != ZFrame.Data || header.Value != file.Position) throw Unexpected(header);
                        int ending;
                        do
                        {
                            int count = wire.ReadPacket(buffer, header.Crc32, out ending);
                            if (file.Position + count > (hasSize ? expectedSize : uint.MaxValue))
                                throw new InvalidDataException("ZMODEM 下载大小超过远端声明。");
                            file.Write(buffer, 0, count);
                            if (ending == 'j' || ending == 'k') wire.SendHex(ZFrame.Ack, (uint)file.Position);
                        } while (ending == 'i' || ending == 'j');
                    }
                }
                string savedName = MoveWithoutOverwrite(partial, directory, name);
                report("[ZMODEM 已下载 " + savedName + "]");
            }
            finally
            {
                try { File.Delete(partial); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static string SafeName(string received)
        {
            int slash = received.LastIndexOfAny(new[] { '/', '\\' });
            string name = received.Substring(slash + 1).TrimEnd(' ', '.');
            if (name.Length == 0 || name.Length > 230 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new InvalidDataException("远端发送的文件名无法在 Windows 上使用。");
            string device = name.Split('.')[0].TrimEnd().ToUpperInvariant();
            if (device == "CON" || device == "PRN" || device == "AUX" || device == "NUL" ||
                ((device.StartsWith("COM", StringComparison.Ordinal) || device.StartsWith("LPT", StringComparison.Ordinal)) &&
                    device.Length == 4 && "123456789¹²³".IndexOf(device[3]) >= 0))
                throw new InvalidDataException("远端发送的文件名是 Windows 保留名称。");
            return name;
        }

        private static string MoveWithoutOverwrite(string partial, string directory, string name)
        {
            string stem = Path.GetFileNameWithoutExtension(name), extension = Path.GetExtension(name);
            for (int index = 0; index < 10000; index++)
            {
                string candidate = index == 0 ? name : stem + " (" + index + ")" + extension;
                string target = Path.Combine(directory, candidate);
                if (Directory.Exists(target)) continue;
                try { File.Move(partial, target); return candidate; }
                catch (IOException) { if (!File.Exists(target) && !Directory.Exists(target)) throw; }
            }
            throw new IOException("无法为下载文件分配名称。");
        }

        public void Upload(string[] files, ZHeader receiver)
        {
            foreach (string path in files)
            {
                wire.CheckCancellation();
                using (var file = File.OpenRead(path))
                {
                    if (file.Length > UInt32.MaxValue) throw new IOException("ZMODEM 单文件最大支持不到 4 GiB。");
                    if (SendFile(file, Path.GetFileName(path), receiver))
                    {
                        receiver = Expect(ZFrame.Ready);
                        report("[ZMODEM 已上传 " + Path.GetFileName(path) + "]");
                    }
                    else report("[远端跳过文件 " + Path.GetFileName(path) + "]");
                }
            }
            wire.SendHex(ZFrame.Finish);
            Expect(ZFrame.Finish);
            wire.Write(new byte[] { (byte)'O', (byte)'O' });
        }

        private bool SendFile(FileStream file, string name, ZHeader receiver)
        {
            bool crc32 = (receiver.Value & 0x20000000) != 0;
            byte[] metadata = Encoding.UTF8.GetBytes(name + "\0" + file.Length.ToString(CultureInfo.InvariantCulture) + " 0 0 0\0");
            const uint binaryProtectExisting = 0x01070000;
            wire.SendBinary(ZFrame.File, binaryProtectExisting, crc32);
            Buffer.BlockCopy(metadata, 0, buffer, 0, metadata.Length);
            wire.SendPacket(buffer, metadata.Length, (byte)'k', crc32);
            ZHeader response = Expect(ZFrame.Position, ZFrame.Skip);
            if (response.Frame == ZFrame.Skip) return false;
            if (response.Value > file.Length) throw Unexpected(response);
            file.Position = response.Value;
            int receiverBuffer = (int)(receiver.Value & 0xffff);
            int frameLimit = receiverBuffer == 0 ? Int32.MaxValue : receiverBuffer;
            do
            {
                wire.SendBinary(ZFrame.Data, (uint)file.Position, crc32);
                int remaining = frameLimit;
                do
                {
                    wire.CheckCancellation();
                    int count = file.Read(buffer, 0, Math.Min(PacketSize, remaining));
                    if (count == 0 && file.Position != file.Length) throw new EndOfStreamException();
                    if (receiverBuffer != 0) remaining -= count;
                    byte ending = file.Position == file.Length ? (byte)'h' : remaining == 0 ? (byte)'k' : (byte)'i';
                    wire.SendPacket(buffer, count, ending, crc32);
                    if (ending == 'h') break;
                } while (remaining != 0);
                if (file.Position == file.Length) break;
                response = Expect(ZFrame.Ack, ZFrame.Position);
                if (response.Value != file.Position) throw Unexpected(response);
            } while (file.Position < file.Length);
            wire.SendBinary(ZFrame.End, (uint)file.Position, crc32);
            return true;
        }

        private ZHeader Expect(ZFrame frame, ZFrame alternate = (ZFrame)255)
        {
            for (int attempt = 0; attempt < 16; attempt++)
            {
                ZHeader header = wire.ReadHeader();
                if (header.Frame == frame || header.Frame == alternate) return header;
                if (header.Frame != ZFrame.Ready && header.Frame != ZFrame.Ack) throw Unexpected(header);
            }
            throw new IOException("远端未确认 ZMODEM 传输。");
        }

        private static Exception Unexpected(ZHeader header)
        {
            if (header.Frame == ZFrame.Cancel || header.Frame == ZFrame.Abort) return new OperationCanceledException();
            return new InvalidDataException("远端返回了意外的 ZMODEM 帧 " + header.Frame + "。");
        }
    }
}
