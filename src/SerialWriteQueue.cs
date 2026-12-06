using System;
using System.Collections.Concurrent;
using System.Threading;

namespace SuperTerm
{
    internal sealed class SerialWriteQueue
    {
        private readonly ConcurrentQueue<WriteRequest> outgoing = new ConcurrentQueue<WriteRequest>();
        private readonly ConcurrentQueue<WriteRequest> replies = new ConcurrentQueue<WriteRequest>();
        private readonly int limit;
        private WriteRequest active;
        private int queuedBytes;

        public SerialWriteQueue(int limit) { this.limit = limit; }

        public bool Enqueue(byte[] bytes, bool paced, bool reply)
        {
            if (bytes.Length == 0) return true;
            if (Interlocked.Add(ref queuedBytes, bytes.Length) > limit)
            {
                Interlocked.Add(ref queuedBytes, -bytes.Length);
                return false;
            }
            (reply ? replies : outgoing).Enqueue(new WriteRequest(bytes, paced));
            return true;
        }

        public ArraySegment<byte> Next(int now, out int wait)
        {
            wait = 40;
            WriteRequest reply;
            if ((active == null || active.Offset == 0) && replies.TryDequeue(out reply))
                return Take(reply, reply.Bytes.Length);

            if (active == null)
            {
                if (!outgoing.TryDequeue(out active)) return default(ArraySegment<byte>);
                active.ReadyAt = unchecked(now + (active.Paced ? 130 : 0));
            }

            int delay = unchecked(active.ReadyAt - now);
            if (delay > 0)
            {
                wait = Math.Min(wait, delay);
                return default(ArraySegment<byte>);
            }

            int maximum = active.Paced ? (active.Offset == 0 ? 8 : 24) : 4096;
            var part = Take(active, Math.Min(maximum, active.Bytes.Length - active.Offset));
            if (active.Offset == active.Bytes.Length) active = null;
            else if (active.Paced) active.ReadyAt = unchecked(now + 15);
            return part;
        }

        private ArraySegment<byte> Take(WriteRequest request, int length)
        {
            var part = new ArraySegment<byte>(request.Bytes, request.Offset, length);
            request.Offset += length;
            Interlocked.Add(ref queuedBytes, -length);
            return part;
        }

        private sealed class WriteRequest
        {
            public readonly byte[] Bytes;
            public readonly bool Paced;
            public int Offset, ReadyAt;
            public WriteRequest(byte[] bytes, bool paced) { Bytes = bytes; Paced = paced; }
        }
    }
}
