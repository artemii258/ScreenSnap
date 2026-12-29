using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ScreenSnap.Services;

/// <summary>
/// Pure managed RFC 9649 VP8L Lossless WebP encoder with zero native dependencies.
/// </summary>
public static class WebPEncoder
{
    private const int MaxDimension = 16384;
    private const int MinMatchLength = 2;
    private const int MaxMatchLength = 4096;
    private const int MaxLzDistance = 1048456; // +120 => 1048576 max plane_code
    private const int HashBits = 16;
    private const int HashSize = 1 << HashBits;

    private static readonly int[] CodeLengthCodeOrder =
    {
        17, 18, 0, 1, 2, 3, 4, 5, 16, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15
    };

    private readonly struct Token
    {
        private const ulong CopyFlag = 1UL << 63;
        private readonly ulong _data;

        public bool IsCopy => (_data & CopyFlag) != 0;
        public int G => (int)((_data >> 8) & 0xFFUL);
        public int R => (int)((_data >> 16) & 0xFFUL);
        public int B => (int)(_data & 0xFFUL);
        public int A => (int)((_data >> 24) & 0xFFUL);
        public int Length => (int)(_data & 0xFFFFUL);
        public int PlaneCode => (int)((_data >> 16) & 0x1FFFFFUL);

        private Token(ulong data) => _data = data;

        public static Token Literal(byte r, byte g, byte b, byte a) =>
            new(((ulong)a << 24) | ((ulong)r << 16) | ((ulong)g << 8) | b);

        public static Token Copy(int length, int planeCode) =>
            new(CopyFlag | ((ulong)planeCode << 16) | (uint)length);
    }

    private static int DistanceToPlaneCode(int distance, int width)
    {
        // RFC 9649 §4.2.2 2D spatial distance map (first 6 high-frequency offsets)
        if (distance == width) return 1;                    // (0, 1)
        if (distance == 1) return 2;                        // (1, 0)
        if (distance == width + 1) return 3;                // (1, 1)
        if (width > 1 && distance == width - 1) return 4;   // (-1, 1)
        if (distance == width * 2) return 5;                // (0, 2)
        if (distance == 2) return 6;                        // (2, 0)
        return distance + 120;
    }

    private sealed class LsbBitWriter
    {
        private readonly MemoryStream _stream = new();
        private ulong _bitBuf;
        private int _bitCount;

        public void WriteBits(uint value, int count)
        {
            if (count <= 0) return;
            _bitBuf |= ((ulong)value & ((1UL << count) - 1UL)) << _bitCount;
            _bitCount += count;
            while (_bitCount >= 8)
            {
                _stream.WriteByte((byte)(_bitBuf & 0xFF));
                _bitBuf >>= 8;
                _bitCount -= 8;
            }
        }

        public byte[] ToArray()
        {
            if (_bitCount > 0)
            {
                _stream.WriteByte((byte)(_bitBuf & 0xFF));
                _bitBuf = 0;
                _bitCount = 0;
            }
            return _stream.ToArray();
        }
    }

    private sealed class PrefixCode
    {
        public readonly bool IsSimple;
        public readonly int[] SimpleSymbols; // length 1 or 2 when IsSimple
        public readonly uint[] ReversedCodes;
        public readonly int[] Lengths;

        private PrefixCode(bool isSimple, int[] simpleSymbols, uint[] reversedCodes, int[] lengths)
        {
            IsSimple = isSimple;
            SimpleSymbols = simpleSymbols;
            ReversedCodes = reversedCodes;
            Lengths = lengths;
        }

        public static PrefixCode Build(long[] frequencies)
        {
            int alphabetSize = frequencies.Length;
            var used = new List<int>();
            for (int i = 0; i < alphabetSize; i++)
            {
                if (frequencies[i] > 0)
                    used.Add(i);
            }

            if (used.Count == 0)
            {
                return new PrefixCode(true, new[] { 0 }, new uint[alphabetSize], new int[alphabetSize]);
            }

            if (used.Count <= 2 && used[^1] <= 255)
            {
                var rev = new uint[alphabetSize];
                var lens = new int[alphabetSize];
                if (used.Count == 2)
                {
                    rev[used[0]] = 0;
                    lens[used[0]] = 1;
                    rev[used[1]] = 1;
                    lens[used[1]] = 1;
                }
                return new PrefixCode(true, used.ToArray(), rev, lens);
            }

            int[] lengths = BuildLengthLimitedHuffman(frequencies, maxBits: 15);
            uint[] reversed = BuildCanonicalReversedCodes(lengths);
            return new PrefixCode(false, Array.Empty<int>(), reversed, lengths);
        }

        public void WriteHeader(LsbBitWriter bw)
        {
            if (IsSimple)
            {
                bw.WriteBits(1, 1); // is_simple = 1
                bw.WriteBits((uint)(SimpleSymbols.Length - 1), 1);
                int first = SimpleSymbols[0];
                if (first <= 1)
                {
                    bw.WriteBits(0, 1); // is_first_8bits = 0
                    bw.WriteBits((uint)first, 1);
                }
                else
                {
                    bw.WriteBits(1, 1); // is_first_8bits = 1
                    bw.WriteBits((uint)first, 8);
                }
                if (SimpleSymbols.Length == 2)
                {
                    bw.WriteBits((uint)SimpleSymbols[1], 8);
                }
                return;
            }

            bw.WriteBits(0, 1); // is_simple = 0 (normal)

            // RLE-encode Lengths[0..alphabetSize-1]
            var rleSyms = new List<int>(Lengths.Length);
            var rleEB = new List<int>(Lengths.Length);
            var rleEV = new List<int>(Lengths.Length);
            var clcFreq = new long[19];

            int i = 0;
            while (i < Lengths.Length)
            {
                int len = Lengths[i];
                if (len == 0)
                {
                    int run = 1;
                    while (i + run < Lengths.Length && Lengths[i + run] == 0 && run < 138)
                        run++;

                    if (run >= 11)
                    {
                        rleSyms.Add(18);
                        rleEB.Add(7);
                        rleEV.Add(run - 11);
                        clcFreq[18]++;
                        i += run;
                        continue;
                    }
                    if (run >= 3)
                    {
                        rleSyms.Add(17);
                        rleEB.Add(3);
                        rleEV.Add(run - 3);
                        clcFreq[17]++;
                        i += run;
                        continue;
                    }
                }

                rleSyms.Add(len);
                rleEB.Add(0);
                rleEV.Add(0);
                clcFreq[len]++;
                i++;
            }

            int[] clcLengths = BuildLengthLimitedHuffman(clcFreq, maxBits: 7);
            uint[] clcReversed = BuildCanonicalReversedCodes(clcLengths);

            int numClc = 4;
            for (int k = 18; k >= 4; k--)
            {
                if (clcLengths[CodeLengthCodeOrder[k]] > 0)
                {
                    numClc = k + 1;
                    break;
                }
            }

            bw.WriteBits((uint)(numClc - 4), 4);
            for (int k = 0; k < numClc; k++)
            {
                bw.WriteBits((uint)clcLengths[CodeLengthCodeOrder[k]], 3);
            }

            bw.WriteBits(0, 1); // use_max_symbol = 0 (encode full alphabet)

            for (int t = 0; t < rleSyms.Count; t++)
            {
                int sym = rleSyms[t];
                bw.WriteBits(clcReversed[sym], clcLengths[sym]);
                if (rleEB[t] > 0)
                {
                    bw.WriteBits((uint)rleEV[t], rleEB[t]);
                }
            }
        }

        public void WriteSymbol(LsbBitWriter bw, int symbol)
        {
            int len = Lengths[symbol];
            if (len > 0)
            {
                bw.WriteBits(ReversedCodes[symbol], len);
            }
        }
    }

    public static void Encode(BitmapSource source, Stream output)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(output);

        int width = source.PixelWidth;
        int height = source.PixelHeight;
        if (width < 1 || width > MaxDimension || height < 1 || height > MaxDimension)
            throw new ArgumentOutOfRangeException(nameof(source), $"WebP поддерживает размеры от 1 до {MaxDimension} пикс.");

        BitmapSource bgra = source.Format == PixelFormats.Bgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        bgra.CopyPixels(pixels, stride, 0);

        // Apply Subtract Green transform & pack ARGB uint32 for fast LZ77 comparison
        int count = width * height;
        uint[] argb = new uint[count];
        bool alphaUsed = false;

        for (int i = 0; i < count; i++)
        {
            int p = i * 4;
            byte b = pixels[p];
            byte g = pixels[p + 1];
            byte r = pixels[p + 2];
            byte a = pixels[p + 3];
            if (a != 255) alphaUsed = true;

            byte rt = unchecked((byte)(r - g));
            byte bt = unchecked((byte)(b - g));
            argb[i] = ((uint)a << 24) | ((uint)rt << 16) | ((uint)g << 8) | bt;
        }

        // Tokenize with LZ77 backward references
        var tokens = Tokenize(argb, width);

        // Build frequency histograms for the 5 prefix code alphabets
        var gFreq = new long[280];
        var rFreq = new long[256];
        var bFreq = new long[256];
        var aFreq = new long[256];
        var dFreq = new long[40];

        foreach (Token tok in tokens)
        {
            if (tok.IsCopy)
            {
                EncodePrefix(tok.Length, out int lenCode, out _, out _);
                EncodePrefix(tok.PlaneCode, out int distCode, out _, out _);
                gFreq[256 + lenCode]++;
                dFreq[distCode]++;
            }
            else
            {
                gFreq[tok.G]++;
                rFreq[tok.R]++;
                bFreq[tok.B]++;
                aFreq[tok.A]++;
            }
        }

        PrefixCode gCode = PrefixCode.Build(gFreq);
        PrefixCode rCode = PrefixCode.Build(rFreq);
        PrefixCode bCode = PrefixCode.Build(bFreq);
        PrefixCode aCode = PrefixCode.Build(aFreq);
        PrefixCode dCode = PrefixCode.Build(dFreq);

        // Write VP8L bitstream
        var bw = new LsbBitWriter();
        bw.WriteBits(0x2F, 8);               // signature
        bw.WriteBits((uint)(width - 1), 14);
        bw.WriteBits((uint)(height - 1), 14);
        bw.WriteBits(alphaUsed ? 1u : 0u, 1);
        bw.WriteBits(0, 3);                  // version = 0

        // Single Subtract Green transform
        bw.WriteBits(1, 1);                  // has_transform = 1
        bw.WriteBits(2, 2);                  // SUBTRACT_GREEN_TRANSFORM
        bw.WriteBits(0, 1);                  // no more transforms

        bw.WriteBits(0, 1);                  // use_color_cache = 0
        bw.WriteBits(0, 1);                  // use_meta_prefix = 0

        gCode.WriteHeader(bw);
        rCode.WriteHeader(bw);
        bCode.WriteHeader(bw);
        aCode.WriteHeader(bw);
        dCode.WriteHeader(bw);

        foreach (Token tok in tokens)
        {
            if (tok.IsCopy)
            {
                EncodePrefix(tok.Length, out int lenCode, out int lenEB, out int lenEV);
                EncodePrefix(tok.PlaneCode, out int distCode, out int distEB, out int distEV);
                gCode.WriteSymbol(bw, 256 + lenCode);
                if (lenEB > 0)
                    bw.WriteBits((uint)lenEV, lenEB);
                dCode.WriteSymbol(bw, distCode);
                if (distEB > 0)
                    bw.WriteBits((uint)distEV, distEB);
            }
            else
            {
                gCode.WriteSymbol(bw, tok.G);
                rCode.WriteSymbol(bw, tok.R);
                bCode.WriteSymbol(bw, tok.B);
                aCode.WriteSymbol(bw, tok.A);
            }
        }

        byte[] vp8lPayload = bw.ToArray();
        int pad = vp8lPayload.Length & 1;
        uint riffSize = (uint)(4 + 8 + vp8lPayload.Length + pad);

        Span<byte> header = stackalloc byte[20];
        header[0] = (byte)'R';
        header[1] = (byte)'I';
        header[2] = (byte)'F';
        header[3] = (byte)'F';
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..8], riffSize);
        header[8] = (byte)'W';
        header[9] = (byte)'E';
        header[10] = (byte)'B';
        header[11] = (byte)'P';
        header[12] = (byte)'V';
        header[13] = (byte)'P';
        header[14] = (byte)'8';
        header[15] = (byte)'L';
        BinaryPrimitives.WriteUInt32LittleEndian(header[16..20], (uint)vp8lPayload.Length);

        output.Write(header);
        output.Write(vp8lPayload);
        if (pad != 0)
        {
            output.WriteByte(0);
        }
    }

    private static List<Token> Tokenize(uint[] argb, int width)
    {
        int count = argb.Length;
        var tokens = new List<Token>(Math.Max(16, count / 4));
        int[] head = new int[HashSize];
        Array.Fill(head, -1);

        int i = 0;
        while (i < count)
        {
            int bestLen = 0;
            int bestDist = 0;

            if (i + MinMatchLength <= count)
            {
                int maxLen = Math.Min(MaxMatchLength, count - i);

                // Quick candidate 1: left pixel (dist == 1)
                if (i >= 1 && argb[i] == argb[i - 1])
                {
                    int len = MeasureMatch(argb, i - 1, i, maxLen);
                    if (len > bestLen) { bestLen = len; bestDist = 1; }
                }

                // Quick candidate 2: pixel directly above (dist == width)
                if (bestLen < 16 && i >= width && width <= MaxLzDistance && argb[i] == argb[i - width])
                {
                    int len = MeasureMatch(argb, i - width, i, maxLen);
                    if (len > bestLen) { bestLen = len; bestDist = width; }
                }

                // Hash table candidate (2-pixel pair)
                if (bestLen < 64)
                {
                    uint h = HashPair(argb[i], argb[i + 1]);
                    int cand = head[h];
                    head[h] = i;
                    if (cand >= 0 && (i - cand) <= MaxLzDistance && argb[cand] == argb[i] && argb[cand + 1] == argb[i + 1])
                    {
                        int len = MeasureMatch(argb, cand, i, maxLen);
                        if (len > bestLen) { bestLen = len; bestDist = i - cand; }
                    }
                }
            }

            if (bestLen >= MinMatchLength)
            {
                tokens.Add(Token.Copy(bestLen, DistanceToPlaneCode(bestDist, width)));
                int end = i + bestLen;
                // Update hash for a few skipped positions to preserve match density
                for (int k = i + 1; k < end && k + 1 < count; k += 4)
                {
                    head[HashPair(argb[k], argb[k + 1])] = k;
                }
                i = end;
            }
            else
            {
                uint px = argb[i];
                byte a = (byte)(px >> 24);
                byte r = (byte)(px >> 16);
                byte g = (byte)(px >> 8);
                byte b = (byte)px;
                tokens.Add(Token.Literal(r, g, b, a));
                i++;
            }
        }

        return tokens;
    }

    private static int MeasureMatch(uint[] argb, int refIdx, int curIdx, int maxLen)
    {
        int len = 0;
        while (len < maxLen && argb[refIdx + len] == argb[curIdx + len])
            len++;
        return len;
    }

    private static uint HashPair(uint a, uint b)
    {
        uint v = a * 0x1E35A7BDu ^ b * 0x9E3779B9u;
        return (v >> (32 - HashBits)) & (HashSize - 1);
    }

    private static void EncodePrefix(int value, out int code, out int extraBits, out int extraVal)
    {
        if (value <= 4)
        {
            code = value - 1;
            extraBits = 0;
            extraVal = 0;
            return;
        }

        int v = value - 1;
        int highestBit = 31 - BitOperations.LeadingZeroCount((uint)v);
        extraBits = highestBit - 1;
        code = (highestBit << 1) + ((v >> extraBits) & 1);
        extraVal = v & ((1 << extraBits) - 1);
    }

    private static int[] BuildLengthLimitedHuffman(long[] frequencies, int maxBits)
    {
        int n = frequencies.Length;
        int[] lengths = new int[n];
        var used = new List<(long Freq, int Sym)>();
        for (int i = 0; i < n; i++)
        {
            if (frequencies[i] > 0)
                used.Add((frequencies[i], i));
        }

        if (used.Count == 0)
        {
            // Should not happen normally; guarantee valid Kraft sum = 1
            lengths[0] = 1;
            if (n > 1) lengths[1] = 1;
            return lengths;
        }

        if (used.Count == 1)
        {
            int sym = used[0].Sym;
            lengths[sym] = 1;
            int dummy = sym == 0 ? 1 : 0;
            lengths[dummy] = 1;
            return lengths;
        }

        // Standard Huffman tree using PriorityQueue
        int maxNodes = used.Count * 2;
        int[] left = new int[maxNodes];
        int[] right = new int[maxNodes];
        int[] symOf = new int[maxNodes];
        Array.Fill(left, -1);
        Array.Fill(right, -1);
        Array.Fill(symOf, -1);

        var pq = new PriorityQueue<int, (long Freq, int Id)>();
        int nextId = 0;
        foreach (var (freq, sym) in used)
        {
            int id = nextId++;
            symOf[id] = sym;
            pq.Enqueue(id, (freq, id));
        }

        while (pq.Count > 1)
        {
            pq.TryDequeue(out int a, out var prioA);
            pq.TryDequeue(out int b, out var prioB);
            int parent = nextId++;
            left[parent] = a;
            right[parent] = b;
            pq.Enqueue(parent, (prioA.Freq + prioB.Freq, parent));
        }

        int root = pq.Dequeue();
        var stack = new Stack<(int Node, int Depth)>();
        stack.Push((root, 0));
        while (stack.Count > 0)
        {
            var (node, depth) = stack.Pop();
            if (symOf[node] >= 0)
            {
                lengths[symOf[node]] = Math.Max(1, depth);
            }
            else
            {
                if (left[node] >= 0) stack.Push((left[node], depth + 1));
                if (right[node] >= 0) stack.Push((right[node], depth + 1));
            }
        }

        // Clamp lengths to maxBits and enforce exact Kraft sum = 1
        bool overflowed = false;
        for (int i = 0; i < n; i++)
        {
            if (lengths[i] > maxBits)
            {
                lengths[i] = maxBits;
                overflowed = true;
            }
        }

        if (overflowed)
        {
            long target = 1L << maxBits;
            long kraft = 0;
            for (int i = 0; i < n; i++)
            {
                if (lengths[i] > 0)
                    kraft += 1L << (maxBits - lengths[i]);
            }

            // Sort used symbols by length descending (longest first), then freq ascending
            used.Sort((a, b) =>
            {
                int cmp = lengths[b.Sym].CompareTo(lengths[a.Sym]);
                return cmp != 0 ? cmp : a.Freq.CompareTo(b.Freq);
            });

            while (kraft > target)
            {
                bool changed = false;
                for (int k = 0; k < used.Count; k++)
                {
                    int sym = used[k].Sym;
                    if (lengths[sym] < maxBits)
                    {
                        long oldW = 1L << (maxBits - lengths[sym]);
                        lengths[sym]++;
                        kraft -= oldW >> 1;
                        changed = true;
                        break;
                    }
                }
                if (!changed) break;
            }

            while (kraft < target)
            {
                bool changed = false;
                for (int k = used.Count - 1; k >= 0; k--)
                {
                    int sym = used[k].Sym;
                    if (lengths[sym] > 1)
                    {
                        long add = 1L << (maxBits - lengths[sym]);
                        if (kraft + add <= target)
                        {
                            lengths[sym]--;
                            kraft += add;
                            changed = true;
                            break;
                        }
                    }
                }
                if (!changed) break;
            }
        }

        return lengths;
    }

    private static uint[] BuildCanonicalReversedCodes(int[] lengths)
    {
        int maxLen = 0;
        foreach (int l in lengths)
        {
            if (l > maxLen) maxLen = l;
        }

        var revCodes = new uint[lengths.Length];
        if (maxLen == 0) return revCodes;

        int[] blCount = new int[maxLen + 1];
        foreach (int l in lengths)
        {
            if (l > 0) blCount[l]++;
        }

        uint[] nextCode = new uint[maxLen + 1];
        uint code = 0;
        for (int bits = 1; bits <= maxLen; bits++)
        {
            code = (code + (uint)blCount[bits - 1]) << 1;
            nextCode[bits] = code;
        }

        for (int sym = 0; sym < lengths.Length; sym++)
        {
            int len = lengths[sym];
            if (len > 0)
            {
                uint c = nextCode[len]++;
                revCodes[sym] = ReverseBits(c, len);
            }
        }

        return revCodes;
    }

    private static uint ReverseBits(uint value, int length)
    {
        uint result = 0;
        for (int i = 0; i < length; i++)
        {
            result = (result << 1) | (value & 1u);
            value >>= 1;
        }
        return result;
    }
}
