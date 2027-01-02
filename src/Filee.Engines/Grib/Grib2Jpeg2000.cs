// JPEG 2000 Part 1 codestream decoder for GRIB2 data representation template 5.40
// (and local template 5.40000). Implements MQ arithmetic decoding, EBCOT tier-1 coding
// passes, tier-2 tag-tree packet headers and inverse 5/3 (and 9/7) wavelet synthesis.
// Reference: ISO/IEC 15444-1 Annexes B, C, D, E, F.

using System.Buffers.Binary;
using System.Numerics;

namespace Filee.Engines.Grib;

internal static class Grib2Jpeg2000
{
    public static float[] Decode(ReadOnlySpan<byte> s5, ReadOnlySpan<byte> codestream, int count)
    {
        if (s5.Length < 22)
            throw new InvalidDataException("GRIB: truncated JPEG 2000 packing template.");
        var reference = BinaryPrimitives.ReadSingleBigEndian(s5.Slice(11, 4));
        var binary = Grib2Reader.SignMagnitude16(BinaryPrimitives.ReadUInt16BigEndian(s5.Slice(15, 2)));
        var dec = Grib2Reader.SignMagnitude16(BinaryPrimitives.ReadUInt16BigEndian(s5.Slice(17, 2)));
        var bitsPerValue = s5[19];
        if (bitsPerValue == 0)
        {
            var constant = new float[count];
            Array.Fill(constant, reference);
            return constant;
        }
        if (bitsPerValue > 32)
            throw new InvalidDataException("GRIB: JPEG 2000 bits-per-value out of range.");
        if (codestream.Length < 4 || codestream[0] != 0xFF || codestream[1] != 0x4F)
            throw new InvalidDataException("GRIB: JPEG 2000 SOC marker is missing.");
        var (r, step) = Grib2Reader.Scale(reference, binary, dec);
        var samples = new J2kDecoder(codestream).Decode();
        if (samples.Length != count)
            throw new InvalidDataException($"GRIB: JPEG 2000 decoded {samples.Length} samples, expected {count}.");
        var values = new float[count];
        for (var i = 0; i < count; i++)
            values[i] = (float)(r + samples[i] * step);
        return values;
    }

    private sealed class J2kDecoder
    {
        private readonly byte[] _data;
        private int _xsiz, _ysiz, _xosiz, _yosiz, _xtsiz, _ytsiz, _xtosiz, _ytosiz;
        private int _csiz;
        private readonly List<int> _bitDepth = [];
        private readonly List<int> _xRsiz = [];
        private readonly List<int> _yRsiz = [];
        private int _progression, _layers, _decomp;
        private int _cbWidthExp = 4, _cbHeightExp = 4, _cbStyle, _transform;
        private int _precinctWidthExp = 15, _precinctHeightExp = 15;
        private int _qGuard, _qStyle;
        private readonly List<(int Exp, int Mantissa)> _qSteps = [];
        private byte[] _tileData = [];

        public J2kDecoder(ReadOnlySpan<byte> data) => _data = data.ToArray();

        public double[] Decode()
        {
            ParseMainHeader();
            if (_csiz != 1)
                throw new InvalidDataException("GRIB: multi-component JPEG 2000 codestream is not supported.");
            var tileParts = new List<(int Tx0, int Ty0, int Tx1, int Ty1, byte[] Data)>();
            ParseTileParts(tileParts);
            var output = new double[_xsiz * _ysiz];
            foreach (var (tx0, ty0, tx1, ty1, partData) in tileParts)
            {
                _tileData = partData;
                var tile = DecodeTile(tx0, ty0, tx1, ty1);
                var tw = tx1 - tx0;
                for (var y = 0; y < ty1 - ty0; y++)
                    Array.Copy(tile, y * tw, output, (y + ty0 - _yosiz) * _xsiz + tx0 - _xosiz, tw);
            }
            return output;
        }

        private void ParseMainHeader()
        {
            var pos = 2;
            while (pos + 2 <= _data.Length)
            {
                if (_data[pos] != 0xFF)
                    throw new InvalidDataException("GRIB: JPEG 2000 marker missing.");
                var marker = _data[pos + 1];
                pos += 2;
                if (marker == 0xD9 || marker == 0x90)
                    break;
                if (pos + 2 > _data.Length)
                    break;
                var length = BinaryPrimitives.ReadUInt16BigEndian(_data.AsSpan(pos, 2));
                if (length < 2 || pos + length > _data.Length)
                    throw new InvalidDataException("GRIB: invalid JPEG 2000 marker length.");
                var body = _data.AsSpan(pos + 2, length - 2);
                switch (marker)
                {
                    case 0x51: ParseSiz(body); break;
                    case 0x52: ParseCod(body); break;
                    case 0x5C: ParseQcd(body); break;
                }
                pos += length;
            }
            if (_csiz == 0 || _qSteps.Count == 0)
                throw new InvalidDataException("GRIB: incomplete JPEG 2000 main header.");
        }

        private void ParseSiz(ReadOnlySpan<byte> b)
        {
            if (b.Length < 36)
                throw new InvalidDataException("GRIB: truncated JPEG 2000 SIZ.");
            _xsiz = (int)BinaryPrimitives.ReadUInt32BigEndian(b[2..6]);
            _ysiz = (int)BinaryPrimitives.ReadUInt32BigEndian(b[6..10]);
            _xosiz = (int)BinaryPrimitives.ReadUInt32BigEndian(b[10..14]);
            _yosiz = (int)BinaryPrimitives.ReadUInt32BigEndian(b[14..18]);
            _xtsiz = (int)BinaryPrimitives.ReadUInt32BigEndian(b[18..22]);
            _ytsiz = (int)BinaryPrimitives.ReadUInt32BigEndian(b[22..26]);
            _xtosiz = (int)BinaryPrimitives.ReadUInt32BigEndian(b[26..30]);
            _ytosiz = (int)BinaryPrimitives.ReadUInt32BigEndian(b[30..34]);
            _csiz = BinaryPrimitives.ReadUInt16BigEndian(b[34..36]);
            if (b.Length < 36 + 3 * _csiz)
                throw new InvalidDataException("GRIB: truncated JPEG 2000 SIZ component list.");
            for (var i = 0; i < _csiz; i++)
            {
                _bitDepth.Add((b[36 + 3 * i] & 0x7F) + 1);
                _xRsiz.Add(b[37 + 3 * i]);
                _yRsiz.Add(b[38 + 3 * i]);
            }
        }

        private void ParseCod(ReadOnlySpan<byte> b)
        {
            if (b.Length < 10)
                throw new InvalidDataException("GRIB: truncated JPEG 2000 COD.");
            _progression = b[1];
            _layers = BinaryPrimitives.ReadUInt16BigEndian(b[2..4]);
            _decomp = b[5];
            _cbWidthExp = b[6];
            _cbHeightExp = b[7];
            _cbStyle = b[8];
            _transform = b[9];
            if (b.Length >= 16 && (b[10] != 0 || b[14] != 0))
            {
                _precinctWidthExp = b[11];
                _precinctHeightExp = b[15];
            }
        }

        private void ParseQcd(ReadOnlySpan<byte> b)
        {
            if (b.Length < 1)
                throw new InvalidDataException("GRIB: truncated JPEG 2000 QCD.");
            _qGuard = b[0] >> 5;
            _qStyle = b[0] & 0x1F;
            _qSteps.Clear();
            if (_qStyle == 0)
            {
                for (var i = 1; i < b.Length; i++)
                    _qSteps.Add((b[i] >> 3, 0));
            }
            else if (_qStyle is 1 or 2)
            {
                for (var i = 1; i + 2 <= b.Length; i += 2)
                {
                    var v = BinaryPrimitives.ReadUInt16BigEndian(b[i..(i + 2)]);
                    _qSteps.Add(((v >> 11) & 0x1F, v & 0x7FF));
                }
            }
            else
                throw new InvalidDataException("GRIB: unsupported JPEG 2000 quantization style.");
        }

        private void ParseTileParts(List<(int, int, int, int, byte[])> tileParts)
        {
            var pos = 0;
            while (pos + 2 <= _data.Length)
            {
                if (_data[pos] != 0xFF) { pos++; continue; }
                var marker = _data[pos + 1];
                if (marker == 0xD9) break;
                if (marker != 0x90) { pos += 2; continue; }
                var sotStart = pos;
                if (pos + 12 > _data.Length)
                    throw new InvalidDataException("GRIB: truncated JPEG 2000 SOT.");
                var length = BinaryPrimitives.ReadUInt16BigEndian(_data.AsSpan(pos + 2, 2));
                var tileIndex = BinaryPrimitives.ReadUInt16BigEndian(_data.AsSpan(pos + 4, 2));
                var tileLength = (int)BinaryPrimitives.ReadUInt32BigEndian(_data.AsSpan(pos + 6, 4));
                if (length < 10 || sotStart + tileLength > _data.Length)
                    throw new InvalidDataException("GRIB: invalid JPEG 2000 tile-part length.");
                var bodyEnd = sotStart + tileLength;
                var p = sotStart + length;
                byte[]? sod = null;
                while (p + 2 <= bodyEnd)
                {
                    if (_data[p] != 0xFF) { p++; continue; }
                    var m = _data[p + 1];
                    p += 2;
                    if (m == 0x93)
                    {
                        sod = _data[p..bodyEnd];
                        break;
                    }
                    if (m == 0xD9 || p + 2 > bodyEnd) break;
                    var segLen = BinaryPrimitives.ReadUInt16BigEndian(_data.AsSpan(p, 2));
                    if (segLen < 2 || p + segLen > bodyEnd) break;
                    var seg = _data.AsSpan(p + 2, segLen - 2);
                    if (m == 0x52) ParseCod(seg);
                    else if (m == 0x5C) ParseQcd(seg);
                    p += segLen;
                }
                if (sod is null)
                    throw new InvalidDataException("GRIB: JPEG 2000 SOD marker is missing.");
                var (tx0, ty0, tx1, ty1) = TileBounds(tileIndex);
                tileParts.Add((tx0, ty0, tx1, ty1, sod));
                pos = bodyEnd;
            }
            if (tileParts.Count == 0)
                throw new InvalidDataException("GRIB: no JPEG 2000 tile parts found.");
        }

        private (int Tx0, int Ty0, int Tx1, int Ty1) TileBounds(int index)
        {
            var tilesX = CeilDiv(_xsiz - _xtosiz, _xtsiz);
            var tx = index % tilesX;
            var ty = index / tilesX;
            var tx0 = Math.Max(_xosiz, _xtosiz + tx * _xtsiz);
            var ty0 = Math.Max(_yosiz, _ytosiz + ty * _ytsiz);
            var tx1 = Math.Min(_xsiz, _xtosiz + (tx + 1) * _xtsiz);
            var ty1 = Math.Min(_ysiz, _ytosiz + (ty + 1) * _ytsiz);
            return (tx0, ty0, tx1, ty1);
        }

        private double[] DecodeTile(int tx0, int ty0, int tx1, int ty1)
        {
            var tw = tx1 - tx0;
            var th = ty1 - ty0;
            var xf = tx0 - _xtosiz;
            var yf = ty0 - _ytosiz;
            var levels = _decomp + 1;
            var bands = new List<Band>();
            var compW = CeilDiv(_xsiz, _xRsiz[0]);
            var compH = CeilDiv(_ysiz, _yRsiz[0]);
            var prevW = 0;
            var prevH = 0;
            for (var r = 0; r < levels; r++)
            {
                var resW = CeilDiv(compW, 1 << (_decomp - r));
                var resH = CeilDiv(compH, 1 << (_decomp - r));
                if (r == 0)
                {
                    bands.Add(new Band(0, 0, resW, resH, 0, _decomp, GetNumbps(0), _cbStyle));
                    prevW = resW;
                    prevH = resH;
                }
                else
                {
                    var detW = resW - prevW;
                    var detH = resH - prevH;
                    var o = 3 * (r - 1);
                    bands.Add(new Band(r, 1, detW, prevH, o + 1, _decomp, GetNumbps(o + 1), _cbStyle));
                    bands.Add(new Band(r, 2, prevW, detH, o + 2, _decomp, GetNumbps(o + 2), _cbStyle));
                    bands.Add(new Band(r, 3, detW, detH, o + 3, _decomp, GetNumbps(o + 3), _cbStyle));
                    prevW = resW;
                    prevH = resH;
                }
            }
            SetupBlocks(bands, xf, yf);
            ParsePackets(bands);
            foreach (var band in bands)
            {
                foreach (var p in band.Precincts)
                    foreach (var block in p.Blocks.Values)
                        block.Decode();
                band.Assemble();
            }
            var low = bands[0].Coeffs;
            var lowW = bands[0].Width;
            var lowH = bands[0].Height;
            for (var r = 1; r < levels; r++)
            {
                var hl = bands[3 * r - 2];
                var lh = bands[3 * r - 1];
                var hh = bands[3 * r];
                var w = lowW + hl.Width;
                var h = lowH + lh.Height;
                var next = new double[w * h];
                for (var y = 0; y < lowH; y++)
                    Array.Copy(low, y * lowW, next, y * w, lowW);
                for (var y = 0; y < hl.Height; y++)
                    Array.Copy(hl.Coeffs, y * hl.Width, next, y * w + lowW, hl.Width);
                for (var y = 0; y < lh.Height; y++)
                    Array.Copy(lh.Coeffs, y * lh.Width, next, (lowH + y) * w, lh.Width);
                for (var y = 0; y < hh.Height; y++)
                    Array.Copy(hh.Coeffs, y * hh.Width, next, (lowH + y) * w + lowW, hh.Width);
                low = Inverse2D(next, w, h, lowW, lowH, _transform == 1);
                lowW = w;
                lowH = h;
            }
            var shift = (_bitDepth[0] & 0x80) == 0 ? 1 << (_bitDepth[0] - 1) : 0;
            var result = new double[tw * th];
            for (var y = 0; y < th; y++)
                for (var x = 0; x < Math.Min(tw, lowW); x++)
                    result[y * tw + x] = low[y * lowW + x] + shift;
            return result;
        }

        private void SetupBlocks(List<Band> bands, int xf, int yf)
        {
            var cbW = 1 << (_cbWidthExp + 2);
            var cbH = 1 << (_cbHeightExp + 2);
            var pW = 1 << _precinctWidthExp;
            var pH = 1 << _precinctHeightExp;
            foreach (var band in bands)
            {
                var div = band.Div * _xRsiz[0];
                var divY = band.Div * _yRsiz[0];
                var x0 = CeilDiv(xf, div);
                var y0 = CeilDiv(yf, divY);
                var x1 = x0 + band.Width;
                var y1 = y0 + band.Height;
                var blockOriginX = (x0 / cbW) * cbW;
                var blockOriginY = (y0 / cbH) * cbH;
                var cols = CeilDiv(x1 - blockOriginX, cbW);
                var rows = CeilDiv(y1 - blockOriginY, cbH);
                var precincts = new Dictionary<(int, int), Precinct>();
                for (var by = 0; by < rows; by++)
                    for (var bx = 0; bx < cols; bx++)
                    {
                        var absoluteX = blockOriginX + bx * cbW;
                        var absoluteY = blockOriginY + by * cbH;
                        var block = new CodeBlock(
                            Math.Min(cbW, x1 - absoluteX), Math.Min(cbH, y1 - absoluteY),
                            absoluteX - x0, absoluteY - y0, band.Orientation, band.Numbps, _cbStyle);
                        var key = (absoluteX / pW, absoluteY / pH);
                        if (!precincts.TryGetValue(key, out var precinct))
                        {
                            precinct = new Precinct(key.Item1, key.Item2, cbW, cbH, cols, rows);
                            precincts[key] = precinct;
                            band.Precincts.Add(precinct);
                        }
                        precinct.Add(bx, by, block);
                    }
                band.Precincts.Sort((a, b) => a.Py != b.Py ? a.Py.CompareTo(b.Py) : a.Px.CompareTo(b.Px));
            }
        }

        private int GetNumbps(int bandIndex)
        {
            int exp, mant;
            if (_qStyle == 0)
            {
                exp = _qSteps[Math.Min(bandIndex, _qSteps.Count - 1)].Exp;
                mant = 0;
            }
            else
            {
                var entry = _qStyle == 1 ? _qSteps[0] : _qSteps[Math.Min(bandIndex, _qSteps.Count - 1)];
                var drop = _qStyle == 1 ? (bandIndex == 0 ? 0 : (bandIndex - 1) / 3) : 0;
                exp = Math.Max(0, entry.Exp - drop);
                mant = entry.Mantissa;
            }
            return _qGuard + exp - (mant != 0 ? 1 : 0) - 1;
        }

        private void ParsePackets(List<Band> bands)
        {
            if (_progression is 1 or 4)
                throw new InvalidDataException("GRIB: unsupported JPEG 2000 progression order.");
            var reader = new PacketBitReader(_tileData);
            for (var layer = 0; layer < _layers; layer++)
                for (var r = 0; r <= _decomp; r++)
                {
                    if (reader.Pos >= _tileData.Length)
                        return;
                    var present = reader.ReadBit();
                    if (present == 0)
                        continue; // empty packet
                    foreach (var band in bands)
                        if (band.Resolution == r)
                            foreach (var precinct in band.Precincts)
                                precinct.ReadHeader(reader, layer);
                    reader.Align();
                    foreach (var band in bands)
                        if (band.Resolution == r)
                            foreach (var precinct in band.Precincts)
                                precinct.ReadData(_tileData, ref reader.Pos);
                }
        }

        private static int CeilDiv(int a, int b) => (a + b - 1) / b;

        private static double[] Inverse2D(double[] data, int width, int height, int lowX, int lowY, bool reversible)
        {
            var intermediate = new double[width * height];
            for (var y = 0; y < height; y++)
            {
                // Horizontal pass: low-pass columns at even indices, high-pass at odd.
                var row = new double[width];
                for (var x = 0; x < lowX; x++)
                    row[2 * x] = data[y * width + x];
                for (var x = lowX; x < width; x++)
                    row[2 * (x - lowX) + 1] = data[y * width + x];
                Array.Copy(Inverse1D(row, reversible), 0, intermediate, y * width, width);
            }
            var output = new double[width * height];
            for (var x = 0; x < width; x++)
            {
                // Vertical pass: low-pass rows at even indices, high-pass at odd.
                var col = new double[height];
                for (var y = 0; y < lowY; y++)
                    col[2 * y] = intermediate[y * width + x];
                for (var y = lowY; y < height; y++)
                    col[2 * (y - lowY) + 1] = intermediate[y * width + x];
                var inv = Inverse1D(col, reversible);
                for (var y = 0; y < height; y++)
                    output[y * width + x] = inv[y];
            }
            return output;
        }

        private static double[] Inverse1D(double[] signal, bool reversible)
        {
            var n = signal.Length;
            var output = new double[n];
            if (n == 1)
            {
                output[0] = signal[0];
                return output;
            }
            var m = (n + 1) / 2;
            var o = n / 2;
            var even = new double[m];
            var odd = new double[o];
            for (var i = 0; i < m; i++) even[i] = signal[2 * i];
            for (var i = 0; i < o; i++) odd[i] = signal[2 * i + 1];
            if (reversible)
            {
                for (var i = 0; i < m; i++)
                {
                    var left = i == 0 ? odd[0] : odd[i - 1];
                    var right = i >= o ? odd[o - 1] : odd[i];
                    even[i] -= Math.Floor((left + right + 2) / 4);
                }
                for (var i = 0; i < o; i++)
                {
                    var right = i + 1 < m ? even[i + 1] : even[m - 1];
                    odd[i] += Math.Floor((even[i] + right) / 2);
                }
                for (var i = 0; i < m; i++) output[2 * i] = even[i];
                for (var i = 0; i < o; i++) output[2 * i + 1] = odd[i];
            }
            else
            {
                const double k = 1.230174104914001;
                for (var i = 0; i < m; i++) even[i] *= k;
                for (var i = 0; i < o; i++) odd[i] *= 2 / k;
                Lift97(even, odd, -0.443506852043971);
                Lift97(odd, even, -0.882911075530934);
                Lift97(even, odd, 0.052980118572961);
                Lift97(odd, even, 1.586134342059924);
                for (var i = 0; i < m; i++) output[2 * i] = even[i];
                for (var i = 0; i < o; i++) output[2 * i + 1] = odd[i];
            }
            return output;
        }

        private static void Lift97(double[] a, double[] b, double coeff)
        {
            for (var i = 0; i < a.Length; i++)
            {
                var left = i == 0 ? b[0] : b[i - 1];
                var right = i >= b.Length ? b[b.Length - 1] : b[i];
                a[i] += coeff * (left + right);
            }
        }
    }

    internal sealed class Band
    {
        public readonly int Resolution, Orientation, Width, Height, Index, Div, Numbps, Style;
        public readonly List<Precinct> Precincts = [];
        public double[] Coeffs = [];

        public Band(int resolution, int orientation, int width, int height, int index, int decomp, int numbps, int style)
        {
            Resolution = resolution;
            Orientation = orientation;
            Width = width;
            Height = height;
            Index = index;
            Div = resolution == 0 ? 1 << decomp : 1 << (decomp - resolution);
            Numbps = numbps;
            Style = style;
        }

        public void Assemble()
        {
            Coeffs = new double[Width * Height];
            foreach (var p in Precincts)
                foreach (var block in p.Blocks.Values)
                    for (var y = 0; y < block.Height; y++)
                        for (var x = 0; x < block.Width; x++)
                        {
                            var gx = block.BandX + x;
                            var gy = block.BandY + y;
                            if (gx >= 0 && gx < Width && gy >= 0 && gy < Height)
                                Coeffs[gy * Width + gx] = block.Coeffs[y * block.Width + x];
                        }
        }
    }

    internal sealed class Precinct
    {
        public readonly int Px, Py;
        private int _minBx, _minBy, _cols, _rows;
        private TagTree? _inclusion;
        private TagTree? _zeroBits;
        public readonly Dictionary<(int, int), CodeBlock> Blocks = [];

        public Precinct(int px, int py, int cbWidth, int cbHeight, int gridCols, int gridRows)
        {
            Px = px;
            Py = py;
        }

        public void Add(int bx, int by, CodeBlock block) => Blocks[(bx, by)] = block;

        private void InitTrees()
        {
            if (_inclusion is not null)
                return;
            _minBx = int.MaxValue;
            _minBy = int.MaxValue;
            var maxBx = 0;
            var maxBy = 0;
            foreach (var (bx, by) in Blocks.Keys)
            {
                _minBx = Math.Min(_minBx, bx);
                _minBy = Math.Min(_minBy, by);
                maxBx = Math.Max(maxBx, bx);
                maxBy = Math.Max(maxBy, by);
            }
            _cols = maxBx - _minBx + 1;
            _rows = maxBy - _minBy + 1;
            _inclusion = new TagTree(_cols, _rows);
            _zeroBits = new TagTree(_cols, _rows);
        }

        public void ReadHeader(PacketBitReader reader, int layer)
        {
            InitTrees();
            for (var by = 0; by < _rows; by++)
                for (var bx = 0; bx < _cols; bx++)
                {
                    if (!Blocks.TryGetValue((bx + _minBx, by + _minBy), out var block))
                        continue;
                    var contributes = block.Included
                        ? reader.ReadBit() == 1
                        : _inclusion!.Read(bx, by, (uint)(layer + 1), reader) is not null;
                    if (!contributes)
                        continue;
                    if (!block.Included)
                    {
                        block.Included = true;
                        block.ZeroBitPlanes = (int)(_zeroBits!.Read(bx, by, 293, reader) ??
                            throw new InvalidDataException("GRIB: invalid JPEG 2000 zero bit-plane tag tree."));
                    }
                    var numPasses = ReadNumPasses(reader);
                    var beforeLblock = reader.Pos;
                    while (reader.ReadBit() == 1)
                        block.Lblock++;
                    var lengthBits = block.Lblock + BitOperations.Log2((uint)numPasses);
                    var segLen = (int)reader.ReadBits(lengthBits);

                    block.Contributions.Add((segLen, numPasses));
                    block.NumPasses += numPasses;
                }
        }

        public void ReadData(byte[] data, ref int pos)
        {
            foreach (var block in Blocks.Values)
                foreach (var (length, _) in block.Contributions)
                {
                    if (pos + length > data.Length)
                        throw new InvalidDataException("GRIB: truncated JPEG 2000 code-block data.");
                    block.Segment.AddRange(data.AsSpan(pos, length).ToArray());
                    pos += length;
                }
            foreach (var block in Blocks.Values)
                block.Contributions.Clear();
        }

        private static int ReadNumPasses(PacketBitReader reader)
        {
            var bits = new List<int>();
            int RB() { var b = reader.ReadBit(); bits.Add(b); return b; }
            int R(int n) { int v = 0; for (var i = 0; i < n; i++) v = (v << 1) | RB(); return v; }
            int result;
            if (RB() == 0) result = 1;
            else if (RB() == 0) result = 2;
            else
            {
                var n = R(2);
                if (n != 3) result = 3 + n;
                else
                {
                    n = R(5);
                    result = n != 31 ? 6 + n : 37 + R(7);
                }
            }
            return result;
        }
    }

    internal sealed class CodeBlock
    {
        public readonly int Width, Height, BandX, BandY, Orientation, Numbps, Style;
        public bool Included;
        public int ZeroBitPlanes, NumPasses;
        public int Lblock = 3; // ISO B.10.7.4: Lblock starts at 3
        public readonly List<(int Length, int Passes)> Contributions = [];
        public readonly List<byte> Segment = [];
        public double[] Coeffs = [];

        public CodeBlock(int width, int height, int bandX, int bandY, int orientation, int numbps, int style)
        {
            Width = width;
            Height = height;
            BandX = bandX;
            BandY = bandY;
            Orientation = orientation;
            Numbps = numbps;
            Style = style;
        }

        public void Decode()
        {
            Coeffs = new double[Width * Height];
            if (!Included || NumPasses == 0 || Segment.Count == 0)
                return;
            Tier1.Decode(Segment.ToArray(), this);
        }
    }

    internal sealed class TagTree
    {
        private readonly int _width, _height;
        private readonly List<(uint Value, uint Low)> _nodes = [];
        private readonly List<int> _levelOffsets = [];

        public TagTree(int width, int height)
        {
            _width = Math.Max(1, width);
            _height = Math.Max(1, height);
            var w = _width;
            var h = _height;
            while (true)
            {
                _levelOffsets.Add(_nodes.Count);
                for (var i = 0; i < w * h; i++)
                    _nodes.Add((uint.MaxValue, 0));
                if (w == 1 && h == 1)
                    break;
                w = (w + 1) / 2;
                h = (h + 1) / 2;
            }
        }

        public uint? Read(int x, int y, uint threshold, PacketBitReader reader)
        {
            uint low = 0;
            var leaf = 0;
            for (var level = _levelOffsets.Count - 1; level >= 0; level--)
            {
                var cols = (_width + (1 << level) - 1) >> level;
                var rows = (_height + (1 << level) - 1) >> level;
                var index = _levelOffsets[level] + (y >> level) * cols + (x >> level);
                var node = _nodes[index];
                low = Math.Max(low, node.Low);
                while (low < threshold && low < node.Value)
                {
                    if (reader.ReadBit() == 1)
                        node.Value = low;
                    else
                        low++;
                }
                _nodes[index] = (node.Value, low);
                if (level == 0)
                    leaf = index;
            }
            var value = _nodes[leaf].Value;
            return value < threshold ? value : null;
        }
    }

    internal sealed class PacketBitReader
    {
        private readonly byte[] _data;
        public int Pos;
        private int _current;
        private int _bitsLeft;
        private bool _prevWasFF;

        public PacketBitReader(byte[] data) => _data = data;

        public int ReadBit()
        {
            if (_bitsLeft == 0)
            {
                if (Pos >= _data.Length)
                    throw new InvalidDataException("GRIB: truncated JPEG 2000 packet header.");
                _current = _data[Pos++];
                _bitsLeft = _prevWasFF ? 7 : 8;
                _prevWasFF = _current == 0xFF;
            }
            _bitsLeft--;
            return (_current >> _bitsLeft) & 1;
        }

        public uint ReadBits(int count)
        {
            uint value = 0;
            for (var i = 0; i < count; i++)
                value = (value << 1) | (uint)ReadBit();
            return value;
        }

        public void Align()
        {
            if (_current == 0xFF && Pos < _data.Length)
                Pos++; // consume the stuffed byte following a 0xFF header byte
            _bitsLeft = 0;
            _prevWasFF = false;
        }
    }

    /// <summary>EBCOT tier-1 MQ arithmetic decoder (ISO/IEC 15444-1 Annex C).</summary>
    internal sealed class MqDecoder
    {
        private static readonly (ushort Qe, byte NextMps, byte NextLps)[] Table =
        [
            (0x5601, 1, 1), (0x3401, 2, 6), (0x1801, 3, 9), (0x0ac1, 4, 12),
            (0x0521, 5, 29), (0x0221, 38, 33), (0x5601, 7, 6), (0x5401, 8, 14),
            (0x4801, 9, 14), (0x3801, 10, 14), (0x3001, 11, 17), (0x2401, 12, 18),
            (0x1c01, 13, 20), (0x1601, 29, 21), (0x5601, 15, 14), (0x5401, 16, 14),
            (0x5101, 17, 15), (0x4801, 18, 16), (0x3801, 19, 17), (0x3401, 20, 18),
            (0x3001, 21, 19), (0x2801, 22, 19), (0x2401, 23, 20), (0x2201, 24, 21),
            (0x1c01, 25, 22), (0x1801, 26, 23), (0x1601, 27, 24), (0x1401, 28, 25),
            (0x1201, 29, 26), (0x1101, 30, 27), (0x0ac1, 31, 28), (0x09c1, 32, 29),
            (0x08a1, 33, 30), (0x0521, 34, 31), (0x0441, 35, 32), (0x02a1, 36, 33),
            (0x0221, 37, 34), (0x0141, 38, 35), (0x0111, 39, 36), (0x0085, 40, 37),
            (0x0049, 41, 38), (0x0025, 42, 39), (0x0015, 43, 40), (0x0009, 44, 41),
            (0x0005, 45, 42), (0x0001, 45, 43), (0x5601, 46, 46),
        ];
        private static readonly uint[] States = BuildStates();
        private readonly byte[] _data;
        private int _pos, _ct;
        private uint _c, _a;

        public MqDecoder(byte[] data)
        {
            _data = data;
            _c = (uint)Byte(0) << 16;
            Bytein();
            _c <<= 7;
            _ct -= 7;
            _a = 0x8000;
        }

        private static uint[] BuildStates()
        {
            var states = new uint[256];
            for (var i = 0; i < Table.Length; i++)
            {
                var (qe, nm, nl) = Table[i];
                var sw = i is 0 or 6 or 14;
                for (var mps = 0; mps < 2; mps++)
                {
                    var lpsMps = sw ? 1 - mps : mps;
                    states[i * 2 + mps] = qe | (uint)(nm * 2 + mps) << 16 | (uint)(nl * 2 + lpsMps) << 24;
                }
            }
            return states;
        }

        private byte Byte(int pos) => pos >= 0 && pos < _data.Length ? _data[pos] : (byte)0xFF;

        private void Bytein()
        {
            if (Byte(_pos) == 0xFF)
            {
                if (Byte(_pos + 1) > 0x8F)
                {
                    unchecked { _c += 0xFF00u; }
                    _ct = 8;
                }
                else
                {
                    _pos++;
                    unchecked { _c += (uint)Byte(_pos) << 9; }
                    _ct = 7;
                }
            }
            else
            {
                _pos++;
                unchecked { _c += (uint)Byte(_pos) << 8; }
                _ct = 8;
            }
        }

        private void Renorm()
        {
            var shift = BitOperations.LeadingZeroCount(_a) - 16;
            if (_ct >= shift)
            {
                _a <<= (int)shift;
                _c <<= (int)shift;
                _ct -= (int)shift;
                return;
            }
            do
            {
                if (_ct == 0)
                    Bytein();
                _a <<= 1;
                _c <<= 1;
                _ct--;
            } while ((_a & 0x8000) == 0);
        }

        public byte Decode(ref byte state)
        {
            var st = States[state];
            var qe = st & 0xFFFF;
            var mps = (byte)(state & 1);
            var nextMps = (byte)((st >> 16) & 0xFF);
            var nextLps = (byte)((st >> 24) & 0xFF);
            _a -= qe;
            if ((_c >> 16) < qe)
            {
                byte d;
                if (_a < qe)
                {
                    state = nextMps;
                    d = mps;
                }
                else
                {
                    state = nextLps;
                    d = (byte)(1 - mps);
                }
                _a = qe;
                Renorm();
                return d;
            }
            unchecked { _c -= qe << 16; }
            if ((_a & 0x8000) == 0)
            {
                byte d;
                if (_a < qe)
                {
                    state = nextLps;
                    d = (byte)(1 - mps);
                }
                else
                {
                    state = nextMps;
                    d = mps;
                }
                Renorm();
                return d;
            }
            return mps;
        }
    }

    internal sealed class RawDecoder
    {
        private readonly byte[] _data;
        private int _pos, _ct;
        private byte _c;

        public RawDecoder(byte[] data) => _data = data;

        public byte Decode()
        {
            if (_ct == 0)
            {
                if (_c == 0xFF)
                {
                    if (_pos >= _data.Length || _data[_pos] > 0x8F)
                        return 1;
                }
                else
                {
                    _c = _pos < _data.Length ? _data[_pos++] : (byte)0xFF;
                }
                _ct = 8;
                if (_c == 0xFF)
                    return 1;
            }
            _ct--;
            return (byte)((_c >> _ct) & 1);
        }
    }

    /// <summary>EBCOT tier-1 code-block decoder (ISO/IEC 15444-1 Annex D).</summary>
    internal static class Tier1
    {
        private const ushort NbN = 1 << 0, NbS = 1 << 1, NbW = 1 << 2, NbE = 1 << 3;
        private const ushort NbNw = 1 << 4, NbNe = 1 << 5, NbSw = 1 << 6, NbSe = 1 << 7;
        private const ushort Sig = 1 << 8, Visited = 1 << 9, Negative = 1 << 10, Refined = 1 << 11;
        private const ushort NegN = 1 << 12, NegS = 1 << 13, NegW = 1 << 14, NegE = 1 << 15;

        private static readonly byte[] ZcLlLh = BuildZcTable(false, false);
        private static readonly byte[] ZcHl = BuildZcTable(true, false);
        private static readonly byte[] ZcHh = BuildZcTable(false, true);
        private static readonly byte[] SignTable = BuildSignTable();

        public static void Decode(byte[] segment, CodeBlock block)
        {
            var w = block.Width;
            var h = block.Height;
            var stripeLen = 4 * (w + 2);
            var state = new ushort[stripeLen * (CeilDiv(h, 4) + 2)];
            var coeffs = new int[w * h];
            var contexts = new byte[19];
            contexts[0] = 8; // ZC context 0 initial state (row 4, mps 0)
            contexts[17] = 6; // RUN context state row 3
            contexts[18] = 92; // UNI context state row 46

            var table = block.Orientation switch
            {
                1 => ZcHl,
                3 => ZcHh,
                _ => ZcLlLh,
            };
            var top = Math.Min(30, block.Numbps - block.ZeroBitPlanes);
            if (top < 1)
                return;
            var mq = new MqDecoder(segment);
            var raw = new RawDecoder(segment);
            var vcausal = (block.Style & 0x10) != 0;
            var reset = (block.Style & 0x40) != 0;
            var bypass = (block.Style & 0x02) != 0;
            var segsym = (block.Style & 0x08) != 0;
            var passType = 2; // cleanup first
            var bpno = top;
            var rawFrom = bypass ? top - 4 : -1;
            var remainingPasses = block.NumPasses;
            var passInMultiple = 0;
            while (remainingPasses > 0 && bpno >= 1)
            {
                var useRaw = bypass && passType != 2 && bpno <= rawFrom;
                if (passType == 0)
                {
                    if (useRaw) SigPropRaw(raw, state, coeffs, w, h, stripeLen, vcausal, table, bpno);
                    else SigPropMq(mq, contexts, state, coeffs, w, h, stripeLen, vcausal, table, bpno);
                }
                else if (passType == 1)
                {
                    if (useRaw) MagRefRaw(raw, state, coeffs, w, h, stripeLen, vcausal, bpno);
                    else MagRefMq(mq, contexts, state, coeffs, w, h, stripeLen, vcausal, bpno);
                }
                else
                {
                    CleanupMq(mq, contexts, state, coeffs, w, h, stripeLen, vcausal, table, bpno);
                    if (segsym)
                        for (var k = 0; k < 4; k++)
                            mq.Decode(ref contexts[18]);
                }
                if (reset && !useRaw)
                    contexts = [8, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 6, 92];
                remainingPasses--;
                passInMultiple++;
                passType = (passType + 1) % 3;
                if (passType == 0)
                    bpno--;
            }
            for (var i = 0; i < coeffs.Length; i++)
                block.Coeffs[i] = coeffs[i] / 2;
        }

        private static int Pad(int x, int y, int stripeLen) =>
            (y / 4 + 1) * stripeLen + (x + 1) * 4 + y % 4;

        private static void MarkSignificant(ushort[] state, int p, int r, int stripeLen, bool negative)
        {
            var n = r == 0 ? p - stripeLen + 3 : p - 1;
            var s = r == 3 ? p + stripeLen - 3 : p + 1;
            ushort sign(ushort bit) => negative ? bit : (ushort)0;
            state[p] |= (ushort)(Sig | sign(Negative));
            state[n - 4] |= NbSe;
            state[n] |= (ushort)(NbS | sign(NegS));
            state[n + 4] |= NbSw;
            state[p - 4] |= (ushort)(NbE | sign(NegE));
            state[p + 4] |= (ushort)(NbW | sign(NegW));
            state[s - 4] |= NbNe;
            state[s] |= (ushort)(NbN | sign(NegN));
            state[s + 4] |= NbNw;
        }

        private static void BecomeSignificant(ushort[] state, int[] coeffs, int p, int i, int r,
            int stripeLen, int bpno, bool negative, ref int topSign)
        {
            MarkSignificant(state, p, r, stripeLen, negative);
            coeffs[i] = negative ? -(1 << bpno) - (1 << (bpno - 1)) :
                (1 << bpno) + (1 << (bpno - 1));
            topSign = negative ? -1 : 1;
        }

        private static byte SignContext(ushort word)
        {
            var key = (byte)((word & (NbN | NbS | NbW | NbE)) | ((word >> 8) & 0xF0));
            return (byte)(SignTable[key] & 0x7F);
        }

        private static byte SignXor(ushort word)
        {
            var key = (byte)((word & (NbN | NbS | NbW | NbE)) | ((word >> 8) & 0xF0));
            return (byte)(SignTable[key] >> 7);
        }

        private static byte RefinementContext(ushort word) =>
            (word & Refined) != 0 ? (byte)16 : (byte)(14 + (((byte)(word & 0xFF)) != 0 ? 1 : 0));

        private static void ZeroCode(MqDecoder mq, byte[] cx, byte[] table, ushort word,
            ushort[] state, int[] coeffs, int p, int i, int r, int stripeLen, int bpno)
        {
            var ctx = (byte)(table[word & 0xFF]);
            if (mq.Decode(ref cx[ctx]) == 1)
            {
                var signCtx = SignContext(word);
                var negative = (mq.Decode(ref cx[signCtx]) ^ SignXor(word)) == 1;
                var dummy = 0;
                BecomeSignificant(state, coeffs, p, i, r, stripeLen, bpno, negative, ref dummy);
            }
        }

        private static ulong ColumnWord(ushort[] state, int p) =>
            (ulong)state[p] | (ulong)state[p + 1] << 16 | (ulong)state[p + 2] << 32 | (ulong)state[p + 3] << 48;

        private static readonly ulong EachRowSig = 0x0001_0001_0001_0001UL * (Sig | Visited);
        private static readonly ulong ColumnNeighbors = 0x0001_0001_0001_0001UL * 0xFF;
        private static readonly ulong ColumnNeighborsVc = ColumnNeighbors & ~((ulong)(NbS | NbSw | NbSe) << 48);

        private static void SigPropMq(MqDecoder mq, byte[] cx, ushort[] state, int[] coeffs,
            int w, int h, int stripeLen, bool vcausal, byte[] table, int bpno)
        {
            var fullStripes = h / 4;
            var lastRows = h % 4;
            for (var k = 0; k <= fullStripes; k++)
            {
                var rows = k == fullStripes ? lastRows : 4;
                var colMask = vcausal ? ColumnNeighborsVc : ColumnNeighbors;
                for (var x = 0; x < w; x++)
                {
                    var p = (k + 1) * stripeLen + (x + 1) * 4;
                    if (k < fullStripes && (ColumnWord(state, p) & colMask) == 0)
                        continue;
                    for (var r = 0; r < rows; r++)
                    {
                        var q = p + r;
                        var word = state[q];
                        if ((word & Sig) != 0)
                            continue;
                        var hide = vcausal && r == 3;
                        var visible = hide ? (ushort)(word & ~((ushort)(NbS | NbSw | NbSe))) : word;
                        if ((visible & 0xFF) == 0)
                            continue;
                        ZeroCode(mq, cx, table, visible, state, coeffs, q, (4 * k + r) * w + x,
                            r, stripeLen, bpno);
                        state[q] |= Visited;
                    }
                }
            }
        }

        private static void MagRefMq(MqDecoder mq, byte[] cx, ushort[] state, int[] coeffs,
            int w, int h, int stripeLen, bool vcausal, int bpno)
        {
            var fullStripes = h / 4;
            var lastRows = h % 4;
            var eachRowSig = 0x0001_0001_0001_0001UL * Sig;
            for (var k = 0; k <= fullStripes; k++)
            {
                var rows = k == fullStripes ? lastRows : 4;
                for (var x = 0; x < w; x++)
                {
                    var p = (k + 1) * stripeLen + (x + 1) * 4;
                    if (k < fullStripes && (ColumnWord(state, p) & eachRowSig) == 0)
                        continue;
                    for (var r = 0; r < rows; r++)
                    {
                        var q = p + r;
                        var word = state[q];
                        if ((word & (Sig | Visited)) != Sig)
                            continue;
                        var hide = vcausal && r == 3;
                        var visible = hide ? (ushort)(word & ~((ushort)(NbS | NbSw | NbSe))) : word;
                        var ctx = RefinementContext(visible);
                        var bit = mq.Decode(ref cx[ctx]);
                        var poshalf = 1 << (bpno - 1);
                        var delta = bit == 1 ? poshalf : -poshalf;
                        if ((word & Negative) != 0)
                            coeffs[(4 * k + r) * w + x] -= delta;
                        else
                            coeffs[(4 * k + r) * w + x] += delta;
                        state[q] |= Refined;
                    }
                }
            }
        }

        private static void CleanupMq(MqDecoder mq, byte[] cx, ushort[] state, int[] coeffs,
            int w, int h, int stripeLen, bool vcausal, byte[] table, int bpno)
        {
            var fullStripes = h / 4;
            var lastRows = h % 4;
            var runBits = EachRowSig | (vcausal ? ColumnNeighborsVc : ColumnNeighbors);
            for (var k = 0; k <= fullStripes; k++)
            {
                var rows = k == fullStripes ? lastRows : 4;
                for (var x = 0; x < w; x++)
                {
                    var p = (k + 1) * stripeLen + (x + 1) * 4;
                    var first = 0;
                    if (k < fullStripes && (ColumnWord(state, p) & runBits) == 0)
                    {
                        if (mq.Decode(ref cx[17]) == 0)
                            continue;
                        var hi = mq.Decode(ref cx[18]);
                        var lo = mq.Decode(ref cx[18]);
                        var run = (hi << 1) | lo;
                        var word = visible(state[p + run], vcausal && run == 3);
                        var negative = (mq.Decode(ref cx[SignContext(word)]) ^ SignXor(word)) == 1;
                        var dummy = 0;
                        BecomeSignificant(state, coeffs, p + run, (4 * k + run) * w + x,
                            run, stripeLen, bpno, negative, ref dummy);
                        first = run + 1;
                    }
                    for (var r = first; r < rows; r++)
                    {
                        var q = p + r;
                        var word = state[q];
                        if ((word & (Sig | Visited)) != 0)
                        {
                            state[q] = (ushort)(word & ~Visited);
                            continue;
                        }
                        var hide = vcausal && r == 3;
                        var vis = hide ? (ushort)(word & ~((ushort)(NbS | NbSw | NbSe))) : word;
                        ZeroCode(mq, cx, table, vis, state, coeffs, q, (4 * k + r) * w + x,
                            r, stripeLen, bpno);
                    }
                }
            }
        }

        private static ushort visible(ushort word, bool hide) =>
            hide ? (ushort)(word & ~((ushort)(NbS | NbSw | NbSe))) : word;

        private static void SigPropRaw(RawDecoder raw, ushort[] state, int[] coeffs,
            int w, int h, int stripeLen, bool vcausal, byte[] table, int bpno)
        {
            for (var y = 0; y < h; y++)
            {
                var hide = vcausal && y % 4 == 3;
                for (var x = 0; x < w; x++)
                {
                    var p = Pad(x, y, stripeLen);
                    var word = state[p];
                    if ((word & Sig) != 0)
                        continue;
                    var visible = hide ? (ushort)(word & ~((ushort)(NbS | NbSw | NbSe))) : word;
                    if ((visible & 0xFF) == 0)
                        continue;
                    if (raw.Decode() == 1)
                    {
                        var negative = (raw.Decode() ^ SignXor(visible)) == 1;
                        var dummy = 0;
                        BecomeSignificant(state, coeffs, p, y * w + x, y % 4, stripeLen, bpno, negative, ref dummy);
                    }
                    state[p] |= Visited;
                }
            }
        }

        private static void MagRefRaw(RawDecoder raw, ushort[] state, int[] coeffs,
            int w, int h, int stripeLen, bool vcausal, int bpno)
        {
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    var p = Pad(x, y, stripeLen);
                    var word = state[p];
                    if ((word & (Sig | Visited)) != Sig)
                        continue;
                    var bit = raw.Decode();
                    var delta = bit == 1 ? (1 << (bpno - 1)) : -(1 << (bpno - 1));
                    if ((word & Negative) != 0)
                        coeffs[y * w + x] -= delta;
                    else
                        coeffs[y * w + x] += delta;
                    state[p] |= Refined;
                }
        }

        private static byte[] BuildZcTable(bool swapHV, bool hh)
        {
            var table = new byte[256];
            for (var mask = 0; mask < 256; mask++)
            {
                var h = ((mask & NbW) != 0 ? 1 : 0) + ((mask & NbE) != 0 ? 1 : 0);
                var v = ((mask & NbN) != 0 ? 1 : 0) + ((mask & NbS) != 0 ? 1 : 0);
                var d = ((mask & NbNw) != 0 ? 1 : 0) + ((mask & NbNe) != 0 ? 1 : 0) +
                        ((mask & NbSw) != 0 ? 1 : 0) + ((mask & NbSe) != 0 ? 1 : 0);
                if (swapHV) (h, v) = (v, h);
                table[mask] = hh ? ZcLabelHh(h + v, d) : ZcLabel(h, v, d);
            }
            return table;
        }

        private static byte ZcLabel(int h, int v, int d) => (h, v, d) switch
        {
            (2, _, _) => 8,
            (1, >= 1, _) => 7,
            (1, 0, >= 1) => 6,
            (1, 0, 0) => 5,
            (0, 2, _) => 4,
            (0, 1, _) => 3,
            (0, 0, >= 2) => 2,
            (0, 0, 1) => 1,
            _ => 0,
        };

        private static byte ZcLabelHh(int hv, int d) => (d, hv) switch
        {
            ( >= 3, _) => 8,
            (2, >= 1) => 7,
            (2, _) => 6,
            (1, >= 2) => 5,
            (1, 1) => 4,
            (1, _) => 3,
            (0, >= 2) => 2,
            (0, 1) => 1,
            _ => 0,
        };

        private static byte[] BuildSignTable()
        {
            var table = new byte[256];
            int Clamp(int v) => v > 1 ? 1 : v < -1 ? -1 : v;
            for (var key = 0; key < 256; key++)
            {
                int Contrib(ushort sig)
                {
                    if ((key & sig) == 0) return 0;
                    return (key & (sig << 4)) != 0 ? -1 : 1;
                }
                var h = Clamp(Contrib(NbW) + Contrib(NbE));
                var v = Clamp(Contrib(NbN) + Contrib(NbS));
                var (label, xor) = (h, v) switch
                {
                    (1, 1) => (4, 0),
                    (1, 0) => (3, 0),
                    (1, -1) => (2, 0),
                    (0, 1) => (1, 0),
                    (0, 0) => (0, 0),
                    (0, -1) => (1, 1),
                    (-1, 1) => (2, 1),
                    (-1, 0) => (3, 1),
                    _ => (4, 1),
                };
                table[key] = (byte)(9 + label + (xor << 7));
            }
            return table;
        }

        private static int CeilDiv(int a, int b) => (a + b - 1) / b;
    }
}
