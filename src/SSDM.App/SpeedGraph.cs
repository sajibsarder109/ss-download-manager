using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace SSDM.App;

/// <summary>Simple real-time bandwidth graph (last ~2 minutes of total speed).</summary>
public sealed class SpeedGraph : Control
{
    private readonly Queue<double> _samples = new();
    private const int MaxSamples = 240;

    public void AddSample(double bytesPerSecond)
    {
        _samples.Enqueue(bytesPerSecond);
        while (_samples.Count > MaxSamples) _samples.Dequeue();
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var bounds = Bounds;
        context.FillRectangle(new SolidColorBrush(Color.Parse("#14202B")), bounds);
        if (_samples.Count < 2) return;
        var max = Math.Max(_samples.Max(), 1024);
        var pen = new Pen(new SolidColorBrush(Color.Parse("#2ED3B7")), 1.6);
        var points = _samples.ToArray();
        Point? previous = null;
        for (int i = 0; i < points.Length; i++)
        {
            var x = bounds.Width * i / (MaxSamples - 1);
            var y = bounds.Height - 3 - (bounds.Height - 8) * (points[i] / max);
            var point = new Point(x, y);
            if (previous is not null) context.DrawLine(pen, previous.Value, point);
            previous = point;
        }
    }
}
