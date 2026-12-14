using System;
using System.Windows;
using System.Windows.Media;

namespace FileSwapper;
public sealed class EdgeGlow : FrameworkElement
{
    readonly string side;
    readonly LinearGradientBrush halo, spine;
    readonly RadialGradientBrush wave;
    double time, strength = 1;
    public EdgeGlow(string side)
    {
        this.side = side; IsHitTestVisible = false;
        halo = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        foreach (var stop in new[] { (0d,"#F0BFFAFF"),(.018,"#E03CE9FF"),(.055,"#A42BD8FF"),(.16,"#5527BDEC"),(.39,"#20259ED2"),(.73,"#08297DA9"),(1d,"#00237CA2") }) halo.GradientStops.Add(new GradientStop(EffectColors.Tint((Color)ColorConverter.ConvertFromString(stop.Item2)), stop.Item1));
        halo.Freeze();
        spine = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        foreach (var stop in new[] { (0d,"#B573EBFF"),(.09,"#BB73EBFF"),(.38,"#FFF1FFFF"),(.67,"#E67BDFFF"),(.92,"#B5A8E5FF"),(1d,"#B573EBFF") }) spine.GradientStops.Add(new GradientStop(EffectColors.Tint((Color)ColorConverter.ConvertFromString(stop.Item2)), stop.Item1));
        spine.Freeze();
        wave = new RadialGradientBrush { Center = new Point(0, .5), GradientOrigin = new Point(0,.5), RadiusX = 1, RadiusY = .5 };
        wave.GradientStops.Add(new(EffectColors.Tint(Color.FromArgb(95,180,249,255)),0)); wave.GradientStops.Add(new(EffectColors.Tint(Color.FromArgb(45,63,211,255)),.38)); wave.GradientStops.Add(new(Colors.Transparent,1)); wave.Freeze();
    }
    public void Advance(double seconds, bool animate, double intensity = 1)
    { time = animate ? seconds : 1.1; strength = intensity; InvalidateVisual(); }
    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth, height = ActualHeight; if (width <= 0 || height <= 0) return;
        bool vertical = side is "Left" or "Right"; double depth = vertical ? width : height, length = vertical ? height : width;
        Matrix map = side switch { "Right" => new(-1,0,0,1,width,0), "Top" => new(0,1,1,0,0,0), "Bottom" => new(0,-1,1,0,0,height), _ => Matrix.Identity };
        dc.PushTransform(new MatrixTransform(map)); dc.PushClip(new RectangleGeometry(new Rect(0,0,depth,length)));
        double breath = .88 + .12 * Math.Sin(time * 1.7); dc.PushOpacity(Math.Min(1, strength * breath));
        dc.DrawRectangle(halo, null, new Rect(0,0,depth,length));
        dc.DrawRectangle(spine, null, new Rect(0,0,1.6,length));
        double travel = ((time / 3.4) % 1) * (length + 520) - 260;
        dc.DrawRectangle(wave,null,new Rect(0,travel-240,depth,480));
        dc.Pop(); dc.Pop(); dc.Pop();
    }
}
