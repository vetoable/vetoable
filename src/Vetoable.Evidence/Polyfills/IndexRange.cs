#if NETSTANDARD2_0
// System.Index and System.Range, which netstandard2.0 does not have: the compiler needs them for text[..n] and text[(n + 1)..].
// Internal, only in the netstandard2.0 build, and only what those expressions use. On a string the compiler turns them into
// Substring calls; GetOffset is the one piece of arithmetic that runs.

namespace System
{
    internal readonly struct Index
    {
        private readonly int _value; // from the start: the value; from the end: its complement

        public Index(int value, bool fromEnd = false)
        {
            if (value < 0) throw new ArgumentOutOfRangeException(nameof(value), "An index cannot be negative.");
            _value = fromEnd ? ~value : value;
        }

        public static Index Start => new(0);
        public static Index End => new(0, fromEnd: true);
        public static Index FromStart(int value) => new(value);
        public static Index FromEnd(int value) => new(value, fromEnd: true);

        public int Value => _value < 0 ? ~_value : _value;
        public bool IsFromEnd => _value < 0;

        /// <summary>The offset in a sequence of <paramref name="length"/> elements, unchecked as in the runtime's own Index.</summary>
        public int GetOffset(int length) => IsFromEnd ? length - Value : Value;

        public static implicit operator Index(int value) => FromStart(value);
    }

    internal readonly struct Range(Index start, Index end)
    {
        public Index Start { get; } = start;
        public Index End { get; } = end;

        public static Range StartAt(Index start) => new(start, Index.End);
        public static Range EndAt(Index end) => new(Index.Start, end);
        public static Range All => new(Index.Start, Index.End);

        public (int Offset, int Length) GetOffsetAndLength(int length)
        {
            var (start, end) = (Start.GetOffset(length), End.GetOffset(length));
            if ((uint)end > (uint)length || (uint)start > (uint)end) throw new ArgumentOutOfRangeException(nameof(length));
            return (start, end - start);
        }
    }
}
#endif
