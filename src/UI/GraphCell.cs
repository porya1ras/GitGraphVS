using System.Linq;
using System.Windows;
using System.Windows.Media;
using GitGraph.Core;

namespace GitGraph.UI
{
    /// <summary>Draws the graph for one row. Only rows on screen exist, so the cost does not grow with the history.</summary>
    public sealed class GraphCell : FrameworkElement
    {
        private const double LaneWidth = 14, Margin0 = 9, Radius = 4;

        private static readonly Brush[] Brushes = new[]
        {
            "#2F8FE0", "#D9549B", "#3FA34D", "#E0862A", "#9A6BDB", "#1FA6A6", "#D2504B", "#A8922A", "#6C7FD8", "#7E9C3A"
        }.Select(c => { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c)); b.Freeze(); return (Brush)b; }).ToArray();
        private static readonly Pen[] Solid = Brushes.Select(b => MakePen(b, null)).ToArray();
        private static readonly Pen[] Dashed = Brushes.Select(b => MakePen(b, new DashStyle(new double[] { 2, 2 }, 0))).ToArray();

        public static readonly DependencyProperty RowProperty = DependencyProperty.Register(nameof(Row), typeof(HistoryRow), typeof(GraphCell),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty HoleProperty = DependencyProperty.Register(nameof(Hole), typeof(Brush), typeof(GraphCell),
            new FrameworkPropertyMetadata(System.Windows.Media.Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

        public GraphCell() => ClipToBounds = true;

        public HistoryRow? Row { get => (HistoryRow?)GetValue(RowProperty); set => SetValue(RowProperty, value); }
        /// <summary>Fills the dot of the current commit.</summary>
        public Brush Hole { get => (Brush)GetValue(HoleProperty); set => SetValue(HoleProperty, value); }

        public static double WidthFor(int lanes) => Margin0 * 2 + (lanes - 1) * LaneWidth;

        private static Pen MakePen(Brush brush, DashStyle? dash)
        {
            var pen = new Pen(brush, 2);
            if (dash != null) { pen.DashStyle = dash; pen.DashCap = PenLineCap.Flat; }
            pen.Freeze();
            return pen;
        }

        private static double X(int lane) => Margin0 + lane * LaneWidth;

        protected override void OnRender(DrawingContext dc)
        {
            HistoryRow? row = Row;
            if (row == null) return;
            double height = ActualHeight, middle = height / 2;
            foreach (GraphLine line in row.Graph.Lines)
            {
                if (X(System.Math.Min(line.From, line.To)) > ActualWidth) continue;
                Pen pen = (line.Dashed ? Dashed : Solid)[line.Color % Solid.Length];
                double top = line.Part == LinePart.BottomHalf ? middle : 0, bottom = line.Part == LinePart.TopHalf ? middle : height;
                var start = new Point(X(line.From), top);
                var end = new Point(X(line.To), bottom);
                if (line.From == line.To) { dc.DrawLine(pen, start, end); continue; }
                // Vertical where it meets the next row, horizontal where it meets the dot.
                Point corner = line.Part == LinePart.TopHalf ? new Point(start.X, end.Y) : new Point(end.X, start.Y);
                var curve = new StreamGeometry();
                using (StreamGeometryContext g = curve.Open()) { g.BeginFigure(start, false, false); g.QuadraticBezierTo(corner, end, true, false); }
                curve.Freeze();
                dc.DrawGeometry(null, pen, curve);
            }

            var center = new Point(X(row.Graph.Lane), middle);
            int color = row.Graph.Color % Brushes.Length;
            if (row.Commit.Kind == CommitKind.Stash) dc.DrawRectangle(Hole, Solid[color], new Rect(center.X - Radius, center.Y - Radius, Radius * 2, Radius * 2));
            else if (row.IsHead || row.Commit.Kind == CommitKind.Uncommitted) dc.DrawEllipse(Hole, Solid[color], center, Radius, Radius);
            else dc.DrawEllipse(Brushes[color], null, center, row.Commit.IsMerge ? Radius - 1 : Radius, row.Commit.IsMerge ? Radius - 1 : Radius);
        }
    }
}
