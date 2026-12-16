using System.Drawing.Drawing2D;

namespace CorsairLink.Controller.Ui;

/// <summary>
/// Graph curve editor: temperature (x) → percent (y). Drag points (1 °C / 1 % steps, they never cross),
/// double-click to add, right-click a point to delete. Shows the live temperature/percent.
/// Edits the point list it is given in place and raises <see cref="PointsChanged"/>.
/// </summary>
public sealed class CurveGraph : Control
{
    private const double MinT = 20;
    private const double MaxT = 100;
    private const int HitRadius = 9;
    private const int Margin_ = 40;
    private List<double[]>? _points;
    private int _drag = -1;
    private int _hover = -1;

    public CurveGraph()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Color.White;
        MinimumSize = new Size(420, 260);
        Cursor = Cursors.Cross;
    }

    public event EventHandler? PointsChanged;

    public List<double[]>? Points
    {
        get => _points;
        set
        {
            _points = value;
            _drag = _hover = -1;
            Invalidate();
        }
    }

    public double? LiveTemperature { get; private set; }
    public double? LivePercent { get; private set; }

    public void SetLive(double? temperature, double? percent)
    {
        if (LiveTemperature == temperature && LivePercent == percent)
        {
            return;
        }

        LiveTemperature = temperature;
        LivePercent = percent;
        Invalidate();
    }

    private Rectangle Plot => new(Margin_, 12, Math.Max(10, Width - Margin_ - 28), Math.Max(10, Height - 12 - Margin_ + 6));

    private PointF ToScreen(double t, double p)
    {
        var r = Plot;
        return new PointF(
            (float)(r.Left + (Math.Clamp(t, MinT, MaxT) - MinT) / (MaxT - MinT) * r.Width),
            (float)(r.Bottom - Math.Clamp(p, 0, 100) / 100 * r.Height));
    }

    private (double T, double P) ToValue(Point pt)
    {
        var r = Plot;
        var t = MinT + (pt.X - r.Left) * (MaxT - MinT) / r.Width;
        var p = (r.Bottom - pt.Y) * 100.0 / r.Height;
        return (Math.Round(Math.Clamp(t, MinT, MaxT)), Math.Round(Math.Clamp(p, 0, 100)));
    }

    private int HitTest(Point pt)
    {
        if (_points is null)
        {
            return -1;
        }

        for (var i = 0; i < _points.Count; i++)
        {
            var s = ToScreen(_points[i][0], _points[i][1]);
            if (Math.Abs(s.X - pt.X) <= HitRadius && Math.Abs(s.Y - pt.Y) <= HitRadius)
            {
                return i;
            }
        }

        return -1;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = Plot;
        using var grid = new Pen(Color.FromArgb(230, 230, 230));
        using var axis = new Pen(Color.FromArgb(150, 150, 150));
        using var text = new SolidBrush(Color.FromArgb(90, 90, 90));
        using var font = new Font("Segoe UI", 8f);

        for (var t = MinT; t <= MaxT; t += 10)
        {
            var x = ToScreen(t, 0).X;
            g.DrawLine(grid, x, r.Top, x, r.Bottom);
            g.DrawString($"{t:0}°", font, text, x - 9, r.Bottom + 4);
        }

        for (var p = 0; p <= 100; p += 20)
        {
            var y = ToScreen(MinT, p).Y;
            g.DrawLine(grid, r.Left, y, r.Right, y);
            g.DrawString($"{p}%", font, text, 2, y - 7);
        }

        g.DrawRectangle(axis, r);

        if (_points is null || _points.Count == 0)
        {
            g.DrawString("Sin puntos: doble clic para añadir", font, text, r.Left + 10, r.Top + 10);
            return;
        }

        // the curve: flat before the first point and after the last
        var line = new List<PointF> { ToScreen(MinT, _points[0][1]) };
        line.AddRange(_points.Select(p => ToScreen(p[0], p[1])));
        line.Add(ToScreen(MaxT, _points[^1][1]));
        using (var curvePen = new Pen(Color.FromArgb(0, 102, 204), 2.5f))
        {
            g.DrawLines(curvePen, line.ToArray());
        }

        // live marker
        if (LiveTemperature is double lt)
        {
            using var live = new Pen(Color.FromArgb(220, 60, 40), 1.5f) { DashStyle = DashStyle.Dash };
            var x = ToScreen(lt, 0).X;
            g.DrawLine(live, x, r.Top, x, r.Bottom);
            if (LivePercent is double lp)
            {
                var y = ToScreen(MinT, lp).Y;
                g.DrawLine(live, r.Left, y, r.Right, y);
                g.FillEllipse(Brushes.OrangeRed, x - 4, y - 4, 8, 8);
            }

            g.DrawString($"{lt:0.0} °C{(LivePercent is double v ? $" → {v:0} %" : string.Empty)}", font, Brushes.OrangeRed, Math.Min(x + 4, r.Right - 90), r.Top + 2);
        }

        for (var i = 0; i < _points.Count; i++)
        {
            var s = ToScreen(_points[i][0], _points[i][1]);
            var size = i == _drag || i == _hover ? 12 : 9;
            g.FillEllipse(i == _drag ? Brushes.DarkOrange : Brushes.White, s.X - size / 2f, s.Y - size / 2f, size, size);
            using var border = new Pen(Color.FromArgb(0, 102, 204), 2);
            g.DrawEllipse(border, s.X - size / 2f, s.Y - size / 2f, size, size);
            if (i == _drag || i == _hover)
            {
                g.DrawString($"{_points[i][0]:0}° · {_points[i][1]:0}%", font, Brushes.Black, s.X + 8, s.Y - 18);
            }
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (_points is null)
        {
            return;
        }

        var hit = HitTest(e.Location);
        if (e.Button == MouseButtons.Left && hit >= 0)
        {
            _drag = hit;
            Capture = true;
            Invalidate();
        }
        else if (e.Button == MouseButtons.Right && hit >= 0 && _points.Count > 1)
        {
            _points.RemoveAt(hit);
            _hover = -1;
            Invalidate();
            PointsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_points is null)
        {
            return;
        }

        if (_drag >= 0)
        {
            var (t, p) = ToValue(e.Location);
            var lo = _drag > 0 ? _points[_drag - 1][0] + 1 : MinT;
            var hi = _drag < _points.Count - 1 ? _points[_drag + 1][0] - 1 : MaxT;
            t = Math.Clamp(t, lo, Math.Max(lo, hi));
            if (_points[_drag][0] != t || _points[_drag][1] != p)
            {
                _points[_drag] = new[] { t, p };
                Invalidate();
                PointsChanged?.Invoke(this, EventArgs.Empty);
            }

            return;
        }

        var hover = HitTest(e.Location);
        if (hover != _hover)
        {
            _hover = hover;
            Cursor = hover >= 0 ? Cursors.Hand : Cursors.Cross;
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _drag = -1;
        Capture = false;
        Invalidate();
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (_points is null || e.Button != MouseButtons.Left || HitTest(e.Location) >= 0)
        {
            return;
        }

        var (t, p) = ToValue(e.Location);
        if (_points.Any(x => x[0] == t))
        {
            return;
        }

        _points.Add(new[] { t, p });
        _points.Sort((a, b) => a[0].CompareTo(b[0]));
        Invalidate();
        PointsChanged?.Invoke(this, EventArgs.Empty);
    }
}
