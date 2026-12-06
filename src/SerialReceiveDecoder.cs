using System.Text;

namespace SuperTerm
{
    internal sealed class SerialReceiveDecoder
    {
        private readonly Decoder decoder;
        private readonly char[] output;
        private readonly InvalidBytes fallback = new InvalidBytes();

        public SerialReceiveDecoder(Encoding encoding, int chunkSize)
        {
            var configured = (Encoding)encoding.Clone();
            configured.DecoderFallback = fallback;
            decoder = configured.GetDecoder();
            output = new char[configured.GetMaxCharCount(chunkSize)];
        }

        public string Decode(byte[] bytes, int count, out int invalidBytes)
        {
            fallback.Count = 0;
            int length = decoder.GetChars(bytes, 0, count, output, 0);
            invalidBytes = fallback.Count;
            return new string(output, 0, length);
        }

        private sealed class InvalidBytes : DecoderFallback
        {
            public int Count;
            public override int MaxCharCount { get { return 1; } }
            public override DecoderFallbackBuffer CreateFallbackBuffer() { return new Replacement(this); }

            private sealed class Replacement : DecoderFallbackBuffer
            {
                private readonly InvalidBytes owner;
                private bool pending, supplied;

                public Replacement(InvalidBytes owner) { this.owner = owner; }

                public override bool Fallback(byte[] bytesUnknown, int index)
                {
                    owner.Count += bytesUnknown.Length;
                    pending = supplied = true;
                    return true;
                }

                public override int Remaining { get { return pending ? 1 : 0; } }

                public override char GetNextChar()
                {
                    if (!pending) return '\0';
                    pending = false;
                    return '\ufffd';
                }

                public override bool MovePrevious()
                {
                    if (!supplied || pending) return false;
                    pending = true;
                    return true;
                }

                public override void Reset() { pending = supplied = false; }
            }
        }
    }
}
