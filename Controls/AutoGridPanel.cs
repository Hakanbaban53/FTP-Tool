using System.Windows;
using System.Windows.Controls;
// WinForms is also enabled for this project; pin the WPF meanings of these names.
using Panel = System.Windows.Controls.Panel;
using Size = System.Windows.Size;

namespace FTP_Tool.Controls
{
    /// <summary>
    /// A CSS-grid style container. It behaves like
    /// <c>grid-template-columns: repeat(auto-fit, minmax(MinColumnWidth, 1fr))</c> with a gap.
    /// </summary>
    /// <remarks>
    /// Columns are added while each one stays at least <see cref="MinColumnWidth"/> wide, up to
    /// <see cref="MaxColumns"/>. Children are stretched to the column width, and each row is as
    /// tall as its tallest child, so cards in one row line up. WPF has no built-in equivalent:
    /// WrapPanel does not stretch its children, and UniformGrid has a fixed column count.
    /// Children should have no margin, because the gap replaces it.
    /// </remarks>
    public class AutoGridPanel : Panel
    {
        public static readonly DependencyProperty MinColumnWidthProperty =
            DependencyProperty.Register(nameof(MinColumnWidth), typeof(double), typeof(AutoGridPanel),
                new FrameworkPropertyMetadata(360d,
                    FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

        public static readonly DependencyProperty GapProperty =
            DependencyProperty.Register(nameof(Gap), typeof(double), typeof(AutoGridPanel),
                new FrameworkPropertyMetadata(16d,
                    FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

        public static readonly DependencyProperty MaxColumnsProperty =
            DependencyProperty.Register(nameof(MaxColumns), typeof(int), typeof(AutoGridPanel),
                new FrameworkPropertyMetadata(3,
                    FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

        /// <summary>Smallest width a column may have before the panel drops a column.</summary>
        public double MinColumnWidth
        {
            get => (double)GetValue(MinColumnWidthProperty);
            set => SetValue(MinColumnWidthProperty, value);
        }

        /// <summary>Space between columns and between rows.</summary>
        public double Gap
        {
            get => (double)GetValue(GapProperty);
            set => SetValue(GapProperty, value);
        }

        /// <summary>Upper bound on the number of columns.</summary>
        public int MaxColumns
        {
            get => (int)GetValue(MaxColumnsProperty);
            set => SetValue(MaxColumnsProperty, value);
        }

        /// <summary>
        /// The largest column count whose columns (plus gaps) are each at least
        /// <paramref name="minColumnWidth"/> wide, capped at <paramref name="maxColumns"/>.
        /// Never less than 1.
        /// </summary>
        public static int ColumnCount(double available, double minColumnWidth, double gap, int maxColumns)
        {
            int cap = Math.Max(1, maxColumns);
            if (double.IsNaN(available) || double.IsInfinity(available) || available <= 0) return 1;
            if (minColumnWidth <= 0) return cap;

            int fit = (int)Math.Floor((available + gap) / (minColumnWidth + gap));
            return Math.Clamp(fit, 1, cap);
        }

        protected override Size MeasureOverride(Size constraint)
        {
            // With an unbounded width (for example inside a horizontal ScrollViewer) lay out one column.
            double width = double.IsInfinity(constraint.Width) ? MinColumnWidth : constraint.Width;
            int columns = ColumnCount(width, MinColumnWidth, Gap, MaxColumns);
            double columnWidth = ColumnWidthFor(width, columns);

            var children = VisibleChildren();
            foreach (var child in children)
            {
                child.Measure(new Size(columnWidth, double.PositiveInfinity));
            }

            var rows = RowHeights(children, columns);
            double height = rows.Sum() + Gap * Math.Max(0, rows.Count - 1);
            return new Size(width, height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            int columns = ColumnCount(finalSize.Width, MinColumnWidth, Gap, MaxColumns);
            double columnWidth = ColumnWidthFor(finalSize.Width, columns);

            var children = VisibleChildren();
            var rows = RowHeights(children, columns);

            double y = 0;
            int index = 0;
            foreach (double rowHeight in rows)
            {
                double x = 0;
                for (int c = 0; c < columns && index < children.Count; c++, index++)
                {
                    children[index].Arrange(new Rect(x, y, columnWidth, rowHeight));
                    x += columnWidth + Gap;
                }
                y += rowHeight + Gap;
            }

            return finalSize;
        }

        private List<UIElement> VisibleChildren() =>
            InternalChildren.Cast<UIElement>().Where(c => c.Visibility != Visibility.Collapsed).ToList();

        private double ColumnWidthFor(double width, int columns) =>
            Math.Max(0, (width - Gap * (columns - 1)) / columns);

        private static List<double> RowHeights(List<UIElement> children, int columns)
        {
            var rows = new List<double>();
            for (int start = 0; start < children.Count; start += columns)
            {
                double height = 0;
                int end = Math.Min(start + columns, children.Count);
                for (int i = start; i < end; i++)
                {
                    height = Math.Max(height, children[i].DesiredSize.Height);
                }
                rows.Add(height);
            }
            return rows;
        }
    }
}
