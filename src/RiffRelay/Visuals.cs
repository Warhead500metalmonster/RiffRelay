using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace RiffRelay;

static class Draw
{
    public static readonly Brush Amber = B("#F0A53C"), Green = B("#43C07A"), Red = B("#E5484D"), Line = B("#2A2D34"), Dim = B("#979DA8"), Fg = B("#F2F3F5"), Raised = B("#25272D");
    static Brush B(string c) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c)); b.Freeze(); return b; }
    static readonly Typeface Face = new("Segoe UI");
    static readonly Dictionary<(string, double, Brush, double), FormattedText> Cache = [];

    // Yazılar saklanır: her karede yeniden oluşturmak belleği doldurup canlı sesi bekletiyordu.
    public static FormattedText Text(string s, double size, Brush b, Visual v)
    {
        var key = (s, size, b, VisualTreeHelper.GetDpi(v).PixelsPerDip);
        if (!Cache.TryGetValue(key, out var t))
            Cache[key] = t = new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, size, b, key.PixelsPerDip);
        return t;
    }
}

/// <summary>
/// Son birkaç saniyenin akan ses görüntüsü. Tek bir bitmap'i sola kaydırıp yeni çubuğu çizer;
/// kare başına bellek ayırmaz, böylece bellek temizliği canlı sesi bekletmez.
/// </summary>
public sealed class WaveView : FrameworkElement
{
    static readonly (int, string)[] Grid = [(-3, "−3"), (-12, "−12"), (-24, "−24")];
    readonly float[] _h = new float[1024];
    int _n, _step, _bar;
    System.Windows.Media.Imaging.WriteableBitmap? _bmp;

    public WaveView() => RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);

    public void Push(float peak)
    {
        _h[_n++ & 1023] = peak;
        if (_bmp == null || !IsVisible) { _stale = true; return; }
        if (_stale) { Redraw(); return; }
        _bmp.Lock();
        unsafe
        {
            int w = _bmp.PixelWidth, h = _bmp.PixelHeight, stride = _bmp.BackBufferStride / 4;
            var px = new Span<uint>((void*)_bmp.BackBuffer, stride * h);
            for (int y = 0; y < h; y++) { var row = px.Slice(y * stride, w); row[_step..].CopyTo(row); row[(w - _step)..].Clear(); }
            Bar(px, stride, h, w - _step, peak);
            _bmp.AddDirtyRect(new Int32Rect(0, 0, w, h));
        }
        _bmp.Unlock();
    }
    bool _stale = true;

    void Redraw()
    {
        if (_bmp == null) return;
        _bmp.Lock();
        unsafe
        {
            int w = _bmp.PixelWidth, h = _bmp.PixelHeight, stride = _bmp.BackBufferStride / 4;
            var px = new Span<uint>((void*)_bmp.BackBuffer, stride * h);
            px.Clear();
            for (int i = 0, x = w - _step; x >= 0 && i < 1024; i++, x -= _step) Bar(px, stride, h, x, _n - 1 - i < 0 ? 0 : _h[(_n - 1 - i) & 1023]);
            _bmp.AddDirtyRect(new Int32Rect(0, 0, w, h));
        }
        _bmp.Unlock();
        _stale = false;
    }

    void Bar(Span<uint> px, int stride, int h, int x, float p)
    {
        // Kısık çalış da görünsün diye dB ölçeği.
        double k = p <= 0.001 ? 0 : Math.Clamp((20 * Math.Log10(p) + 54) / 54, 0, 1);
        int half = Math.Max(1, (int)(k * (h / 2 - 2)));
        uint color = p >= 0.99f ? 0xFFE5484D : k < 0.02 ? 0xFF2A2D34 : 0xFFF0A53C;
        for (int y = h / 2 - half; y < h / 2 + half; y++)
        {
            bool edge = half > 2 && (y == h / 2 - half || y == h / 2 + half - 1);
            px.Slice(y * stride + x + (edge ? 1 : 0), _bar - (edge ? 2 : 0)).Fill(color);
        }
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo i)
    {
        base.OnRenderSizeChanged(i);
        var d = VisualTreeHelper.GetDpi(this);
        int w = (int)((ActualWidth - 26) * d.DpiScaleX), h = (int)(ActualHeight * d.DpiScaleY);
        _step = Math.Max(4, (int)Math.Round(5 * d.DpiScaleX)); _bar = Math.Max(3, (int)Math.Round(3 * d.DpiScaleX));
        _bmp = w > _step * 2 && h > 8 ? new(w, h, 96 * d.DpiScaleX, 96 * d.DpiScaleY, PixelFormats.Pbgra32, null) : null;
        Redraw(); InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double mid = ActualHeight / 2;
        foreach (var (db, label) in Grid)
        {
            double y = (db + 54) / 54.0 * (mid - 2);
            dc.DrawRectangle(Draw.Raised, null, new Rect(26, mid - y, Math.Max(0, ActualWidth - 26), 1));
            dc.DrawRectangle(Draw.Raised, null, new Rect(26, mid + y, Math.Max(0, ActualWidth - 26), 1));
            var t = Draw.Text(label, 10.5, Draw.Dim, this);
            dc.DrawText(t, new Point(0, mid - y - t.Height / 2));
        }
        if (_bmp != null) dc.DrawImage(_bmp, new Rect(26, 0, _bmp.Width, _bmp.Height));
    }
}

/// <summary>Sol/sağ seviye, tepe çizgisi ve dB cetveli.</summary>
public sealed class LevelMeter : FrameworkElement
{
    static readonly (int Db, string Text)[] Marks = [(-48, "−48"), (-36, "−36"), (-24, "−24"), (-12, "−12"), (-6, "−6"), (0, "0")];
    double _l = -60, _r = -60, _hold = -60;
    bool _idle;
    long _holdUntil;

    public LevelMeter() => Height = 40;

    public void Push(float l, float r)
    {
        _l = Fall(_l, l); _r = Fall(_r, r);
        double m = Math.Max(_l, _r);
        long now = Environment.TickCount64;
        if (m >= _hold) { _hold = m; _holdUntil = now + 1500; }
        else if (now > _holdUntil) _hold = Math.Max(m, _hold - 1);
        // Ses yokken aynı görüntüyü yeniden çizme.
        bool idle = m <= -60 && _hold <= -60;
        if (!idle || !_idle) InvalidateVisual();
        _idle = idle;
    }

    static double Fall(double db, float p) => Math.Max(Math.Max(-60, db - 1.2), 20 * Math.Log10(Math.Max(p, 1e-6)));
    double X(double db) => ActualWidth * Math.Clamp((db + 60) / 60, 0, 1);

    protected override void OnRender(DrawingContext dc)
    {
        One(dc, 0, _l); One(dc, 11, _r);
        if (_hold > -58) dc.DrawRectangle(Draw.Fg, null, new Rect(Math.Max(0, X(_hold) - 2), 0, 2, 19));
        foreach (var (m, label) in Marks)
        {
            var t = Draw.Text(label, 11, Draw.Dim, this);
            dc.DrawText(t, new Point(Math.Min(X(m) - t.Width / 2, ActualWidth - t.Width), 23));
        }
    }

    void One(DrawingContext dc, double y, double db)
    {
        dc.DrawRoundedRectangle(Draw.Raised, null, new Rect(0, y, ActualWidth, 8), 2, 2);
        Part(-60, -12, Draw.Green); Part(-12, -3, Draw.Amber); Part(-3, 0, Draw.Red);
        void Part(double a, double b, Brush br) { if (db > a) dc.DrawRectangle(br, null, new Rect(X(a), y, X(Math.Min(db, b)) - X(a), 8)); }
    }
}

/// <summary>Akort sapması: ortası tam akort, ±50 cent.</summary>
public sealed class CentsScale : FrameworkElement
{
    double? _c; bool _live;
    public void Show(double? cents, bool live) { _c = cents; _live = live; InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight - 20;
        double X(double c) => w / 2 + c / 50 * (w / 2 - 14);
        bool ok = _live && _c is double q && Math.Abs(q) <= 4;
        for (int c = -50; c <= 50; c += 5)
        {
            double len = c == 0 ? h : c % 25 == 0 ? h * 0.6 : h * 0.34;
            dc.DrawRoundedRectangle(c == 0 && ok ? Draw.Green : c % 25 == 0 ? Draw.Dim : Draw.Line, null, new Rect(X(c) - 1, (h - len) / 2, 2, len), 1, 1);
        }
        foreach (var (c, s) in new[] { (-50, "−50"), (0, "0"), (50, "+50") })
        {
            var t = Draw.Text(s, 12, Draw.Dim, this);
            dc.DrawText(t, new Point(Math.Clamp(X(c) - t.Width / 2, 0, w - t.Width), h + 3));
        }
        if (_c is double v)
            dc.DrawRoundedRectangle(!_live ? Draw.Dim : ok ? Draw.Green : Draw.Amber, null, new Rect(X(Math.Clamp(v, -50, 50)) - 4, 0, 8, h), 4, 4);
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
        if (Math.Abs(pos - _pos) < 0.02 && _r == region && _a == a) return;
        _pos = pos; _r = region; _a = a; InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(System.Windows.Input.MouseButtonEventArgs e) { CaptureMouse(); Go(e); }
    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e) { if (IsMouseCaptured) Go(e); }
    protected override void OnMouseLeftButtonUp(System.Windows.Input.MouseButtonEventArgs e) => ReleaseMouseCapture();
    void Go(System.Windows.Input.MouseEventArgs e) { if (_len > 0) Seek?.Invoke(Math.Clamp(e.GetPosition(this).X / ActualWidth, 0, 1) * _len); }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, mid = h / 2;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        double X(double s) => _len > 0 ? s / _len * w : 0;
        if (_r is { } r) dc.DrawRoundedRectangle(Draw.Raised, null, new Rect(X(r.A), 0, Math.Max(2, X(r.B) - X(r.A)), h), 4, 4);
        int bars = (int)(w / 4);
        for (int i = 0; i < bars; i++)
        {
            float p = 0;
            if (_p.Length > 0) for (int k = i * _p.Length / bars; k <= Math.Min(_p.Length - 1, (i + 1) * _p.Length / bars); k++) p = Math.Max(p, _p[k]);
            double half = Math.Max(1, p * (mid - 4)), x = i * 4;
            dc.DrawRoundedRectangle(_len > 0 && x < X(_pos) ? Draw.Amber : _p.Length == 0 ? Draw.Line : Draw.Dim, null, new Rect(x, mid - half, 2.5, half * 2), 1, 1);
        }
        if (_len <= 0) return;
        if (_a is double a && _r == null) dc.DrawRectangle(Draw.Green, null, new Rect(X(a) - 1, 0, 2, h));
        dc.DrawRectangle(Draw.Fg, null, new Rect(Math.Min(X(_pos), w - 2), 0, 2, h));
    }
}

/// <summary>Mikser kanalının dikey seviye göstergesi ve dB cetveli.</summary>
public sealed class StripMeter : FrameworkElement
{
    static readonly (int Db, string Text)[] Marks = [(0, "0"), (-6, "6"), (-12, "12"), (-24, "24"), (-48, "48")];
    double _db = -60, _hold = -60;
    long _until;
    bool _idle;
    public bool Dimmed { get; set; }

    public void Push(float p)
    {
        _db = Math.Max(Math.Max(-60, _db - 1.2), 20 * Math.Log10(Math.Max(p, 1e-6)));
        long now = Environment.TickCount64;
        if (_db >= _hold) { _hold = _db; _until = now + 1500; }
        else if (now > _until) _hold = Math.Max(_db, _hold - 1);
        bool idle = _db <= -60 && _hold <= -60;
        if (!idle || !_idle) InvalidateVisual();
        _idle = idle;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double h = ActualHeight;
        double Y(double db) => h * (1 - Math.Clamp((db + 60) / 60, 0, 1));
        dc.DrawRoundedRectangle(Draw.Raised, null, new Rect(0, 0, 8, h), 2, 2);
        Part(-60, -12, Draw.Green); Part(-12, -3, Draw.Amber); Part(-3, 0, Draw.Red);
        void Part(double a, double b, Brush br) { if (_db > a) { double y = Y(Math.Min(_db, b)); dc.DrawRectangle(br, null, new Rect(0, y, 8, Y(a) - y)); } }
        if (_hold > -58) dc.DrawRectangle(Draw.Fg, null, new Rect(0, Y(_hold), 8, 2));
        foreach (var (db, label) in Marks)
        {
            var t = Draw.Text(label, 10, Draw.Dim, this);
            dc.DrawText(t, new Point(13, Math.Clamp(Y(db) - t.Height / 2, -t.Height / 4, h - t.Height)));
        }
    }
}

/// <summary>Döngünün neresinde olduğumuzu gösteren halka.</summary>
public sealed class LoopRing : FrameworkElement
{
    double _p; bool _rec, _empty = true;
    static readonly Pen Back = P(Draw.Raised), Play = P(Draw.Amber), Rec = P(Draw.Red);
    static Pen P(Brush b) { var p = new Pen(b, 10) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }; p.Freeze(); return p; }

    public void Show(double p, bool rec, bool empty)
    {
        if (p == _p && rec == _rec && empty == _empty) return;
        (_p, _rec, _empty) = (p, rec, empty); InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double r = Math.Min(ActualWidth, ActualHeight) / 2 - 6; var c = new Point(ActualWidth / 2, ActualHeight / 2);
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
