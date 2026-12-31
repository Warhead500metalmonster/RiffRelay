using System.Globalization;
using System.Windows;
using System.Windows.Media;
using RiffRelay.Audio;

namespace RiffRelay;

/// <summary>App.xaml'deki renklerin çizim kodundaki karşılığı.</summary>
static class Draw
{
    public static readonly Brush Amber = B("#F29B38"), Green = B("#43C07A"), Red = B("#E5484D"), Warn = B("#F2D054"), Line = B("#2E3138"), Dim = B("#9DA3AE"),
        Fg = B("#F2F3F5"), Raised = B("#282A31"), Select = B("#3A3D46"), Slot = B("#0B0C0E"), GreenDim = B("#1E3A2B");
    static Brush B(string c) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c)); b.Freeze(); return b; }
    static readonly Typeface Face = new("Segoe UI"), Semi = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    static readonly Dictionary<(string, double, Brush, double, bool), FormattedText> Cache = [];

    // Yazılar saklanır: her karede yeniden oluşturmak belleği doldurup canlı sesi bekletiyordu.
    public static FormattedText Text(string s, double size, Brush b, Visual v, bool semi = false)
    {
        var key = (s, size, b, VisualTreeHelper.GetDpi(v).PixelsPerDip, semi);
        if (!Cache.TryGetValue(key, out var t))
            Cache[key] = t = new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, semi ? Semi : Face, size, b, key.PixelsPerDip);
        return t;
    }

    /// <summary>0…−60 dB yazıları önceden hazır.</summary>
    public static readonly string[] Db = [.. Enumerable.Range(0, 61).Select(i => i == 0 ? "0" : "−" + i)];
    public static double ToDb(float p) => 20 * Math.Log10(Math.Max(p, 1e-6));
}

/// <summary>Düşen seviye ve bir süre bekleyen tepe.</summary>
struct Ballistics()
{
    public double Level = -60, Hold = -60;
    long _until; bool _idle;

    /// <summary>true: yeniden çizilmeli. Ses yokken aynı görüntü tekrar çizilmez.</summary>
    public bool Push(double db)
    {
        Level = Math.Max(Math.Max(-60, Level - 1.2), db);
        long now = Environment.TickCount64;
        if (Level >= Hold) { Hold = Level; _until = now + 1500; }
        else if (now > _until) Hold = Math.Max(Level, Hold - 1);
        bool idle = Level <= -60 && Hold <= -60, draw = !idle || !_idle;
        _idle = idle;
        return draw;
    }
}

/// <summary>Giriş: sol/sağ seviye, dB cetveli ve tepe değeri.</summary>
public sealed class LevelMeter : FrameworkElement
{
    static readonly int[] Marks = [-48, -36, -24, -12, -6, 0];
    const double Bar = 10, Right = 64;
    Ballistics _l = new(), _r = new();

    public LevelMeter() => Height = 42;
    public void Push(float l, float r) { if (_l.Push(Draw.ToDb(l)) | _r.Push(Draw.ToDb(r))) InvalidateVisual(); }

    double X(double db) => Math.Max(0, ActualWidth - Right) * Math.Clamp((db + 60) / 60, 0, 1);

    protected override void OnRender(DrawingContext dc)
    {
        One(dc, 0, _l); One(dc, Bar + 3, _r);
        foreach (int m in Marks)
        {
            var t = Draw.Text(Draw.Db[-m], 11, Draw.Dim, this);
            dc.DrawText(t, new Point(X(m) - (m == 0 ? t.Width : t.Width / 2), 27));
        }
        double hold = Math.Max(_l.Hold, _r.Hold);
        var v = hold <= -60 ? Draw.Text("–", 18, Draw.Dim, this, true) : Draw.Text(Draw.Db[(int)Math.Clamp(-hold, 0, 60)], 18, hold > -3 ? Draw.Red : Draw.Fg, this, true);
        var u = Draw.Text("dB", 12, Draw.Dim, this);
        dc.DrawText(u, new Point(ActualWidth - u.Width, 6));
        dc.DrawText(v, new Point(ActualWidth - u.Width - 5 - v.Width, 0));
    }

    void One(DrawingContext dc, double y, in Ballistics b)
    {
        dc.DrawRectangle(Draw.Slot, null, new Rect(0, y, X(0), Bar));
        Part(b.Level, -60, -12, Draw.Green); Part(b.Level, -12, -3, Draw.Warn); Part(b.Level, -3, 0, Draw.Red);
        if (b.Hold > -58) dc.DrawRectangle(Draw.Fg, null, new Rect(Math.Max(0, X(b.Hold) - 2), y, 2, Bar));
        void Part(double db, double from, double to, Brush br) { if (db > from) dc.DrawRectangle(br, null, new Rect(X(from), y, X(Math.Min(db, to)) - X(from), Bar)); }
    }
}

/// <summary>Akort sapması: ortadaki yeşil bölge tam akort, ±50 cent.</summary>
public sealed class CentsScale : FrameworkElement
{
    double? _c; bool _live;
    public void Show(double? cents, bool live)
    {
        if (cents is double c) cents = Math.Round(c * 4) / 4;
        if (cents == _c && live == _live) return;
        _c = cents; _live = live; InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight - 22;
        if (h <= 0) return;
        double X(double c) => w / 2 + c / 50 * (w / 2 - 16);
        bool ok = _live && _c is double q && Math.Abs(q) <= 4;
        dc.DrawRoundedRectangle(Draw.Slot, null, new Rect(0, 0, w, h), 6, 6);
        dc.DrawRectangle(ok ? Draw.Green : Draw.GreenDim, null, new Rect(X(-4), 0, X(4) - X(-4), h));
        for (int c = -50; c <= 50; c += 5)
        {
            if (c == 0) continue;
            double len = c % 25 == 0 ? h * 0.4 : h * 0.2;
            dc.DrawRectangle(c % 25 == 0 ? Draw.Dim : Draw.Select, null, new Rect(X(c) - 0.5, h - len, 1, len));
        }
        for (int c = -50; c <= 50; c += 25)
        {
            var t = Draw.Text(c switch { -50 => "−50", -25 => "−25", 0 => "0", 25 => "+25", _ => "+50" }, 12, Draw.Dim, this);
            dc.DrawText(t, new Point(Math.Clamp(X(c) - t.Width / 2, 0, w - t.Width), h + 5));
        }
        if (_c is double v)
            dc.DrawRoundedRectangle(!_live ? Draw.Dim : ok ? Draw.Fg : Draw.Warn, null, new Rect(X(Math.Clamp(v, -50, 50)) - 2.5, 0, 5, h), 2, 2);
    }
}

/// <summary>Şarkının tamamı; tıklayınca oraya gider, A-B bölgesini gösterir.</summary>
public sealed class TrackView : FrameworkElement
{
    float[] _p = [];
    double _len, _pos; (double A, double B)? _r; double? _a;
    public event Action<double>? Seek;

    public void Set(float[] peaks, double length) { _p = peaks; _len = length; _pos = 0; InvalidateVisual(); }
    public void Update(double pos, (double, double)? region, double? a)
    {
        // Çizgi en az bir piksel ilerlemedikçe yeniden çizme.
        if (Math.Abs(pos - _pos) * ActualWidth < _len && _r == region && _a == a) return;
        _pos = pos; _r = region; _a = a; InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(System.Windows.Input.MouseButtonEventArgs e) { CaptureMouse(); Go(e); }
    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e) { if (IsMouseCaptured) Go(e); }
    protected override void OnMouseLeftButtonUp(System.Windows.Input.MouseButtonEventArgs e) => ReleaseMouseCapture();
    void Go(System.Windows.Input.MouseEventArgs e) { if (_len > 0) Seek?.Invoke(Math.Clamp(e.GetPosition(this).X / ActualWidth, 0, 1) * _len); }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, top = 18, mid = top + (h - top) / 2;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        if (_len <= 0) return;
        double X(double s) => s / _len * w;
        if (_r is { } r)
        {
            dc.DrawRectangle(Draw.Raised, null, new Rect(X(r.A), top, Math.Max(2, X(r.B) - X(r.A)), h - top));
            Mark("A", r.A, true); Mark("B", r.B, false);
        }
        else if (_a is double a) Mark("A", a, true);
        int bars = (int)(w / 4);
        double now = X(_pos);
        for (int i = 0; i < bars; i++)
        {
            float p = 0;
            if (_p.Length > 0) for (int k = i * _p.Length / bars; k <= Math.Min(_p.Length - 1, (i + 1) * _p.Length / bars); k++) p = Math.Max(p, _p[k]);
            double half = Math.Max(1, p * (mid - top - 4)), x = i * 4;
            dc.DrawRectangle(x < now ? Draw.Amber : Draw.Dim, null, new Rect(x, mid - half, 2, half * 2));
        }
        dc.DrawRectangle(Draw.Fg, null, new Rect(Math.Min(now, w - 2), top, 2, h - top));

        void Mark(string s, double at, bool left)
        {
            var t = Draw.Text(s, 12, Draw.Fg, this, true);
            dc.DrawRectangle(Draw.Fg, null, new Rect(Math.Clamp(X(at) - (left ? 1 : 0), 0, w - 1), 0, 1, h));
            dc.DrawText(t, new Point(Math.Clamp(left ? X(at) - t.Width - 5 : X(at) + 5, 0, w - t.Width), 0));
        }
    }
}

/// <summary>Mikser kanalının dikey seviye göstergesi ve dB cetveli.</summary>
public sealed class StripMeter : FrameworkElement
{
    static readonly int[] Marks = [0, -6, -12, -24, -36, -48];
    const double Bar = 12;
    Ballistics _b = new();
    bool _dim;
    public bool Dimmed { set { if (_dim == value) return; _dim = value; InvalidateVisual(); } }

    public void Push(float p) { if (_b.Push(Draw.ToDb(p))) InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc)
    {
        double h = ActualHeight;
        double Y(double db) => h * (1 - Math.Clamp((db + 60) / 60, 0, 1));
        dc.DrawRectangle(Draw.Slot, null, new Rect(0, 0, Bar, h));
        Part(-60, -12, Draw.Green); Part(-12, -3, Draw.Warn); Part(-3, 0, Draw.Red);
        void Part(double a, double b, Brush br) { if (_b.Level > a) { double y = Y(Math.Min(_b.Level, b)); dc.DrawRectangle(_dim ? Draw.Select : br, null, new Rect(0, y, Bar, Y(a) - y)); } }
        if (_b.Hold > -58) dc.DrawRectangle(_dim ? Draw.Dim : Draw.Fg, null, new Rect(0, Y(_b.Hold), Bar, 2));
        foreach (int m in Marks)
        {
            if (h < 130 && m is (-6 or -36)) continue; // sığmaz
            var t = Draw.Text(Draw.Db[-m], 11, Draw.Dim, this);
            dc.DrawText(t, new Point(Bar + 6, Y(m) - t.Height / 2));
        }
    }
}

/// <summary>Fader'ın solundaki yüzde çizgileri; 100 belirgindir.</summary>
public sealed class FaderScale : FrameworkElement
{
    double _max = 100;
    public double Maximum { get => _max; set { _max = value; InvalidateVisual(); } }

    protected override void OnRender(DrawingContext dc)
    {
        for (int i = 0; i <= 8; i++)
        {
            double v = _max * i / 8, y = ActualHeight * (1 - i / 8.0);
            bool major = i % 4 == 0;
            dc.DrawRectangle(v == 100 ? Draw.Fg : major ? Draw.Dim : Draw.Select, null, new Rect(ActualWidth - (major ? 8 : 5), y - 0.5, major ? 8 : 5, 1));
            if (!major) continue;
            var t = Draw.Text(v switch { 0 => "0", 50 => "50", 100 => "100", _ => "200" }, 11, v == 100 ? Draw.Fg : Draw.Dim, this);
            dc.DrawText(t, new Point(ActualWidth - 13 - t.Width, y - t.Height / 2));
        }
    }
}

/// <summary>Ritmin bir ölçüsü: her satır bir davul, her sütun bir adım. Çalan vuruş aydınlanır.</summary>
public sealed class PatternView : FrameworkElement
{
    Groove? _g; int _beats = 4, _beat = -1;
    public void Set(Groove? g, int beats) { _g = g; _beats = beats; _beat = -1; InvalidateVisual(); }
    public void Beat(int b) { if (b == _beat) return; _beat = b; InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc)
    {
        int beats = _g != null ? Groove.Beats : _beats, steps = _g?.StepsPerBeat ?? 1, rows = _g != null ? 3 : 1;
        const double left = 72, top = 24, beatGap = 12, gap = 4;
        double bw = (ActualWidth - left - beatGap * (beats - 1)) / beats, cw = (bw - gap * (steps - 1)) / steps;
        double ch = Math.Min(rows == 1 ? 56 : 84, (ActualHeight - top - 8 * (rows - 1)) / rows);
        if (cw <= 0 || ch <= 0) return;
        double y0 = top + Math.Max(0, (ActualHeight - top - rows * ch - (rows - 1) * 8) / 2);
        for (int b = 0; b < beats; b++)
        {
            double x = left + b * (bw + beatGap);
            dc.DrawText(Draw.Text(Draw.Db[b + 1][1..], 12, b == _beat ? Draw.Fg : Draw.Dim, this, b == _beat), new Point(x + 1, y0 - top));
            for (int r = 0; r < rows; r++)
                for (int s = 0; s < steps; s++)
                {
                    char c = _g == null ? b == 0 ? 'x' : 'o' : r switch { 0 => _g.Hat[b * steps + s] is var hh && hh != '.' ? hh : _g.Open[b * steps + s], 1 => _g.Snare[b * steps + s], _ => _g.Kick[b * steps + s] };
                    var box = new Rect(x + s * (cw + gap), y0 + r * (ch + 8), cw, ch);
                    dc.DrawRoundedRectangle(b == _beat ? Draw.Select : Draw.Raised, null, box, 4, 4);
                    if (c == '.') continue;
                    // Hafif vuruş yarım yükseklikte.
                    if (c == 'o') box = new Rect(box.X, box.Y + ch / 2, cw, ch / 2);
                    dc.DrawRoundedRectangle(b == _beat ? Draw.Amber : Draw.Dim, null, box, 4, 4);
                }
        }
        for (int r = 0; r < rows; r++)
        {
            var t = Draw.Text(_g == null ? L.T("Klik") : r switch { 0 => L.T("Zil"), 1 => L.T("Trampet"), _ => "Kick" }, 13, Draw.Dim, this);
            dc.DrawText(t, new Point(0, y0 + r * (ch + 8) + (ch - t.Height) / 2));
        }
    }
}

/// <summary>Döngünün neresinde olduğumuzu gösteren halka.</summary>
public sealed class LoopRing : FrameworkElement
{
    double _p; bool _rec, _empty = true;
    static readonly Pen Back = P(Draw.Raised), Play = P(Draw.Amber), Rec = P(Draw.Red);
    static Pen P(Brush b) { var p = new Pen(b, 12) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }; p.Freeze(); return p; }

    public void Show(double p, bool rec, bool empty)
    {
        p = Math.Round(p, 3);
        if (p == _p && rec == _rec && empty == _empty) return;
        (_p, _rec, _empty) = (p, rec, empty); InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double r = Math.Min(ActualWidth, ActualHeight) / 2 - 7; var c = new Point(ActualWidth / 2, ActualHeight / 2);
        if (r <= 0) return;
        dc.DrawEllipse(null, Back, c, r, r);
        if (_empty || _p <= 0.001) return;
        double a = Math.Min(_p, 0.9999) * 2 * Math.PI;
        var g = new StreamGeometry();
        using (var x = g.Open())
        {
            x.BeginFigure(new Point(c.X, c.Y - r), false, false);
            x.ArcTo(new Point(c.X + r * Math.Sin(a), c.Y - r * Math.Cos(a)), new Size(r, r), 0, a > Math.PI, SweepDirection.Clockwise, true, false);
        }
        dc.DrawGeometry(null, _rec ? Rec : Play, g);
    }
}
