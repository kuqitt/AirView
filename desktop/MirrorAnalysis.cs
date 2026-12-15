using System;
using System.Drawing;
using System.Runtime.InteropServices;

// The AirPlay canvas can remain portrait while a landscape movie plays inside it.
// Sample the decoded frame only. The host owns the pixels and calls this at ~5 Hz.
internal sealed class MirrorAnalysis
{
    const int Samples = 224;
    const int StableMs = 500, ShrinkMs = 1800, MovieHoldMs = 12000;
    const int ReframeMs = 4500;
    readonly int[] rows = new int[Samples], columns = new int[Samples];
    readonly byte[] previous = new byte[Samples * Samples];
    readonly int[] changes = new int[6 * 6];
    Rectangle canvas, candidate, movieArea;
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
        ExpireMovie(milliseconds);
    }

    internal void Reset()
    {
        Region = canvas = candidate = movieArea = Rectangle.Empty;
        Movie = previousValid = false;
        motionCount = 0;
        lastFrame = candidateSince = motionSince = lastMotion = 0;
        Array.Clear(previous, 0, previous.Length);
    }

    void ExpireMovie(long now)
    {
        // A pause ends the motion signal, not the established composition.
        // A new canvas, a settled reframe or a return to portrait replaces it.
        if (Region.Width < Region.Height * 1.2) movieArea = Rectangle.Empty;
        if (movieArea.IsEmpty || now - lastMotion > MovieHoldMs) Movie = false;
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
        if (!movieArea.IsEmpty) next = DuringMovie(next, nx, ny);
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
        ExpireMovie(milliseconds);
        if (!Movie && Region.Width >= Region.Height * 1.2 && moving && motionCount >= 3 && milliseconds - motionSince >= StableMs) {
            Movie = true;
            if (movieArea.IsEmpty) movieArea = Region;
        }
    }

    // A title on one edge and a seek bar on the other can span the entire
    // screen. Only treat the bars as picture again if content fills many
    // scanlines, not just the outermost bright pixels of the phone's controls.
    static bool BarsFilled(int[] bins, int count, int across, int pixels, int start, int end, int outerStart, int outerEnd)
    {
        int outside = 0, active = 0;
        for (int i = 0; i < count; ++i) {
            int at = (2 * i + 1) * pixels / (2 * count);
            // A taller film inside a portrait canvas can still leave large
            // black bars. Test only the strips the new picture would reveal.
            if (at < outerStart || at >= outerEnd || (at >= start && at < end)) continue;
            ++outside;
            if (bins[i] * 8 >= across) ++active;
        }
        return active >= 3 && active * 5 >= outside;
    }

    Rectangle DuringMovie(Rectangle next, int nx, int ny)
    {
        if (Near(Region, next) || Near(movieArea, next)) return Region;
        // Keep a subtitle margin for this composition even through long pauses
        // between lines. Bound it relative to the original film, not each line.
        Rectangle combined = Rectangle.Union(Region, next);
        if (combined == Region) return next;
        if (next != canvas && combined.Width == movieArea.Width && combined.Height <= movieArea.Height * 1.25 &&
            combined.Width >= combined.Height * 1.2) return combined;
        bool filled = (combined.Height > Region.Height && BarsFilled(rows, ny, nx, canvas.Height,
                Region.Top, Region.Bottom, combined.Top, combined.Bottom)) ||
            (combined.Width > Region.Width && BarsFilled(columns, nx, ny, canvas.Width,
                Region.Left, Region.Right, combined.Left, combined.Right));
        return filled ? next : Region;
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
        if (Region != canvas && next != canvas && combined != Region && combined.Width <= Region.Width * 1.18 &&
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
        if (!movieArea.IsEmpty && candidate.Width >= candidate.Height * 1.2) wait = ReframeMs;
        if (now - candidateSince >= wait) {
            Region = candidate;
            if (!movieArea.IsEmpty) movieArea = Region;
            candidate = Rectangle.Empty;
        }
    }
}
