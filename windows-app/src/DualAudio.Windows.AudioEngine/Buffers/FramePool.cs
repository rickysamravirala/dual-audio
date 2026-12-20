namespace DualAudio.Windows.AudioEngine.Buffers;

/// <summary>
/// Fixed-size pool of preallocated float arrays (frame blocks) to avoid GC allocations on RT threads.
/// Lock-free Treiber stack; best-effort: if empty, caller may use a caller-owned scratch buffer.
/// </summary>
public sealed class FramePool
{
    private sealed class Node
    {
        public Node? Next;
        public readonly float[] Buffer;
        public Node(float[] buffer) => Buffer = buffer;
    }

    private Node? _head;
    private readonly int _bufferSize;

    public FramePool(int bufferSize, int preallocateCount)
    {
        if (bufferSize <= 0) throw new ArgumentOutOfRangeException(nameof(bufferSize));
        if (preallocateCount < 0) throw new ArgumentOutOfRangeException(nameof(preallocateCount));
        _bufferSize = bufferSize;
        for (int i = 0; i < preallocateCount; i++)
        {
            Return(new float[bufferSize]);
        }
    }

    public int BufferSize => _bufferSize;

    public float[] Rent()
    {
        while (true)
        {
            Node? head = Volatile.Read(ref _head);
            if (head is null)
            {
                // Pool exhausted: allocate once off the hot steady-state path.
                // Callers should size the pool to avoid this during playback.
                return new float[_bufferSize];
            }
            if (Interlocked.CompareExchange(ref _head, head.Next, head) == head)
            {
                head.Next = null;
                return head.Buffer;
            }
        }
    }

    public void Return(float[] buffer)
    {
        if (buffer.Length != _bufferSize) return;
        Array.Clear(buffer);
        var node = new Node(buffer);
        while (true)
        {
            Node? head = Volatile.Read(ref _head);
            node.Next = head;
            if (Interlocked.CompareExchange(ref _head, node, head) == head)
            {
                return;
            }
        }
    }
}
