using System;
using System.Drawing;
using System.Runtime.InteropServices;

// The AirPlay canvas can remain portrait while a landscape movie plays inside it.
// Sample the decoded frame only. The host owns the pixels and calls this at ~5 Hz.
internal sealed class MirrorAnalysis
{
    const int Samples = 224;
    const int StableMs = 500, ShrinkMs = 1800, MovieHoldMs = 12000;
    readonly int[] rows = new int[Samples], columns = new int[Samples];
    readonly byte[] previous = new byte[Samples * Samples];
    readonly int[] changes = new int[6 * 6];
    Rectangle canvas, candidate;
    int motionCount;
    long lastFrame, candidateSince, motionSince, lastMotion;
    bool previousValid;

    internal Rectangle Region { get; private set; }
    internal bool Movie { get; private set; }

    // A static page can stop producing frames. Settle its edges and expire old
    // motion without comparing a duplicate frame or treating a pause as motion.
    internal void Advance(long milliseconds)
    {
        if (!candidate.IsEmpty && milliseconds >= lastFrame + 200) Stabilize(candidate, milliseconds);
        if (Region.Width < Region.Height * 1.2 || milliseconds - lastMotion > MovieHoldMs) Movie = false;
    }

    internal void Reset()
    {
        Region = canvas = candidate = Rectangle.Empty;
        Movie = previousValid = false;
        motionCount = 0;
        lastFrame = candidateSince = motionSince = lastMotion = 0;
        Array.Clear(previous, 0, previous.Length);
    }

    internal void Analyze(IntPtr pixels, int width, int height, int stride, long milliseconds)
    {
        if (pixels == IntPtr.Zero || width < 1 || height < 1 || width > 16384 || height > 16384 ||
            stride < width * 4 || (long)stride * height > Int32.MaxValue) return;
        if (canvas.Width != width || canvas.Height != height || milliseconds < lastFrame) {
            Reset();
            Region = canvas = new Rectangle(0, 0, width, height);
        }
        if (milliseconds - lastFrame > 900) {
            previousValid = false;
            motionCount = 0;
            candidate = Rectangle.Empty;
        }
        lastFrame = milliseconds;
        int nx = Math.Min(width, Samples), ny = Math.Min(height, Samples);
        Array.Clear(rows, 0, ny);
        Array.Clear(columns, 0, nx);
        Array.Clear(changes, 0, changes.Length);
        int lit = 0, changed = 0;
        for (int y = 0; y < ny; ++y) {
            int offset = ((2 * y + 1) * height / (2 * ny)) * stride;
            for (int x = 0; x < nx; ++x) {
                int pixel = Marshal.ReadInt32(pixels, offset + ((2 * x + 1) * width / (2 * nx)) * 4);
                int r = (pixel >> 16) & 255, g = (pixel >> 8) & 255, b = pixel & 255;
                if (r > 24 || g > 24 || b > 24) {
                    ++rows[y]; ++columns[x]; ++lit;
                }
                int index = y * nx + x;
                int luma = (r * 3 + g * 6 + b) / 10;
                if (Math.Abs(luma - previous[index]) >= 14) {
                    ++changes[y * 6 / ny * 6 + x * 6 / nx];
                    ++changed;
                }
                previous[index] = (byte) luma;
            }
        }

        // Black transitions, fading credits and loading indicators carry too little
        // information to estimate an aperture. Do not chase them with the window.
        if (lit < nx * ny / 24) {
            previousValid = false;
            motionCount = 0;
            candidate = Rectangle.Empty;
            Advance(milliseconds);
            return;
        }
        int left, right, top, bottom;
        FindEdges(rows, ny, height, out top, out bottom);
        FindEdges(columns, nx, width, out left, out right);
        Rectangle next = Rectangle.FromLTRB(left, top, right, bottom);
        // Ignore small isolated islands of light and keep natural portrait content intact.
        if (next.Width * 9 < width || next.Height * 9 < height ||
            (width < height && next.Width < next.Height * 1.15)) next = canvas;
        Stabilize(next, milliseconds);

        int activeTiles = 0;
        for (int i = 0; i < changes.Length; ++i)
            if (changes[i] > nx * ny / (changes.Length * 36)) ++activeTiles;
        // A changing clock, spinner or line of captions alone should never steal focus.
        bool wide = next.Width >= next.Height * 1.2;
        bool moving = previousValid && wide && activeTiles >= 5 && changed * 26 >= lit;
        previousValid = true;
        if (moving) {
            if (milliseconds - lastMotion > 450 || motionCount == 0) {
                motionSince = milliseconds;
                motionCount = 0;
            }
            ++motionCount;
            lastMotion = milliseconds;
        }
        if (Region.Width < Region.Height * 1.2 || milliseconds - lastMotion > MovieHoldMs) Movie = false;
        else if (moving && motionCount >= 3 && milliseconds - motionSince >= StableMs) Movie = true;
    }

    // Detect paired, nearly symmetric bars. Sparse bright rows are significant:
    // even one short subtitle or a few scrolling characters can sit outside the film.
    static void FindEdges(int[] histogram, int count, int pixels, out int start, out int end)
    {
        start = 0; end = pixels;
        int first = 0, last = count;
        while (first < count && !HasContent(histogram, count, first)) ++first;
        while (last > first && !HasContent(histogram, count, last - 1)) --last;
        int margin = Math.Min(first, count - last);
        if (margin < 4 || margin * 25 < count || Math.Abs(first - (count - last)) * 9 > count) return;
        int padding = Math.Max(2, (last - first) / 30);
        start = Math.Max(0, first - padding) * pixels / count;
        end = Math.Min(pixels, ((last + padding) * pixels + count - 1) / count);
    }

    static bool HasContent(int[] histogram, int count, int i)
    {
        // Ignore isolated bright specks but keep even a single narrow glyph
        // spanning neighbouring lines of the low-resolution sample grid.
        return histogram[i] >= 8 || (histogram[i] != 0 &&
            ((i > 0 && histogram[i - 1] != 0) || (i + 1 < count && histogram[i + 1] != 0)));
    }

    bool Near(Rectangle a, Rectangle b)
    {
        int dx = Math.Max(2, canvas.Width / 90), dy = Math.Max(2, canvas.Height / 90);
        return Math.Abs(a.Left - b.Left) <= dx && Math.Abs(a.Right - b.Right) <= dx &&
               Math.Abs(a.Top - b.Top) <= dy && Math.Abs(a.Bottom - b.Bottom) <= dy;
    }

    void Stabilize(Rectangle next, long now)
    {
        if (Near(Region, next)) { candidate = Rectangle.Empty; return; }
        // Immediately protect a newly appeared caption. Larger changes (e.g. a
        // player overlay) need to settle first. Shrink a settled crop more slowly.
        Rectangle combined = Rectangle.Union(Region, next);
        if (Region != canvas && combined != Region && combined.Width <= Region.Width * 1.18 &&
            combined.Height <= Region.Height * 1.25) {
            Region = combined;
            candidate = Rectangle.Empty;
            return;
        }
        if (!Near(candidate, next)) {
            candidate = next;
            candidateSince = now;
            return;
        }
        candidate = Rectangle.Union(candidate, next);
        int wait = Region != canvas && Region.Contains(candidate) ? ShrinkMs : StableMs;
        if (now - candidateSince >= wait) {
            Region = candidate;
            candidate = Rectangle.Empty;
        }
    }
}
