using System;
using System.Buffers;
using System.IO;

namespace Ink_Canvas.UInk
{
    internal sealed class UInkBufferWriter : IBufferWriter<byte>
    {
        private byte[] buffer;

        internal UInkBufferWriter(int capacity = 256) => buffer = new byte[capacity];

        internal int WrittenCount { get; private set; }
        internal ReadOnlySpan<byte> WrittenSpan => buffer.AsSpan(0, WrittenCount);

        internal void Clear() => WrittenCount = 0;
        internal void WriteTo(Stream stream) => stream.Write(buffer, 0, WrittenCount);

        public void Advance(int count)
        {
            if (count < 0 || count > buffer.Length - WrittenCount) throw new ArgumentOutOfRangeException(nameof(count));
            WrittenCount += count;
        }

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            EnsureCapacity(sizeHint);
            return buffer.AsMemory(WrittenCount);
        }

        public Span<byte> GetSpan(int sizeHint = 0)
        {
            EnsureCapacity(sizeHint);
            return buffer.AsSpan(WrittenCount);
        }

        private void EnsureCapacity(int sizeHint)
        {
            if (sizeHint < 0) throw new ArgumentOutOfRangeException(nameof(sizeHint));
            if (Math.Max(1, sizeHint) <= buffer.Length - WrittenCount) return;
            Array.Resize(ref buffer, checked(buffer.Length + Math.Max(buffer.Length, sizeHint)));
        }
    }
}
