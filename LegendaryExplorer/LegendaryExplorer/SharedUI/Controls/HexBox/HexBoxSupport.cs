using System;
using System.Text;
using System.Windows.Media;

namespace LegendaryExplorer.SharedUI.Controls
{
    /// <summary>
    /// Whether <see cref="HexBoxWPF"/> displays hex digits in upper or lower case.
    /// </summary>
    public enum HexCasing
    {
        Upper = 0,
        Lower = 1
    }

    /// <summary>
    /// Translates between byte values and the characters shown in the string view of <see cref="HexBoxWPF"/>.
    /// </summary>
    public interface IHexBoxCharConverter
    {
        char ToChar(byte b);
        byte ToByte(char c);
    }

    /// <summary>
    /// ANSI byte/char conversion. Control characters and the C1 range are shown as '.'.
    /// </summary>
    public sealed class DefaultHexBoxCharConverter : IHexBoxCharConverter
    {
        public static DefaultHexBoxCharConverter Instance { get; } = new();

        public char ToChar(byte b) => b > 0x1F && !(b > 0x7E && b < 0xA0) ? (char)b : '.';

        public byte ToByte(char c) => (byte)c;

        public override string ToString() => "ANSI (Default)";
    }

    /// <summary>
    /// A highlighted byte range in a <see cref="HexBoxWPF"/>. <see cref="End"/> is inclusive.
    /// </summary>
    public sealed class HexBoxHighlightRegion : IEquatable<HexBoxHighlightRegion>
    {
        public long Start { get; set; }
        public long End { get; set; }
        public Color ForeColor { get; set; }
        public Color BackColor { get; set; }
        public string Label { get; set; }
        internal bool UseDefaultColors { get; set; }

        public bool IsWithin(long t) => t >= Start && t <= End;

        public void Merge(HexBoxHighlightRegion other)
        {
            Start = Math.Min(Start, other.Start);
            End = Math.Max(End, other.End);
        }

        public bool Overlaps(HexBoxHighlightRegion other) => IsWithin(other.Start) || IsWithin(other.End) || other.IsWithin(Start);

        public bool Equals(HexBoxHighlightRegion other) => other is not null && other.Start == Start && other.End == End;

        public override bool Equals(object obj) => obj is HexBoxHighlightRegion other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(Start, End);
    }

    public enum HexBoxFindType
    {
        Text,
        Hex
    }

    /// <summary>
    /// How the <see cref="HexBoxWPF"/> search bar interprets its query text.
    /// </summary>
    public enum HexBoxSearchMode
    {
        /// <summary>Parses valid hex byte sequences as hex and everything else as text.</summary>
        Auto,
        /// <summary>Parses the query strictly as hex bytes.</summary>
        Hex,
        /// <summary>Matches the query as ASCII/Latin-1 text.</summary>
        Text
    }

    /// <summary>
    /// A byte range matched by the <see cref="HexBoxWPF"/> search bar. <see cref="End"/> is inclusive.
    /// </summary>
    public readonly record struct HexBoxSearchMatch(long Start, long Length)
    {
        public long End => Start + Length - 1;
        public bool IsWithin(long index) => Length > 0 && index >= Start && index <= End;
    }

    /// <summary>
    /// Options for <see cref="HexBoxWPF.Find"/>.
    /// </summary>
    public sealed class HexBoxFindOptions
    {
        private bool _matchCase;
        private string _text;

        public bool IsValid { get; set; }

        internal byte[] FindBuffer { get; private set; }
        internal byte[] FindBufferLowerCase { get; private set; }
        internal byte[] FindBufferUpperCase { get; private set; }

        public bool MatchCase
        {
            get => _matchCase;
            set
            {
                _matchCase = value;
                UpdateFindBuffer();
            }
        }

        public string Text
        {
            get => _text;
            set
            {
                _text = value;
                UpdateFindBuffer();
            }
        }

        public byte[] Hex { get; set; }

        public HexBoxFindType Type { get; set; }

        private void UpdateFindBuffer()
        {
            string text = Text ?? string.Empty;
            FindBuffer = Encoding.ASCII.GetBytes(text);
            FindBufferLowerCase = Encoding.ASCII.GetBytes(text.ToLowerInvariant());
            FindBufferUpperCase = Encoding.ASCII.GetBytes(text.ToUpperInvariant());
        }
    }

    /// <summary>
    /// A byte index plus the nibble (0 = high, 1 = low) the caret is on.
    /// </summary>
    internal readonly record struct HexBytePosition(long Index, int CharacterPosition);
}
