using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;

namespace SuperTerm
{
    internal sealed class TerminalVideo : IDisposable
    {
        public const int FramesPerSecond = 5;
        private const long MaximumBytes = 1900000000;
        private readonly FileStream stream;
        private readonly BinaryWriter writer;
        private readonly List<Frame> frames = new List<Frame>();
        private readonly long totalFrames, streamFrames, movie;
        private byte[] previous;
        private bool finished;
        public readonly Size Size;

        public TerminalVideo(Size size)
        {
            Size = size;
            stream = new FileStream(Path.Combine(Path.GetTempPath(), "SuperTerm-video-" + Guid.NewGuid().ToString("N") + ".tmp"),
                FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.DeleteOnClose);
            writer = new BinaryWriter(stream);
            try
            {
                FourCC("RIFF"); writer.Write(0); FourCC("AVI ");
                long header = BeginList("hdrl");
                FourCC("avih"); writer.Write(56);
                writer.Write(1000000 / FramesPerSecond); writer.Write(0); writer.Write(0); writer.Write(0x10);
                totalFrames = stream.Position;
                writer.Write(0); writer.Write(0); writer.Write(1); writer.Write(0);
                writer.Write(size.Width); writer.Write(size.Height);
                for (int index = 0; index < 4; index++) writer.Write(0);
                long track = BeginList("strl");
                FourCC("strh"); writer.Write(56);
                FourCC("vids"); FourCC("MJPG"); writer.Write(0); writer.Write(0); writer.Write(0);
                writer.Write(1); writer.Write(FramesPerSecond); writer.Write(0);
                streamFrames = stream.Position;
                writer.Write(0); writer.Write(0); writer.Write(-1); writer.Write(0);
                writer.Write((short)0); writer.Write((short)0); writer.Write((short)size.Width); writer.Write((short)size.Height);
                FourCC("strf"); writer.Write(40);
                writer.Write(40); writer.Write(size.Width); writer.Write(size.Height);
                writer.Write((short)1); writer.Write((short)24); FourCC("MJPG");
                writer.Write(size.Width * size.Height * 3);
                for (int index = 0; index < 4; index++) writer.Write(0);
                EndList(track);
                EndList(header);
                movie = BeginList("movi");
            }
            catch { writer.Dispose(); throw; }
        }

        public bool AddFrame(Bitmap bitmap, int frameIndex)
        {
            if (!RepeatUntil(frameIndex)) return false;
            using (var encoded = new MemoryStream())
            {
                bitmap.Save(encoded, ImageFormat.Jpeg);
                previous = encoded.ToArray();
            }
            return WriteFrame();
        }

        public bool RepeatUntil(int frameCount)
        {
            while (previous != null && frames.Count < frameCount)
                if (!WriteFrame()) return false;
            return true;
        }

        private bool WriteFrame()
        {
            if (stream.Position + previous.Length + (frames.Count + 1L) * 16 + 32 > MaximumBytes) return false;
            frames.Add(new Frame { Offset = checked((int)(stream.Position - movie - 4)), Length = previous.Length });
            FourCC("00dc"); writer.Write(previous.Length); writer.Write(previous);
            if ((previous.Length & 1) != 0) writer.Write((byte)0);
            return true;
        }

        public void Complete(int frameCount)
        {
            if (finished) return;
            RepeatUntil(frameCount);
            EndList(movie);
            FourCC("idx1"); writer.Write(frames.Count * 16);
            foreach (var frame in frames)
            {
                FourCC("00dc"); writer.Write(0x10); writer.Write(frame.Offset); writer.Write(frame.Length);
            }
            WriteAt(4, checked((int)stream.Length - 8));
            WriteAt(totalFrames, frames.Count);
            WriteAt(streamFrames, frames.Count);
            writer.Flush();
            finished = true;
        }

        public void Save(string path)
        {
            ProfileStore.WriteAtomically(path, destination =>
            {
                stream.Position = 0;
                stream.CopyTo(destination);
            });
        }

        private void FourCC(string value) { writer.Write(Encoding.ASCII.GetBytes(value)); }

        private long BeginList(string type)
        {
            FourCC("LIST");
            long position = stream.Position;
            writer.Write(0); FourCC(type);
            return position;
        }

        private void EndList(long position) { WriteAt(position, checked((int)(stream.Position - position - 4))); }

        private void WriteAt(long position, int value)
        {
            long current = stream.Position;
            stream.Position = position;
            writer.Write(value);
            stream.Position = current;
        }

        public void Dispose() { writer.Dispose(); }

        private struct Frame { public int Offset, Length; }
    }
}
