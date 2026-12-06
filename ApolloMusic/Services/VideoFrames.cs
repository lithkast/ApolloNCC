using System;
using System.Runtime.InteropServices;

namespace ApolloMusic.Services;

/// <summary>
/// Where VLC leaves decoded video frames for the window to pick up: three buffers of BGRX pixels, one VLC is
/// writing, one finished and waiting, and one the window is copying to the screen, so neither side waits on the other.
/// </summary>
public sealed unsafe class VideoFrames : IDisposable
{
    private readonly object gate = new();
    private readonly nint[] buffers = new nint[3];
    private int writing;
    private int waiting = 1;
    private int reading = 2;
    private bool fresh;
    private bool disposed;

    public VideoFrames(int width, int height)
    {
        this.Width = width;
        this.Height = height;
        this.Pitch = width * 4;
        for (var i = 0; i < 3; i++)
        {
            this.buffers[i] = (nint)NativeMemory.AllocZeroed((nuint)(this.Pitch * height));
        }
    }

    public int Width { get; }

    public int Height { get; }

    public int Pitch { get; }

    /// <summary>VLC asks where to decode the next frame.</summary>
    public nint Lock(nint opaque, nint planes)
    {
        lock (this.gate)
            *(nint*)planes = this.buffers[this.writing];
        return 0;
    }

    public void Unlock(nint opaque, nint picture, nint planes)
    {
    }

    /// <summary>VLC says the frame is done and it is time to show it.</summary>
    public void Display(nint opaque, nint picture)
    {
        lock (this.gate)
        {
            (this.writing, this.waiting) = (this.waiting, this.writing);
            this.fresh = true;
        }
    }

    /// <summary>
    /// Hands the newest finished frame (BGRX pixels, <see cref="Pitch"/> bytes a row) to <paramref name="use"/>, if
    /// one arrived since the last call. The pixels are only valid inside the call.
    /// </summary>
    public bool UseNewFrame(Action<nint> use)
    {
        lock (this.gate)
        {
            if (!this.fresh || this.disposed)
                return false;
            (this.waiting, this.reading) = (this.reading, this.waiting);
            this.fresh = false;
            use(this.buffers[this.reading]);
            return true;
        }
    }

    /// <summary>Only once VLC has stopped calling in. Waits for the window to finish with a frame.</summary>
    public void Dispose()
    {
        lock (this.gate)
        {
            this.disposed = true;
            for (var i = 0; i < 3; i++)
            {
                if (this.buffers[i] != 0)
                    NativeMemory.Free((void*)this.buffers[i]);
                this.buffers[i] = 0;
            }
        }
    }
}
