using DualAudio.Windows.AudioEngine.Buffers;
using Xunit;

namespace DualAudio.Windows.AudioEngine.Tests;

public class LockFreeFloatRingBufferTests
{
    [Fact]
    public void WriteRead_RoundTrip_PreservesOrder()
    {
        var rb = new LockFreeFloatRingBuffer(16);
        float[] src = Enumerable.Range(1, 10).Select(i => (float)i).ToArray();
        float[] dst = new float[10];

        int written = rb.Write(src);
        int read = rb.Read(dst);

        Assert.Equal(10, written);
        Assert.Equal(10, read);
        Assert.Equal(src, dst);
    }

    [Fact]
    public void Wraparound_PreservesData()
    {
        var rb = new LockFreeFloatRingBuffer(8); // power-of-two
        float[] a = { 1, 2, 3, 4, 5, 6 };
        float[] b = { 7, 8, 9, 10 };
        float[] dst1 = new float[6];
        float[] dst2 = new float[4];

        Assert.Equal(6, rb.Write(a));
        Assert.Equal(6, rb.Read(dst1));
        Assert.Equal(a, dst1);

        // This write crosses the internal end boundary.
        Assert.Equal(4, rb.Write(b));
        Assert.Equal(4, rb.Read(dst2));
        Assert.Equal(b, dst2);
    }

    [Fact]
    public void Write_WhenFull_ReturnsZero_AndDoesNotOverwrite()
    {
        var rb = new LockFreeFloatRingBuffer(4);
        Assert.Equal(4, rb.Write(new float[] { 1, 2, 3, 4 }));
        Assert.Equal(0, rb.Write(new float[] { 9, 9 }));

        float[] dst = new float[4];
        Assert.Equal(4, rb.Read(dst));
        Assert.Equal(new float[] { 1, 2, 3, 4 }, dst);
    }

    [Fact]
    public void Read_WhenEmpty_ReturnsZero()
    {
        var rb = new LockFreeFloatRingBuffer(8);
        float[] dst = new float[4];
        Assert.Equal(0, rb.Read(dst));
    }

    [Fact]
    public void Peek_DoesNotAdvanceReadIndex()
    {
        var rb = new LockFreeFloatRingBuffer(8);
        rb.Write(new float[] { 10, 20, 30, 40 });

        float[] peek = new float[3];
        float[] read = new float[3];

        Assert.Equal(3, rb.Peek(peek));
        Assert.Equal(new float[] { 10, 20, 30 }, peek);

        Assert.Equal(3, rb.Read(read));
        Assert.Equal(new float[] { 10, 20, 30 }, read);
        Assert.Equal(1, rb.AvailableToRead);
    }

    [Fact]
    public void Drop_AdvancesReadIndex()
    {
        var rb = new LockFreeFloatRingBuffer(8);
        rb.Write(new float[] { 1, 2, 3, 4, 5 });
        Assert.Equal(2, rb.Drop(2));

        float[] dst = new float[3];
        Assert.Equal(3, rb.Read(dst));
        Assert.Equal(new float[] { 3, 4, 5 }, dst);
    }

    [Fact]
    public void Wraparound_InterleavedWriteRead_Stress()
    {
        var rb = new LockFreeFloatRingBuffer(64);
        int nextWrite = 0;
        int nextRead = 0;
        var rand = new Random(42);

        for (int i = 0; i < 1000; i++)
        {
            int writeCount = rand.Next(1, 20);
            float[] src = Enumerable.Range(nextWrite, writeCount).Select(x => (float)x).ToArray();
            int written = rb.Write(src);
            nextWrite += written;

            int readCount = rand.Next(1, 20);
            float[] dst = new float[readCount];
            int read = rb.Read(dst);
            for (int j = 0; j < read; j++)
            {
                Assert.Equal((float)(nextRead + j), dst[j]);
            }
            nextRead += read;
        }

        // Drain remaining
        while (rb.AvailableToRead > 0)
        {
            float[] dst = new float[16];
            int read = rb.Read(dst);
            for (int j = 0; j < read; j++)
            {
                Assert.Equal((float)(nextRead + j), dst[j]);
            }
            nextRead += read;
        }

        Assert.Equal(nextWrite, nextRead);
    }
}
