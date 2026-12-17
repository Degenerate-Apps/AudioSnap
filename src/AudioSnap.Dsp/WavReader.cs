using System.Buffers.Binary;

namespace AudioSnap.Dsp;

/// <summary>
/// Bounded local RIFF/WAVE decoder. Takes a caller-opened seekable stream; it never resolves paths or plays audio.
/// PCM 8/16/24/32 and IEEE float 32, including the standard extensible subtypes. Little-endian RIFF only.
/// </summary>
public sealed class WavReader : IDisposable
{
    public const long MaxFileBytes = 1024L * 1024 * 1024;
    private const int MaxChunks = 256;
    private static readonly Guid Pcm = new("00000001-0000-0010-8000-00aa00389b71");
    private static readonly Guid Float = new("00000003-0000-0010-8000-00aa00389b71");
    private readonly Stream stream;
    private readonly bool leaveOpen, floating;
    private readonly long dataOffset;
    private readonly int frameSize, sampleSize;
    private readonly byte[] scratch = new byte[16 * 1024];
    private bool disposed;
    public int SampleRate { get; }
    public int Channels { get; }
    public int BitsPerSample { get; }
    public long FrameCount { get; }
    public long FramePosition { get; private set; }
    public TimeSpan Duration => TimeSpan.FromSeconds(FrameCount / (double)SampleRate);

    private WavReader(Stream stream, bool leaveOpen, Header header)
    {
        this.stream = stream;
        this.leaveOpen = leaveOpen;
        SampleRate = header.SampleRate;
        Channels = header.Channels;
        BitsPerSample = header.Bits;
        floating = header.Floating;
        frameSize = header.FrameSize;
        sampleSize = BitsPerSample / 8;
        dataOffset = header.DataOffset;
        FrameCount = header.DataBytes / frameSize;
        stream.Position = dataOffset;
    }
    public static WavReader Open(Stream source, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.CanRead || !source.CanSeek) throw new ArgumentException("WAV decoding needs a readable, seekable local stream.", nameof(source));
        var header = Scan(source);
        return new(source, leaveOpen, header);
    }
    public void SeekFrame(long index)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (index < 0 || index > FrameCount) throw new ArgumentOutOfRangeException(nameof(index));
        stream.Position = dataOffset + (index * frameSize);
        FramePosition = index;
    }
    /// <summary>Write up to the supplied capacity; returns frames, not channel samples. Reads no bytes beyond the data chunk.</summary>
    public int ReadFrames(Span<float> samples)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (samples.Length % Channels != 0) throw new ArgumentException("Output space must hold whole frames.", nameof(samples));
        int requested = (int)Math.Min(samples.Length / Channels, FrameCount - FramePosition);
        int total = 0;
        while (total < requested)
        {
            int take = Math.Min(requested - total, scratch.Length / frameSize);
            var buffer = scratch.AsSpan(0, take * frameSize);
            stream.ReadExactly(buffer); // Bound already checked, but an external truncation is never mistaken for valid samples.
            var output = samples.Slice(total * Channels, take * Channels);
            for (int i = 0; i < output.Length; i++)
            {
                var bytes = buffer.Slice(i * sampleSize, sampleSize);
                output[i] = floating ? ReadFloat(bytes) : BitsPerSample switch
                {
                    8 => (bytes[0] - 128) / 128f,
                    16 => BinaryPrimitives.ReadInt16LittleEndian(bytes) / 32768f,
                    24 => Pcm24(bytes) / 8388608f,
                    32 => (float)(BinaryPrimitives.ReadInt32LittleEndian(bytes) / 2147483648d),
                    _ => throw new InvalidOperationException("Unsupported PCM width."),
                };
            }
            total += take;
            FramePosition += take;
        }
        return total;
    }
    private static int Pcm24(ReadOnlySpan<byte> bytes) => ((bytes[0] | (bytes[1] << 8) | (bytes[2] << 16)) << 8) >> 8;
    private static float ReadFloat(ReadOnlySpan<byte> bytes)
    {
        float value = BinaryPrimitives.ReadSingleLittleEndian(bytes);
        return float.IsFinite(value) ? Math.Clamp(value, -64, 64) : 0;
    }

    private readonly record struct Header(int SampleRate, int Channels, int Bits, int FrameSize, bool Floating, long DataOffset, long DataBytes);
    private static Header Scan(Stream source)
    {
        long start = source.Position;
        long size = source.Length - start;
        if (start < 0 || size is < 12 or > MaxFileBytes) throw new InvalidDataException("WAV is empty, truncated or over 1 GiB.");
        Span<byte> riff = stackalloc byte[12];
        source.ReadExactly(riff);
        if (!riff[..4].SequenceEqual("RIFF"u8) || !riff[8..].SequenceEqual("WAVE"u8)) throw new InvalidDataException("Expected little-endian RIFF/WAVE.");
        long declared = 8L + BinaryPrimitives.ReadUInt32LittleEndian(riff[4..8]);
        if (declared < 12 || declared > size) throw new InvalidDataException("WAV container size is invalid.");
        long end = start + declared;
        Header? format = null;
        long? dataOffset = null;
        long dataBytes = 0;
        Span<byte> chunk = stackalloc byte[8];
        Span<byte> fmt = stackalloc byte[256];
        for (int count = 0; source.Position < end; count++)
        {
            if (count >= MaxChunks || end - source.Position < 8) throw new InvalidDataException("WAV chunk table is invalid or oversized.");
            source.ReadExactly(chunk);
            var id = chunk[..4];
            long bytes = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
            long content = source.Position;
            long padded = bytes + (bytes & 1);
            if (padded > end - content) throw new InvalidDataException("WAV chunk exceeds its container.");
            if (id.SequenceEqual("fmt "u8))
            {
                if (format.HasValue || bytes is < 16 or > 256) throw new InvalidDataException("Duplicate or invalid WAV format chunk.");
                var view = fmt[..(int)bytes];
                source.ReadExactly(view);
                format = ParseFormat(view);
            }
            else if (id.SequenceEqual("data"u8))
            {
                if (!format.HasValue || dataOffset.HasValue || bytes % format.Value.FrameSize != 0)
                    throw new InvalidDataException("WAV must have one aligned data chunk after its format.");
                dataOffset = content;
                dataBytes = bytes;
            }
            source.Position = content + padded;
        }
        if (format is not { } header || dataOffset is not { } offset || dataBytes == 0)
            throw new InvalidDataException("WAV is missing its format or audio data.");
        return header with { DataOffset = offset, DataBytes = dataBytes };
    }
    private static Header ParseFormat(ReadOnlySpan<byte> f)
    {
        static int U16(ReadOnlySpan<byte> span, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(span[offset..]);
        static uint U32(ReadOnlySpan<byte> span, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(span[offset..]);
        int tag = U16(f, 0), channels = U16(f, 2), align = U16(f, 12), bits = U16(f, 14);
        uint rate = U32(f, 4), byteRate = U32(f, 8);
        if (channels is < 1 or > EqLimits.MaxChannels || rate is < EqLimits.MinSampleRate or > EqLimits.MaxSampleRate ||
            bits is not (8 or 16 or 24 or 32) || align != channels * (bits / 8) || byteRate != rate * align)
            throw new InvalidDataException("WAV channel, rate, width, alignment or byte rate is invalid.");
        if (tag == 0xfffe)
        {
            if (f.Length < 40 || U16(f, 16) < 22 || U16(f, 16) > f.Length - 18)
                throw new InvalidDataException("Invalid extensible WAV format.");
            var type = new Guid(f[24..40]);
            tag = type == Pcm ? 1 : type == Float ? 3 : 0;
            int validBits = U16(f, 18);
            if (validBits < 1 || validBits > bits || (tag == 3 && validBits != bits))
                throw new InvalidDataException("Invalid extensible WAV precision.");
        }
        if (tag is not (1 or 3) || (tag == 3 && bits != 32)) throw new InvalidDataException("Only PCM and 32-bit float WAV are supported.");
        return new((int)rate, channels, bits, align, tag == 3, 0, 0);
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (!leaveOpen) stream.Dispose();
    }
}
