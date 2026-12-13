using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Threading;

// One latest frame, never a playback queue. The Windows receiver owns writes;
// the desktop only presents complete snapshots from its own pair of buffers.
internal sealed class MirrorFrames : IDisposable
{
    const int Header = 64, Capacity = 1920 * 1080 * 4;
    internal readonly string Name = @"Local\AirViewFrames_" + Guid.NewGuid().ToString("N");
    readonly MemoryMappedFile mapping;
    readonly MemoryMappedViewAccessor view;
    int previous;
    Slot front, back;

    [DllImport("kernel32.dll", EntryPoint="RtlMoveMemory")]
    static extern void Copy(IntPtr dest, IntPtr source, UIntPtr bytes);

    sealed class Slot : IDisposable
    {
        internal readonly IntPtr Pixels = Marshal.AllocHGlobal(Capacity);
        internal Bitmap Image;

        internal void Resize(int width, int height)
        {
            if (Image != null && Image.Width == width && Image.Height == height) return;
            if (Image != null) Image.Dispose();
            Image = new Bitmap(width, height, width * 4, PixelFormat.Format32bppRgb, Pixels);
        }

        public void Dispose()
        {
            if (Image != null) Image.Dispose();
            Marshal.FreeHGlobal(Pixels);
        }
    }

    internal MirrorFrames()
    {
        mapping = MemoryMappedFile.CreateNew(Name, Header + Capacity, MemoryMappedFileAccess.ReadWrite);
        try { view = mapping.CreateViewAccessor(0, Header + Capacity, MemoryMappedFileAccess.Read); }
        catch { mapping.Dispose(); throw; }
    }

    internal Bitmap Image { get { return front == null ? null : front.Image; } }
    internal IntPtr Pixels { get { return front.Pixels; } }

    internal bool Read()
    {
        int sequence = view.ReadInt32(0);
        if (sequence == previous || (sequence & 1) != 0) return false;
        Thread.MemoryBarrier();
        int w = view.ReadInt32(4), h = view.ReadInt32(8), stride = view.ReadInt32(12);
        if (w < 1 || w > 1920 || h < 1 || h > 1920 || stride != w * 4 || h > Capacity / stride) return false;
        if (back == null) back = new Slot();
        // The view starts at file offset zero and stays alive through the second sequence check.
        Copy(back.Pixels, IntPtr.Add(view.SafeMemoryMappedViewHandle.DangerousGetHandle(), Header), (UIntPtr)(stride * h));
        Thread.MemoryBarrier();
        if (sequence != view.ReadInt32(0)) return false;
        previous = sequence;
        back.Resize(w, h);
        var swap = front; front = back; back = swap;
        return true;
    }

    internal void Reset()
    {
        previous = view.ReadInt32(0);
        if ((previous & 1) != 0) previous = unchecked(previous + 1);
        if (front != null) { front.Dispose(); front = null; }
        if (back != null) { back.Dispose(); back = null; }
    }

    public void Dispose() { Reset(); view.Dispose(); mapping.Dispose(); }
}
