using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Linq;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using InkUInk;
using InkUInk.Model;

namespace Ink_Canvas.Helpers
{
    /// <summary>构建 UInk 文档时的参数。</summary>
    public sealed class UInkBuildOptions
    {
        /// <summary>Workspace 类型：0 屏幕批注、1 白板、2 PPT。</summary>
        public int WorkspaceType { get; set; }

        public string WorkspaceName { get; set; }

        /// <summary>PPT 场景的宿主标识（HEXT-8）。</summary>
        public string HostId { get; set; }

        /// <summary>当前显示页（HEXT-10）。</summary>
        public int CurrentPageIndex { get; set; }

        /// <summary>DIP → Device 像素的缩放（高 DPI 下大于 1）。</summary>
        public double DpiScale { get; set; } = 1.0;

        /// <summary>Device（显示器）的物理像素尺寸。</summary>
        public int ScreenWidth { get; set; }

        public int ScreenHeight { get; set; }

        /// <summary>复用已有逻辑文件时传入原 Header.guid（VER-7 / HDR-3）。</summary>
        public string DocumentGuid { get; set; }

        /// <summary>复用已有页面的 pageGuid，按页序对应；缺项时生成新 GUID。</summary>
        public IList<string> PageGuids { get; set; }

        public IList<UInkBackground> Backgrounds { get; set; }
    }

    /// <summary>
    /// WPF 墨迹与 UInk 块之间的转换。
    ///
    /// 笔锋：ICCE 的渲染宽度是 <c>DrawingAttributes.Width × clamp(0.42 + 1.16 × pressure, 0.22, 2.1)</c>
    /// （见 MultiTouchInput.PressureToVisualScale），UInk 要求逐点宽度，因此写入时按同一公式换算成
    /// 每个点的 <c>width</c>，读取时直接用逐点宽度生成覆盖区域。
    ///
    /// 擦除与清空在 ICCE 中是破坏性的（笔画已被切分或删除），所以写出的是「已烘焙」的紧凑内容，
    /// 不需要 Erase Ink / Clear 块——这正好符合 COMPAT-5 的兼容导出结果。
    /// </summary>
    public static class UInkStrokeConverter
    {
        private const double PressureScaleBase = 0.42;
        private const double PressureScaleGain = 1.16;
        private const double PressureScaleMin = 0.22;
        private const double PressureScaleMax = 2.1;

        public static double PressureToVisualScale(float pressure, bool ignorePressure)
        {
            if (ignorePressure) return 1.0;
            return Math.Max(PressureScaleMin, Math.Min(PressureScaleMax, PressureScaleBase + PressureScaleGain * pressure));
        }

        private static uint ToFallback(Color color)
        {
            return ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;
        }

        private static double ToOpacity(Color color)
        {
            return color.A / 255.0;
        }

        private static Color FromFallback(uint fallback, double opacity)
        {
            byte a = (byte)Math.Max(0, Math.Min(255, Math.Round(opacity * 255.0)));
            return Color.FromArgb(a,
                (byte)((fallback >> 16) & 0xFF),
                (byte)((fallback >> 8) & 0xFF),
                (byte)(fallback & 0xFF));
        }

        /// <summary>把一条 WPF 笔画转成 UInk Ink 块。</summary>
        public static UInkInk ToInk(Stroke stroke, uint contentId, uint undoId, double dpiScale = 1.0)
        {
            if (stroke == null) return null;
            if (stroke is RenderedStroke rendered && rendered.HasDrawing && rendered.Source is UInkInk imported)
            {
                Matrix map = rendered.SourceTransform;
                map.Scale(dpiScale, dpiScale);
                double scale = Math.Sqrt(Math.Abs(map.Determinant));
                var copy = (UInkInk)imported.Copy();
                copy.ContentId = contentId;
                copy.UndoId = undoId;
                foreach (var point in copy.Points)
                {
                    Point position = map.Transform(new Point(point.X, point.Y));
                    point.X = position.X;
                    point.Y = position.Y;
                    point.Width *= scale;
                }
                return copy;
            }

            var attributes = stroke.DrawingAttributes;
            bool rectangleNib = attributes.StylusTip == StylusTip.Rectangle;
            bool highlighter = attributes.IsHighlighter;

            // 矩形笔尖：width 是笔尖高度，aspect = 宽 ÷ 高（NIB 尺寸）。
            double baseWidth = rectangleNib ? attributes.Height : attributes.Width;
            if (baseWidth <= 0) baseWidth = 1;

            var ink = new UInkInk
            {
                ContentId = contentId,
                UndoId = undoId,
                InkType = highlighter ? UInkInkType.Highlighter : UInkInkType.Pen,
                Color = new UInkColor(ToFallback(attributes.Color)),
                Opacity = highlighter ? 0.5 : ToOpacity(attributes.Color),
                Texture = 0
            };

            if (rectangleNib)
            {
                ink.Nib = new UInkNib
                {
                    Shape = 1,
                    Aspect = attributes.Height > 0 ? attributes.Width / attributes.Height : 1,
                    Orientation = 0
                };
            }

            foreach (StylusPoint point in stroke.StylusPoints)
            {
                double width = rectangleNib
                    ? baseWidth
                    : baseWidth * PressureToVisualScale(point.PressureFactor, attributes.IgnorePressure);

                ink.Points.Add(new UInkPoint
                {
                    X = point.X * dpiScale,
                    Y = point.Y * dpiScale,
                    Width = Math.Max(0.01, width * dpiScale)
                });
            }

            if (ink.Points.Count == 0) return null;
            return ink;
        }

        /// <summary>把 UInk Ink 块还原成一条 WPF 笔画。</summary>
        public static Stroke ToStroke(UInkInk ink, Matrix transform = default)
        {
            if (ink == null) return null;

            var absolute = ink.Points;
            if (absolute.Count == 0) return null;

            bool rectangleNib = ink.Nib != null && ink.Nib.IsRectangle;
            double width = absolute[0].Width * Math.Sqrt(Math.Abs(transform.Determinant));
            var attributes = new DrawingAttributes
            {
                Color = FromFallback(ink.Color != null ? ink.Color.Fallback : 0, ink.Opacity),
                FitToCurve = false,
                StylusTip = rectangleNib ? StylusTip.Rectangle : StylusTip.Ellipse,
                IgnorePressure = true,
                Height = ClampStylusSize(width),
                Width = ClampStylusSize(rectangleNib ? width * ink.Nib.Aspect : width)
            };
            var points = new StylusPointCollection();
            foreach (var point in absolute)
            {
                Point position = transform.Transform(new Point(point.X, point.Y));
                points.Add(new StylusPoint(position.X, position.Y));
            }
            Geometry coverage = BuildInkCoverage(ink, rectangleNib);
            var drawing = new GeometryDrawing(new SolidColorBrush(attributes.Color), null, coverage);
            return new RenderedStroke(points, attributes, drawing, ink, transform);
        }

        private static Geometry BuildInkCoverage(UInkInk ink, bool rectangleNib)
        {
            var points = ink.Points.Select(p => new Point(p.X, p.Y)).ToArray();
            var directions = new Vector[points.Length];
            Vector next = default;
            for (int i = points.Length - 2; i >= 0; i--)
            {
                Vector delta = points[i + 1] - points[i];
                if (delta.LengthSquared > 0) { delta.Normalize(); next = delta; }
                directions[i] = next;
            }
            int cap = next.LengthSquared == 0 ? 0 : ink.Cap.GetValueOrDefault();
            var path = new StreamGeometry { FillRule = FillRule.Nonzero };
            using (var geometry = path.Open())
            {
                Vector previous = default;
                Point[] previousTip = null;
                for (int i = 0; i < points.Length; i++)
                {
                    Point point = points[i];
                    double radius = ink.Points[i].Width / 2;
                    if (i > 0 && points[i] != points[i - 1])
                    {
                        previous = points[i] - points[i - 1];
                        previous.Normalize();
                    }
                    if (rectangleNib)
                    {
                        Vector axis = new Vector(1, 0);
                        if (ink.Nib.Orientation == 1 && (previous.LengthSquared > 0 || directions[i].LengthSquared > 0))
                        {
                            axis = previous + directions[i];
                            if (axis.LengthSquared == 0) axis = directions[i];
                            axis.Normalize();
                        }
                        Vector x = axis * (radius * ink.Nib.Aspect);
                        Vector y = new Vector(-axis.Y, axis.X) * radius;
                        var tip = new[] { point - x - y, point + x - y, point + x + y, point - x + y };
                        AddFigure(geometry, previousTip == null ? tip : ConvexHull(previousTip.Concat(tip)), true);
                        previousTip = tip;
                        continue;
                    }

                    bool flatStart = i == 0 && (cap == 1 || cap == 2);
                    bool flatEnd = i == points.Length - 1 && (cap == 1 || cap == 2);
                    if (!flatStart && !flatEnd)
                    {
                        var left = point - new Vector(radius, 0);
                        var right = point + new Vector(radius, 0);
                        var size = new Size(radius, radius);
                        geometry.BeginFigure(left, true, true);
                        geometry.ArcTo(right, size, 0, false, SweepDirection.Clockwise, true, false);
                        geometry.ArcTo(left, size, 0, false, SweepDirection.Clockwise, true, false);
                    }
                    if (i == 0 || point == points[i - 1]) continue;
                    Point start = points[i - 1];
                    double startRadius = ink.Points[i - 1].Width / 2;
                    Vector normal = new Vector(-previous.Y, previous.X);
                    bool flatFront = i == 1 && (cap == 1 || cap == 2);
                    if (cap == 1 && flatFront) start -= previous * startRadius;
                    if (cap == 1 && flatEnd) point += previous * radius;
                    double slope = (startRadius - radius) / (point - start).Length;
                    if (flatFront || flatEnd) slope = 0;
                    if (Math.Abs(slope) >= 1) continue;
                    Vector margin = normal * Math.Sqrt(1 - slope * slope);
                    Vector tangent = previous * slope;
                    AddFigure(geometry, new[] { start + (tangent - margin) * startRadius, point + (tangent - margin) * radius,
                        point + (tangent + margin) * radius, start + (tangent + margin) * startRadius }, true);
                }
            }
            return path;
        }

        private static Point[] ConvexHull(IEnumerable<Point> points)
        {
            var sorted = points.OrderBy(p => p.X).ThenBy(p => p.Y).ToArray();
            var hull = new List<Point>();
            void AddHalf(IEnumerable<Point> half)
            {
                int first = hull.Count;
                foreach (Point point in half)
                {
                    while (hull.Count > first + 1 && Vector.CrossProduct(hull[hull.Count - 1] - hull[hull.Count - 2], point - hull[hull.Count - 1]) <= 0)
                        hull.RemoveAt(hull.Count - 1);
                    hull.Add(point);
                }
                hull.RemoveAt(hull.Count - 1);
            }
            AddHalf(sorted);
            AddHalf(sorted.Reverse());
            return hull.ToArray();
        }

        private static void AddFigure(StreamGeometryContext geometry, Point[] points, bool closed)
        {
            geometry.BeginFigure(points[0], closed, closed);
            for (int i = 1; i < points.Length; i++) geometry.LineTo(points[i], true, false);
        }

        private static double ClampStylusSize(double size)
            => Math.Max(DrawingAttributes.MinWidth, Math.Min(DrawingAttributes.MaxWidth, size));

        /// <summary>分别绘制 Shape 的填充、描边和端头。</summary>
        public static StrokeCollection ToStrokes(UInkShape shape, Matrix transform = default)
        {
            if (shape == null || shape.Geometry == null) return null;

            var result = new StrokeCollection();
            var points = BuildShapePoints(shape);
            if (points == null || points.Count < 2) return result;

            bool closed = shape.ShapeType != UInkShapeType.Line && shape.ShapeType != UInkShapeType.Polyline;
            var positions = points.Select(p => new Point(p.X, p.Y)).ToArray();
            Geometry outline = ShapeOutline(shape, positions, closed);
            Brush fill = closed && shape.Fill != null ? new SolidColorBrush(FromFallback(shape.Fill.Color?.Fallback ?? 0, shape.Fill.Opacity)) : null;
            var style = shape.Stroke;
            Pen pen = null;
            if (style != null)
            {
                PenLineCap cap = style.LineCap == 1 ? PenLineCap.Square : style.LineCap == 2 ? PenLineCap.Flat : PenLineCap.Round;
                pen = new Pen(new SolidColorBrush(FromFallback(style.Color?.Fallback ?? 0, style.Opacity)), style.Width)
                {
                    StartLineCap = cap, EndLineCap = cap, DashCap = cap, MiterLimit = 4,
                    LineJoin = style.LineJoin == 1 ? PenLineJoin.Miter : style.LineJoin == 2 ? PenLineJoin.Bevel : PenLineJoin.Round
                };
                if (style.DashArray != null && style.DashArray.Sum() > 0)
                    pen.DashStyle = new DashStyle(style.DashArray.Select(d => d / style.Width), style.DashOffset / style.Width);
            }
            var drawing = new DrawingGroup();
            drawing.Children.Add(new GeometryDrawing(fill, pen, outline));
            if (!closed && pen != null)
            {
                if (style.StartMarker == 1) AddArrow(drawing, pen, positions);
                if (style.EndMarker == 1) AddArrow(drawing, pen, positions.Reverse());
            }
            double width = ClampStylusSize((style?.Width ?? 1.0) * Math.Sqrt(Math.Abs(transform.Determinant)));
            var attributes = new DrawingAttributes
            {
                Color = ((pen?.Brush ?? fill) as SolidColorBrush)?.Color ?? Colors.Transparent,
                Width = width,
                Height = width,
                IgnorePressure = true
            };
            var collection = new StylusPointCollection();
            foreach (Point point in positions)
            {
                Point position = transform.Transform(point);
                collection.Add(new StylusPoint(position.X, position.Y));
            }
            result.Add(new RenderedStroke(collection, attributes, drawing, shape, transform));
            return result;
        }

        private static Geometry ShapeOutline(UInkShape shape, Point[] points, bool closed)
        {
            var g = shape.Geometry;
            if (shape.ShapeType == UInkShapeType.Rectangle || shape.ShapeType == UInkShapeType.Square ||
                shape.ShapeType == UInkShapeType.Ellipse || shape.ShapeType == UInkShapeType.Circle)
            {
                double w = g.Width ?? g.Size ?? 2 * g.Radius.GetValueOrDefault();
                double h = g.Height ?? g.Size ?? 2 * g.Radius.GetValueOrDefault();
                var box = new Rect(g.CenterX.Value - w / 2, g.CenterY.Value - h / 2, w, h);
                var rotate = new RotateTransform(g.Rotation * 180 / Math.PI, g.CenterX.Value, g.CenterY.Value);
                if (shape.ShapeType == UInkShapeType.Ellipse || shape.ShapeType == UInkShapeType.Circle)
                    return new EllipseGeometry(box) { Transform = rotate };
                return new RectangleGeometry(box, g.CornerRadiusX.GetValueOrDefault(), g.CornerRadiusY.GetValueOrDefault(), rotate);
            }
            var path = new StreamGeometry { FillRule = FillRule.Nonzero };
            using (var geometry = path.Open()) AddFigure(geometry, points, closed);
            return path;
        }

        private static void AddArrow(DrawingGroup drawing, Pen pen, IEnumerable<Point> positions)
        {
            Point tip = positions.First();
            foreach (Point point in positions.Skip(1))
            {
                Vector direction = point - tip;
                if (direction.LengthSquared == 0) continue;
                direction.Normalize();
                Vector wing = new Vector(-direction.Y, direction.X) * pen.Thickness * 1.5;
                Point basePoint = tip + direction * pen.Thickness * 3;
                var outline = new StreamGeometry();
                using (var geometry = outline.Open()) AddFigure(geometry, new[] { basePoint + wing, tip, basePoint - wing }, false);
                var solid = pen.Clone();
                solid.DashStyle = DashStyles.Solid;
                drawing.Children.Add(new GeometryDrawing(null, solid, outline));
                return;
            }
        }

        private static readonly ConditionalWeakTable<StylusPointCollection, MatrixTransform> SavedDrawingTransforms =
            new ConditionalWeakTable<StylusPointCollection, MatrixTransform>();

        internal static StylusPointCollection CapturePoints(Stroke stroke)
        {
            var points = stroke.StylusPoints.Clone();
            if (stroke is RenderedStroke rendered && rendered.HasDrawing)
                SavedDrawingTransforms.Add(points, new MatrixTransform(rendered.SourceTransform));
            return points;
        }

        internal static void RestorePoints(Stroke stroke, StylusPointCollection points)
        {
            if (stroke is RenderedStroke rendered && SavedDrawingTransforms.TryGetValue(points, out var transform))
                rendered.RestoreDrawing(points.Clone(), transform.Value);
            else
                stroke.StylusPoints = points;
        }

        private sealed class RenderedStroke : Stroke
        {
            private readonly Drawing drawing;
            private bool transforming;

            public RenderedStroke(StylusPointCollection points, DrawingAttributes attributes, Drawing drawing, UInkBlock source, Matrix transform)
                : base(points, attributes)
            {
                drawing.Freeze();
                this.drawing = drawing;
                Source = source;
                SourceTransform = transform;
                HasDrawing = true;
            }

            public UInkBlock Source { get; }
            public Matrix SourceTransform { get; private set; }
            public bool HasDrawing { get; private set; }
            public object UndoGroup { get; set; }

            protected override void DrawCore(DrawingContext context, DrawingAttributes attributes)
            {
                if (!HasDrawing) { base.DrawCore(context, attributes); return; }
                context.PushTransform(new MatrixTransform(SourceTransform));
                context.DrawDrawing(drawing);
                context.Pop();
            }

            public override Rect GetBounds() => HasDrawing && !drawing.Bounds.IsEmpty
                ? new MatrixTransform(SourceTransform).TransformBounds(drawing.Bounds) : base.GetBounds();

            public override void Transform(Matrix matrix, bool applyToStylusTip)
            {
                if (!HasDrawing) { base.Transform(matrix, applyToStylusTip); return; }
                Matrix before = SourceTransform;
                SourceTransform = Matrix.Multiply(before, matrix);
                transforming = true;
                try { base.Transform(matrix, applyToStylusTip); }
                catch { SourceTransform = before; throw; }
                finally { transforming = false; }
            }

            public void RestoreDrawing(StylusPointCollection points, Matrix matrix)
            {
                SourceTransform = matrix;
                HasDrawing = true;
                transforming = true;
                try { StylusPoints = points; }
                finally { transforming = false; }
            }

            protected override void OnStylusPointsReplaced(StylusPointsReplacedEventArgs e)
            {
                // WPF 的逐点擦除用截短后的点替换原轨迹。
                if (!transforming) HasDrawing = false;
                base.OnStylusPointsReplaced(e);
            }

            protected override void OnStylusPointsChanged(EventArgs e)
            {
                if (!transforming) HasDrawing = false;
                base.OnStylusPointsChanged(e);
            }
        }

        private static UInkBlock ToBlock(Stroke stroke, uint id, uint undoId, double dpiScale)
        {
            if (!(stroke is RenderedStroke rendered) || !rendered.HasDrawing || rendered.Source is UInkInk)
                return ToInk(stroke, id, undoId, dpiScale);

            Matrix map = rendered.SourceTransform;
            map.Scale(dpiScale, dpiScale);
            var block = rendered.Source.Copy();
            block.ContentId = id;
            block.UndoId = undoId;
            if (block is UInkMedia media)
            {
                media.Transform = new[] { map.M11, map.M12, map.M21, map.M22, map.OffsetX, map.OffsetY };
                if (media.ResourceData != null)
                {
                    using (var hash = SHA256.Create())
                        media.Path = "media/" + BitConverter.ToString(hash.ComputeHash(media.ResourceData)).Replace("-", "").ToLowerInvariant();
                }
                return media;
            }

            var shape = (UInkShape)block;
            double scale = Math.Sqrt(Math.Abs(map.Determinant));
            var geometry = shape.Geometry;
            for (int i = 0; i < geometry.Points.Count; i++)
            {
                var point = geometry.Points[i];
                var position = map.Transform(new Point(point.X, point.Y));
                geometry.Points[i] = new UInkGeomPoint { X = position.X, Y = position.Y };
            }
            if (geometry.CenterX.HasValue && geometry.CenterY.HasValue)
            {
                var center = map.Transform(new Point(geometry.CenterX.Value, geometry.CenterY.Value));
                geometry.CenterX = center.X;
                geometry.CenterY = center.Y;
                geometry.Rotation += Math.Atan2(map.M12, map.M11);
                geometry.Width *= scale;
                geometry.Height *= scale;
                geometry.Size *= scale;
                geometry.Radius *= scale;
                geometry.CornerRadiusX *= scale;
                geometry.CornerRadiusY *= scale;
            }
            if (shape.Stroke != null)
            {
                shape.Stroke.Width *= scale;
                shape.Stroke.DashOffset *= scale;
                shape.Stroke.DashArray = shape.Stroke.DashArray?.Select(d => d * scale).ToArray();
            }
            // 画布映射改变几何坐标；预设构造参数不能沿用。
            shape.Object = null;
            return shape;
        }

        internal static Brush BackgroundBrush(UInkBackground background)
        {
            if (background?.Color == null) return Brushes.Transparent;
            var color = FromFallback(background.Color.Fallback, 1);
            var fill = new SolidColorBrush(color);
            if (background.Pattern != 1 && background.Pattern != 2) return fill;

            const double size = 20;
            Color mark = color.R + color.G + color.B > 384 ? Color.FromArgb(64, 0, 0, 0) : Color.FromArgb(75, 255, 255, 255);
            var pattern = new SolidColorBrush(mark);
            var tile = new DrawingGroup();
            using (var context = tile.Open())
            {
                context.DrawRectangle(fill, null, new Rect(0, 0, size, size));
                if (background.Pattern == 1) context.DrawEllipse(pattern, null, new Point(size / 2, size / 2), 1, 1);
                else
                {
                    context.DrawRectangle(pattern, null, new Rect(0, 0, size, 1));
                    context.DrawRectangle(pattern, null, new Rect(0, 1, 1, size - 1));
                }
            }
            var brush = new DrawingBrush(tile) { TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, size, size) };
            brush.Freeze();
            return brush;
        }

        private static List<UInkGeomPoint> BuildShapePoints(UInkShape shape)
        {
            var geometry = shape.Geometry;
            var points = new List<UInkGeomPoint>();
            double cx, cy;

            switch (shape.ShapeType)
            {
                case UInkShapeType.Line:
                case UInkShapeType.Polyline:
                    foreach (var p in geometry.Points) points.Add(new UInkGeomPoint { X = p.X, Y = p.Y });
                    return points;

                case UInkShapeType.Polygon:
                    foreach (var p in geometry.Points) points.Add(new UInkGeomPoint { X = p.X, Y = p.Y });
                    if (points.Count > 0) points.Add(new UInkGeomPoint { X = points[0].X, Y = points[0].Y });
                    return points;

                case UInkShapeType.Rectangle:
                {
                    cx = geometry.CenterX ?? 0;
                    cy = geometry.CenterY ?? 0;
                    double hw = (geometry.Width ?? 0) / 2;
                    double hh = (geometry.Height ?? 0) / 2;
                    AddRotatedRect(points, cx, cy, hw, hh, geometry.Rotation);
                    return points;
                }

                case UInkShapeType.Square:
                {
                    cx = geometry.CenterX ?? 0;
                    cy = geometry.CenterY ?? 0;
                    double half = (geometry.Size ?? 0) / 2;
                    AddRotatedRect(points, cx, cy, half, half, geometry.Rotation);
                    return points;
                }

                case UInkShapeType.Ellipse:
                {
                    cx = geometry.CenterX ?? 0;
                    cy = geometry.CenterY ?? 0;
                    AddEllipse(points, cx, cy, (geometry.Width ?? 0) / 2, (geometry.Height ?? 0) / 2, geometry.Rotation);
                    return points;
                }

                case UInkShapeType.Circle:
                    AddEllipse(points, geometry.CenterX ?? 0, geometry.CenterY ?? 0,
                               geometry.Radius ?? 0, geometry.Radius ?? 0, 0);
                    return points;
            }

            return null;
        }

        private static void AddRotatedRect(List<UInkGeomPoint> points, double cx, double cy, double hw, double hh, double rotation)
        {
            var corners = new[]
            {
                new Point(-hw, -hh), new Point(hw, -hh), new Point(hw, hh), new Point(-hw, hh), new Point(-hw, -hh)
            };

            double cos = Math.Cos(rotation), sin = Math.Sin(rotation);
            foreach (var corner in corners)
            {
                points.Add(new UInkGeomPoint
                {
                    X = cx + corner.X * cos - corner.Y * sin,
                    Y = cy + corner.X * sin + corner.Y * cos
                });
            }
        }

        private static void AddEllipse(List<UInkGeomPoint> points, double cx, double cy, double rx, double ry, double rotation)
        {
            const int segments = 64;
            double cos = Math.Cos(rotation), sin = Math.Sin(rotation);

            for (int i = 0; i <= segments; i++)
            {
                double angle = 2 * Math.PI * i / segments;
                double x = rx * Math.Cos(angle);
                double y = ry * Math.Sin(angle);
                points.Add(new UInkGeomPoint
                {
                    X = cx + x * cos - y * sin,
                    Y = cy + x * sin + y * cos
                });
            }
        }

        /// <summary>把一组页面（每页一个 StrokeCollection）构建成 UInk 文档。</summary>
        public static UInkDocument Build(IList<StrokeCollection> pages, UInkBuildOptions options)
        {
            if (pages == null) throw new ArgumentNullException(nameof(pages));
            options = options ?? new UInkBuildOptions();

            var document = new UInkDocument
            {
                Header = new UInkHeader
                {
                    Version = 11,
                    Guid = string.IsNullOrEmpty(options.DocumentGuid) ? Guid.NewGuid().ToString("D") : options.DocumentGuid,
                    Time = (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                }
            };

            int screenWidth = options.ScreenWidth > 0 ? options.ScreenWidth : 1920;
            int screenHeight = options.ScreenHeight > 0 ? options.ScreenHeight : 1080;

            string deviceGuid = Guid.NewGuid().ToString("D");
            string workspaceGuid = Guid.NewGuid().ToString("D");

            var extension = new UInkHeaderExtension();
            extension.Devices.Add(new UInkDevice
            {
                Guid = deviceGuid,
                DeviceType = 0,
                Name = "Display",
                X = 0,
                Y = 0,
                Width = (uint)screenWidth,
                Height = (uint)screenHeight
            });
            extension.Workspaces.Add(new UInkWorkspace
            {
                Guid = workspaceGuid,
                WorkspaceType = options.WorkspaceType,
                Name = options.WorkspaceName,
                HostId = options.HostId,
                CurrentPageIndex = (uint)Math.Max(0, options.CurrentPageIndex)
            });
            document.Extension = extension;
            document.Devices.AddRange(extension.Devices);
            document.Workspaces.AddRange(extension.Workspaces);

            // UInk 默认视口使用设备像素，导出时直接把 WPF DIP 转成像素。
            for (int pageIndex = 0; pageIndex < pages.Count; pageIndex++)
            {
                string pageGuid = options.PageGuids != null && pageIndex < options.PageGuids.Count
                                  && UInkValues.IsUuid(options.PageGuids[pageIndex])
                    ? options.PageGuids[pageIndex]
                    : Guid.NewGuid().ToString("D");

                var canvas = new UInkCanvas
                {
                    WorkspaceGuid = workspaceGuid,
                    DeviceGuid = deviceGuid,
                    PageGuid = pageGuid,
                    PageIndex = (uint)pageIndex,
                    PageNumber = (uint)(pageIndex + 1),
                    Background = options.Backgrounds != null && pageIndex < options.Backgrounds.Count ? options.Backgrounds[pageIndex] : null,
                    LayerIndex = 0,
                    LayerNumber = 0,
                    // PPT 场景按页码绑定：没有 SlideID 时写 binding = 1（CANVAS-13）。
                    Binding = options.WorkspaceType == UInkWorkspaceType.Presentation ? 1 : 0
                };

                var layer = new UInkLayer { Canvas = canvas };
                var strokes = pages[pageIndex] ?? new StrokeCollection();

                uint contentId = 0;
                uint undoId = 0;
                object previousGroup = null;
                foreach (Stroke stroke in strokes)
                {
                    object group = (stroke as RenderedStroke)?.UndoGroup;
                    if (contentId > 0 && (group == null || !ReferenceEquals(group, previousGroup))) undoId++;
                    var block = ToBlock(stroke, contentId, undoId, options.DpiScale);
                    if (block == null) continue;
                    layer.Blocks.Add(block);
                    previousGroup = group;
                    contentId++;
                }

                var page = new UInkPage
                {
                    WorkspaceGuid = workspaceGuid,
                    DeviceGuid = deviceGuid,
                    PageGuid = pageGuid,
                    PageIndex = (uint)pageIndex,
                    PageNumber = (uint)(pageIndex + 1)
                };
                page.Layers.Add(layer);
                document.Pages.Add(page);
            }

            return document;
        }

        /// <summary>把 UInk 文档的一页转换为 StrokeCollection。</summary>
        public static StrokeCollection ToStrokeCollection(UInkPage page, out string warning, double dpiScale = 1.0,
            UInkResourceArchive resources = null, List<StrokeCollection> undoGroups = null)
        {
            warning = null;
            var result = new StrokeCollection();
            if (page == null) return result;

            // CANVAS-8：其余图层继承第 0 层的视口；WPF 再把设备像素换算成 DIP。
            var viewport = page.PrimaryCanvas?.Viewport;
            double scale = (viewport?.Scale ?? 1.0) / dpiScale;
            var transform = new Matrix(scale, 0, 0, scale, -(viewport?.X ?? 0) * scale, -(viewport?.Y ?? 0) * scale);

            bool skippedErase = false;
            bool missingResources = false;

            foreach (var layer in page.Layers)
            {
                int lastClear = -1;
                for (int i = 0; i < layer.Blocks.Count; i++)
                    if (layer.Blocks[i] is UInkClear) lastClear = i;

                // CLEAR-7：未实现 Inkeys 附加级的读取器只显示最后一个 Clear 之后的内容。
                StrokeCollection group = null;
                object groupKey = null;
                uint? previousUndo = null;
                for (int i = lastClear + 1; i < layer.Blocks.Count; i++)
                {
                    var block = layer.Blocks[i];

                    Stroke stroke = null;
                    if (block is UInkInk ink)
                    {
                        if (ink.InkType == UInkInkType.Erase)
                        {
                            // INK-11：不支持 Inkeys 附加级时必须跳过 Erase Ink。
                            skippedErase = true;
                            continue;
                        }

                        stroke = ToStroke(ink, transform);
                    }
                    else if (block is UInkShape shape)
                    {
                        var strokes = ToStrokes(shape, transform);
                        if (strokes?.Count > 0) stroke = strokes[0];
                    }
                    else if (block is UInkMedia media)
                    {
                        if (media.Width.GetValueOrDefault() <= 0 || media.Height.GetValueOrDefault() <= 0)
                        {
                            missingResources = true;
                            continue;
                        }
                        var resource = (UInkMedia)media.Copy();
                        var drawing = UInkMediaDrawing.Create(resource, resources, out bool missing);
                        missingResources |= missing;
                        Matrix map = Matrix.Identity;
                        if (media.Transform?.Length == 6)
                        {
                            var m = media.Transform;
                            map = new Matrix(m[0], m[1], m[2], m[3], m[4], m[5]);
                        }
                        map.Append(transform);
                        var points = new StylusPointCollection();
                        double w = media.Width.Value, h = media.Height.Value;
                        foreach (Point corner in new[] { new Point(0, 0), new Point(w, 0), new Point(w, h), new Point(0, h), new Point(0, 0) })
                        {
                            Point p = map.Transform(corner);
                            points.Add(new StylusPoint(p.X, p.Y));
                        }
                        stroke = new RenderedStroke(points, new DrawingAttributes(), drawing, resource, map);
                    }
                    if (stroke == null) continue;
                    if (previousUndo != block.UndoId)
                    {
                        groupKey = new object();
                        if (undoGroups != null)
                        {
                            group = new StrokeCollection();
                            undoGroups.Add(group);
                        }
                    }
                    previousUndo = block.UndoId;
                    group?.Add(stroke);
                    if (stroke is RenderedStroke rendered) rendered.UndoGroup = groupKey;
                    result.Add(stroke);
                }
            }

            if (skippedErase) warning = "文件使用了 UInk 的橡皮轨迹（Erase Ink），当前版本按规范跳过，显示结果可能与原软件不同";
            if (missingResources) warning = (warning == null ? "" : warning + "；") + "部分 UInk 媒体缺失或不受支持，已保留其位置";
            return result;
        }
    }
}
