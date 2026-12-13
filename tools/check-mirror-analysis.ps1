# Regression sequences contain synthetic pixels only. No phone or desktop capture is used.
$ErrorActionPreference = 'Stop'
$source = [IO.File]::ReadAllText((Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\desktop\MirrorAnalysis.cs')).Path)
$tests = @'
public sealed class MirrorAnalysisTests {
    readonly MirrorAnalysis analysis = new MirrorAnalysis();
    readonly int[] frame = new int[360 * 780];
    int now;
    const int W = 360, H = 780;
    static readonly Rectangle portrait = new Rectangle(0, 0, W, H);
    static readonly Rectangle landscape = new Rectangle(0, 0, H, W);
    static readonly Rectangle movie = new Rectangle(0, 310, W, 160);

    void Paint(Rectangle source, Rectangle bounds, int grey) {
        for (int y = bounds.Top; y < bounds.Bottom; ++y)
            for (int x = bounds.Left; x < bounds.Right; ++x)
                frame[y * source.Width + x] = 0x010101 * grey;
    }
    void Tick(Rectangle source) {
        var pin = GCHandle.Alloc(frame, GCHandleType.Pinned);
        try { analysis.Analyze(pin.AddrOfPinnedObject(), source.Width, source.Height, source.Width * 4, now); }
        finally { pin.Free(); }
        now += 200;
    }
    void Play(Rectangle source, Rectangle content, int samples) {
        for (int i = 0; i < samples; ++i) {
            Array.Clear(frame, 0, frame.Length);
            Paint(source, content, 85);
            Paint(source, new Rectangle(content.Left + (i % 2) * content.Width / 3,
                content.Top, content.Width / 2, content.Height), 180);
            Tick(source);
        }
    }
    void Check(bool ok, string description) {
        if (!ok) throw new Exception(description + ": " + analysis.Region + ", Movie=" + analysis.Movie);
    }
    void Run() {
        Play(portrait, movie, 3);
        Check(analysis.Region == portrait && !analysis.Movie, "Transient bars");
        Play(portrait, movie, 6);
        Check(analysis.Region.Contains(movie) && analysis.Region.Height < 210 && analysis.Movie, "Film inside portrait");
        var comment = new Rectangle(20, 291, 150, 9);
        var caption = new Rectangle(175, 483, 10, 10);
        Paint(portrait, comment, 220); Paint(portrait, caption, 230);
        Tick(portrait);
        var safe = analysis.Region;
        Check(safe.Contains(comment) && safe.Contains(caption) && safe.Height < 235, "Comment and single caption");
        Play(portrait, movie, 4);
        Check(analysis.Region == safe, "Caption gap does not pump the crop");
        Array.Clear(frame, 0, frame.Length);
        for (int i = 0; i < 12; ++i) Tick(portrait);
        Check(analysis.Region == safe && analysis.Movie, "Black scene");
        now += 13000;
        Tick(portrait);
        Check(analysis.Region == safe && !analysis.Movie, "Black screen held movie status indefinitely");
        Play(portrait, movie, 7);
        Check(analysis.Movie, "Movie did not resume after a long pause");
        Paint(portrait, portrait, 150);
        Tick(portrait);
        now += 600;
        analysis.Advance(now);
        Check(analysis.Region == portrait && !analysis.Movie, "A single static frame did not restore portrait");
        Play(portrait, portrait, 7);
        Check(analysis.Region == portrait && !analysis.Movie, "Portrait feed restored");
        Paint(landscape, landscape, 80);
        for (int i = 0; i < 15; ++i) {
            Paint(landscape, new Rectangle(716, 0, 64, 28), (i % 2) * 160);
            Tick(landscape);
        }
        Check(analysis.Region == landscape && !analysis.Movie, "Landscape app with changing clock");
        Play(landscape, landscape, 8);
        Check(analysis.Region == landscape && analysis.Movie, "Full-size moving movie");
        var narrow = new Rectangle(300, 0, 180, 360);
        Play(landscape, narrow, 9);
        Check(analysis.Region.Contains(narrow) && analysis.Region.Width < 230 && !analysis.Movie, "Portrait video inside landscape");
        analysis.Reset();
        Play(portrait, movie, 1);
        for (int i = 0; i < 12; ++i) Tick(portrait);
        Check(analysis.Region.Contains(movie) && analysis.Region.Height < 210 && !analysis.Movie, "Static letterbox after reset");
    }
    public static void Verify() { new MirrorAnalysisTests().Run(); }
}
'@
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition ($source + "`n" + $tests)
[MirrorAnalysisTests]::Verify()
Write-Output 'Mirror analysis passed for rotation, motion, letterboxing, captions, dark scenes, static apps and reset.'
