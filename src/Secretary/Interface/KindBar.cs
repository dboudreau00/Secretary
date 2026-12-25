using System.Windows;
using System.Windows.Media;
using Secretary.Core;

namespace Secretary.Interface;

// A bar whose length is the size and whose colors are what the space is made of.
sealed class KindBar : FrameworkElement
{
  const double SmallestSegment = 2;

  public static readonly DependencyProperty SizesProperty = Register(nameof(Sizes), typeof(IReadOnlyList<long>), null);
  public static readonly DependencyProperty WholeProperty = Register(nameof(Whole), typeof(long), 0L);
  public static readonly DependencyProperty HasTrackProperty = Register(nameof(HasTrack), typeof(bool), false);
  public static readonly DependencyProperty GapProperty = Register(nameof(Gap), typeof(double), 1.0);

  static DependencyProperty Register(string name, Type type, object? initial) => DependencyProperty.Register(name, type, typeof(KindBar),
    new FrameworkPropertyMetadata(initial, FrameworkPropertyMetadataOptions.AffectsRender));

  public KindBar()
  {
    Loaded += (_, _) => Theme.Changed += InvalidateVisual;
    Unloaded += (_, _) => Theme.Changed -= InvalidateVisual;
  }

  public IReadOnlyList<long>? Sizes { get => (IReadOnlyList<long>?)GetValue(SizesProperty); set => SetValue(SizesProperty, value); }
  // The amount that fills the full width.
  public long Whole { get => (long)GetValue(WholeProperty); set => SetValue(WholeProperty, value); }
  public bool HasTrack { get => (bool)GetValue(HasTrackProperty); set => SetValue(HasTrackProperty, value); }
  public double Gap { get => (double)GetValue(GapProperty); set => SetValue(GapProperty, value); }

  protected override void OnRender(DrawingContext drawing)
  {
    double width = ActualWidth, height = ActualHeight, radius = height / 2;
    if (width <= 0 || height <= 0) return;
    if (HasTrack) drawing.DrawRoundedRectangle((Brush)FindResource("Track"), null, new Rect(0, 0, width, height), radius, radius);
    if (Sizes is null || Whole <= 0) return;

    long total = Sizes.Sum();
    if (total <= 0) return;
    double filled = Math.Min(width, Math.Max(SmallestSegment, width * total / Whole));
    var segments = Sizes.Select((size, kind) => (Kind: kind, Width: filled * size / total))
      .Where(segment => segment.Width >= SmallestSegment).ToList();
    if (segments.Count == 0) segments.Add((Sizes.ToList().IndexOf(Sizes.Max()), filled));

    // What is too thin to see goes to the widest segment, so the length stays true.
    int widest = segments.FindIndex(segment => segment.Width == segments.Max(other => other.Width));
    segments[widest] = (segments[widest].Kind, segments[widest].Width + filled - segments.Sum(segment => segment.Width));

    var shape = HasTrack ? new RectangleGeometry(new Rect(0, 0, filled, height), radius, radius) : RoundedEnd(filled, height, Math.Min(radius, filled));
    drawing.PushClip(shape);
    double left = 0;
    for (int index = 0; index < segments.Count; index++)
    {
      bool isLast = index == segments.Count - 1;
      double right = left + segments[index].Width;
      double visible = Math.Max(1, right - left - (isLast ? 0 : Gap));
      drawing.DrawRectangle(Theme.KindBrush((FileKind)segments[index].Kind), null, new Rect(left, 0, visible, height));
      left = right;
    }
    drawing.Pop();
  }

  // Square where the bar starts, round where it ends.
  static Geometry RoundedEnd(double width, double height, double radius)
  {
    var shape = new StreamGeometry();
    using (var path = shape.Open())
    {
      path.BeginFigure(new Point(0, 0), true, true);
      path.LineTo(new Point(width - radius, 0), false, false);
      path.ArcTo(new Point(width - radius, height), new Size(radius, height / 2), 0, false, SweepDirection.Clockwise, false, false);
      path.LineTo(new Point(0, height), false, false);
    }
    shape.Freeze();
    return shape;
  }
}
