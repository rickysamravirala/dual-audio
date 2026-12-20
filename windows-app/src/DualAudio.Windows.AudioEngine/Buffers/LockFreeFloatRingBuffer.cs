namespace DualAudio.Windows.AudioEngine.Buffers;

/// <summary>
/// Single-producer/single-consumer lock-free ring buffer of float samples.
/// Capacity is rounded up to a power of two for mask indexing.
/// The implementation intentionally uses no locks/allocations on the hot path.
/// </summary>
public sealed class LockFreeFloatRingBuffer
{
    private readonly float[] _buffer;
    private readonly int _mask;
    private long _writeIndex; // monotonically increasing; producer-owned
    private long _readIndex;  // monotonically increasing; consumer-owned

    public LockFreeFloatRingBuffer(int capacitySamples)
    {
        if (capacitySamples <= 0) throw new ArgumentOutOfRangeException(nameof(capacitySamples));
        int capacity = RoundUpPowerOfTwo(capacitySamples);
        _buffer = new float[capacity];
        _mask = capacity - 1;
    }

    public int Capacity => _buffer.Length;

    public int AvailableToRead
    {
        get
        {
            long write = Volatile.Read(ref _writeIndex);
            long read = Volatile.Read(ref _readIndex);
            long count = write - read;
            if (count <= 0) return 0;
            if (count > _buffer.Length) return _buffer.Length;
            return (int)count;
        }
    }

    public int AvailableToWrite => Capacity - AvailableToRead;

    /// <summary>Writes as many samples as fit. Returns samples written.</summary>
    public int Write(ReadOnlySpan<float> source)
    {
        int available = AvailableToWrite;
        int toWrite = Math.Min(available, source.Length);
        if (toWrite == 0) return 0;

        long write = Volatile.Read(ref _writeIndex);
        int start = (int)(write & _mask);
        int first = Math.Min(toWrite, _buffer.Length - start);
        source.Slice(0, first).CopyTo(_buffer.AsSpan(start, first));
        int remaining = toWrite - first;
        if (remaining > 0)
        {
            source.Slice(first, remaining).CopyTo(_buffer.AsSpan(0, remaining));
        }

        Volatile.Write(ref _writeIndex, write + toWrite);
        return toWrite;
    }

    /// <summary>Reads as many samples as available. Returns samples read.</summary>
    public int Read(Span<float> destination)
    {
        int available = AvailableToRead;
        int toRead = Math.Min(available, destination.Length);
        if (toRead == 0) return 0;

        long read = Volatile.Read(ref _readIndex);
        int start = (int)(read & _mask);
        int first = Math.Min(toRead, _buffer.Length - start);
        _buffer.AsSpan(start, first).CopyTo(destination.Slice(0, first));
        int remaining = toRead - first;
        if (remaining > 0)
        {
            _buffer.AsSpan(0, remaining).CopyTo(destination.Slice(first, remaining));
        }

        Volatile.Write(ref _readIndex, read + toRead);
        return toRead;
    }

    /// <summary>
    /// Reads samples without advancing the read index.
    /// Returns samples peeked.
    /// </summary>
    public int Peek(Span<float> destination, int offsetSamples = 0)
    {
        if (offsetSamples < 0) throw new ArgumentOutOfRangeException(nameof(offsetSamples));
        int available = AvailableToRead;
        int canRead = available - offsetSamples;
        if (canRead <= 0) return 0;
        int toRead = Math.Min(canRead, destination.Length);
        long read = Volatile.Read(ref _readIndex) + offsetSamples;
        int start = (int)(read & _mask);
        int first = Math.Min(toRead, _buffer.Length - start);
        _buffer.AsSpan(start, first).CopyTo(destination.Slice(0, first));
        int remaining = toRead - first;
        if (remaining > 0)
        {
            _buffer.AsSpan(0, remaining).CopyTo(destination.Slice(first, remaining));
        }
        return toRead;
    }

    /// <summary>Advances read index, dropping samples. Returns samples dropped.</summary>
    public int Drop(int samples)
    {
        int available = AvailableToRead;
        int toDrop = Math.Min(Math.Max(samples, 0), available);
        if (toDrop == 0) return 0;
        Volatile.Write(ref _readIndex, Volatile.Read(ref _readIndex) + toDrop);
        return toDrop;
    }

    /// <summary>Advances write index with silence (zeros). Returns samples written.</summary>
    public int WriteSilence(int samples)
    {
        int available = AvailableToWrite;
        int toWrite = Math.Min(Math.Max(samples, 0), available);
        if (toWrite == 0) return 0;
        long write = Volatile.Read(ref _writeIndex);
        int start = (int)(write & _mask);
        int first = Math.Min(toWrite, _buffer.Length - start);
        _buffer.AsSpan(start, first).Clear();
        int remaining = toWrite - first;
        if (remaining > 0)
        {
            _buffer.AsSpan(0, remaining).Clear();
        }
        Volatile.Write(ref _writeIndex, write + toWrite);
        return toWrite;
    }

    public void Clear()
    {
        // Only safe when producer/consumer are quiesced.
        Volatile.Write(ref _readIndex, 0);
        Volatile.Write(ref _writeIndex, 0);
        Array.Clear(_buffer);
    }

    private static int RoundUpPowerOfTwo(int value)
    {
        uint v = (uint)(value - 1);
        v |= v >> 1;
        v |= v >> 2;
        v |= v >> 4;
        v |= v >> 8;
        v |= v >> 16;
        v++;
        return (int)Math.Max(v, 2);
    }
}
