using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Autocorrect.Core;

/// <summary>Compact sorted UTF-8 catalog for recognizing forms without invented frequencies.</summary>
internal sealed class LexicalFormIndex
{
    private const int BlockSize = 16;
    private const int MaxWordBytes = 192;
    private static readonly LexicalFormIndex Empty = new([], [], 0);
    private readonly byte[] _words;
    private readonly int[] _blocks;

    private LexicalFormIndex(byte[] words, int[] blocks, int count)
    {
        _words = words;
        _blocks = blocks;
        Count = count;
    }

    internal int Count { get; }

    internal static LexicalFormIndex Load(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            using var compressed = new GZipStream(file, CompressionMode.Decompress);
            using var data = new MemoryStream();
            Span<byte> chunk = stackalloc byte[8192];
            while (true)
            {
                int count = compressed.Read(chunk);
                if (count == 0) break;
                if (data.Length + count > 40 * 1024 * 1024) return Empty;
                data.Write(chunk[..count]);
            }

            var catalog = data.ToArray();
            if (catalog.Length < 8 || !catalog.AsSpan(0, 4).SequenceEqual("ALF1"u8)) return Empty;
            int wordCount = BinaryPrimitives.ReadInt32LittleEndian(catalog.AsSpan(4, 4));
            if (wordCount is < 1 or > 5_000_000) return Empty;
            var blocks = new int[(wordCount + BlockSize - 1) / BlockSize];
            int position = 8, length = 0;
            for (int i = 0; i < wordCount; i++)
            {
                if (position + 2 > catalog.Length) return Empty;
                if (i % BlockSize == 0)
                {
                    if (catalog[position] != 0) return Empty;
                    blocks[i / BlockSize] = position;
                    length = 0;
                }
                int prefix = catalog[position++], suffix = catalog[position++];
                if (prefix > length || suffix == 0 || prefix + suffix > MaxWordBytes ||
                    position + suffix > catalog.Length)
                    return Empty;
                position += suffix;
                length = prefix + suffix;
            }
            return position == catalog.Length ? new LexicalFormIndex(catalog, blocks, wordCount) : Empty;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return Empty;
        }
    }

    internal bool Contains(string word)
    {
        if (Count == 0 || word.Length is < 2 or > 48) return false;
        Span<byte> encoded = stackalloc byte[MaxWordBytes];
        int length = Encoding.UTF8.GetBytes(word.AsSpan(), encoded);
        ReadOnlySpan<byte> sought = encoded[..length];
        int low = 0, high = _blocks.Length - 1;
        while (low <= high)
        {
            int middle = low + (high - low) / 2;
            int block = _blocks[middle];
            int comparison = _words.AsSpan(block + 2, _words[block + 1]).SequenceCompareTo(sought);
            if (comparison == 0) return true;
            if (comparison < 0) low = middle + 1;
            else high = middle - 1;
        }

        if (high < 0) return false;
        int position = _blocks[high];
        int entries = Math.Min(BlockSize, Count - high * BlockSize);
        Span<byte> decoded = stackalloc byte[MaxWordBytes];
        for (int index = 0; index < entries; index++)
        {
            int prefix = _words[position++], suffix = _words[position++];
            _words.AsSpan(position, suffix).CopyTo(decoded[prefix..]);
            position += suffix;
            int comparison = decoded[..(prefix + suffix)].SequenceCompareTo(sought);
            if (comparison == 0) return true;
            if (comparison > 0) return false;
        }
        return false;
    }

    internal int CountWith(SymSpellIndex frequencies) =>
        Count + frequencies.Words.Count(word => !Contains(word.Key));
}
