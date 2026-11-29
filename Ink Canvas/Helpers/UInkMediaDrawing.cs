using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;
using System.Xml.Linq;
using InkUInk;
using InkUInk.Model;
using SharpVectors.Converters;
using SharpVectors.Renderers.Wpf;

namespace Ink_Canvas.Helpers
{
    internal static class UInkMediaDrawing
    {
        private static readonly XNamespace Svg = "http://www.w3.org/2000/svg";
        private static readonly HashSet<string> SvgElements = new HashSet<string>(
            "svg g defs path rect circle ellipse line polyline polygon linearGradient radialGradient stop title desc".Split(' '), StringComparer.Ordinal);
        private static readonly HashSet<string> SvgAttributes = new HashSet<string>(
            "id version x y x1 y1 x2 y2 width height d points cx cy r rx ry fx fy fr viewBox preserveAspectRatio transform fill fill-rule fill-opacity stroke stroke-width stroke-opacity stroke-linecap stroke-linejoin stroke-miterlimit stroke-dasharray stroke-dashoffset opacity color gradientTransform gradientUnits spreadMethod offset stop-color stop-opacity".Split(' '), StringComparer.Ordinal);
        private static readonly Regex LocalPaint = new Regex(@"\Aurl\(#[a-zA-Z0-9_.-]+\)\z", RegexOptions.CultureInvariant);

        public static Drawing Create(UInkMedia media, UInkResourceArchive resources, out bool missing)
        {
            var frame = new Rect(0, 0, media.Width.Value, media.Height.Value);
            Drawing source = null;
            Rect sourceBounds = Rect.Empty;
            try
            {
                media.ResourceData = resources?.Read(media.Path);
                if (media.ResourceData != null)
                    source = Decode(media.MimeType, media.ResourceData, out sourceBounds);
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is NotSupportedException ||
                                       ex is ArgumentException || ex is XmlException || ex is FormatException ||
                                       ex is InvalidOperationException || ex is System.Runtime.InteropServices.COMException)
            {
                // MEDIA-6：保留损坏资源的布局，继续绘制同一页其它内容。
            }

            missing = source == null || sourceBounds.IsEmpty || sourceBounds.Width <= 0 || sourceBounds.Height <= 0;
            if (missing)
            {
                var placeholder = new DrawingGroup();
                var border = new Pen(Brushes.Gray, Math.Min(2, Math.Min(frame.Width, frame.Height) / 8));
                using (var context = placeholder.Open())
                {
                    context.DrawRectangle(Brushes.Gainsboro, border, frame);
                    context.DrawLine(border, frame.TopLeft, frame.BottomRight);
                    context.DrawLine(border, frame.TopRight, frame.BottomLeft);
                }
                return placeholder;
            }

            Rect crop = sourceBounds;
            if (media.Crop != null)
            {
                var requested = Rect.Intersect(sourceBounds, new Rect(media.Crop.X, media.Crop.Y, media.Crop.Width, media.Crop.Height));
                if (!requested.IsEmpty && requested.Width > 0 && requested.Height > 0) crop = requested;
            }

            double sx = frame.Width / crop.Width, sy = frame.Height / crop.Height;
            if (media.Fit == 1) sx = sy = Math.Min(sx, sy);
            if (media.Fit == 2) sx = sy = Math.Max(sx, sy);
            if (media.Fit == 3) sx = sy = 1;
            double x = media.Fit == 3 ? 0 : (frame.Width - crop.Width * sx) / 2;
            double y = media.Fit == 3 ? 0 : (frame.Height - crop.Height * sy) / 2;

            var cropped = new DrawingGroup
            {
                Transform = new MatrixTransform(sx, 0, 0, sy, x - crop.X * sx, y - crop.Y * sy),
                ClipGeometry = new RectangleGeometry(crop)
            };
            cropped.Children.Add(source);
            var framed = new DrawingGroup { ClipGeometry = new RectangleGeometry(frame), Opacity = media.Opacity };
            framed.Children.Add(cropped);
            return framed;
        }

        private static Drawing Decode(string mime, byte[] bytes, out Rect bounds)
        {
            bounds = Rect.Empty;
            using (var stream = new MemoryStream(bytes, false))
            {
                switch (mime.ToLowerInvariant())
                {
                    case "image/svg+xml":
                        return ReadSvg(stream, out bounds);
                    case "image/png":
                    case "image/jpeg":
                        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnDemand);
                        if ((mime.Equals("image/png", StringComparison.OrdinalIgnoreCase) && !(decoder is PngBitmapDecoder)) ||
                            (mime.Equals("image/jpeg", StringComparison.OrdinalIgnoreCase) && !(decoder is JpegBitmapDecoder))) return null;
                        var frame = decoder.Frames[0];
                        int width = frame.PixelWidth, height = frame.PixelHeight;
                        if (width <= 0 || height <= 0 || (long)width * height > 16_000_000) return null;
                        var converted = new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
                        var pixels = new byte[width * height * 4];
                        converted.CopyPixels(pixels, width * 4, 0);
                        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, width * 4);
                        bounds = new Rect(0, 0, width, height);
                        return new ImageDrawing(bitmap, bounds);
                    default:
                        return null;
                }
            }
        }

        private static Drawing ReadSvg(Stream stream, out Rect bounds)
        {
            bounds = Rect.Empty;
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1_000_000 };
            XElement root;
            using (var xml = XmlReader.Create(stream, settings))
            {
                var doc = XDocument.Load(xml);
                root = doc.Root;
            }
            if (root?.Name != Svg + "svg") return null;

            int count = 0;
            foreach (var element in root.DescendantsAndSelf())
            {
                if (++count > 10_000 || element.Ancestors().Take(65).Count() > 64 ||
                    element.Name.Namespace != Svg || !SvgElements.Contains(element.Name.LocalName)) return null;
                foreach (var attribute in element.Attributes())
                {
                    if (attribute.IsNamespaceDeclaration) continue;
                    if (attribute.Name.Namespace != XNamespace.None || !SvgAttributes.Contains(attribute.Name.LocalName)) return null;
                    if ((attribute.Name.LocalName == "fill" || attribute.Name.LocalName == "stroke") &&
                        (attribute.Value.IndexOf('(') >= 0 || attribute.Value.Contains("\\")) &&
                        !LocalPaint.IsMatch(attribute.Value) && !Regex.IsMatch(attribute.Value, @"\Argb[a]?\([0-9 ,.%]+\)\z")) return null;
                }
            }

            // 只传给渲染器已筛过的静态 SVG 子集：无 CSS、href、脚本或外部资源。
            using (var reader = new FileSvgReader(new WpfDrawingSettings { IncludeRuntime = false }))
            using (var xml = root.CreateReader())
            {
                var drawing = reader.Read(xml);
                if (drawing == null) return null;
                string viewBox = (string)root.Attribute("viewBox");
                double[] values = (viewBox ?? "").Split(new[] { ' ', ',', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : 0).ToArray();
                double width = SvgSize(root, "width", values.Length == 4 ? values[2] : drawing.Bounds.Width);
                double height = SvgSize(root, "height", values.Length == 4 ? values[3] : drawing.Bounds.Height);
                if (!(width > 0 && height > 0) || width > 100_000 || height > 100_000) return null;
                bounds = new Rect(0, 0, width, height);
                if (values.Length != 4 || !(values[2] > 0 && values[3] > 0)) return drawing;

                // SharpVectors 已映射 viewBox 到 SVG viewport；裁剪使用原始 viewBox 坐标。
                var normalized = new DrawingGroup { Transform = new MatrixTransform(values[2] / width, 0, 0, values[3] / height, values[0], values[1]) };
                normalized.Children.Add(drawing);
                bounds = new Rect(values[0], values[1], values[2], values[3]);
                return normalized;
            }
        }

        private static double SvgSize(XElement element, string name, double fallback)
        {
            string text = ((string)element.Attribute(name))?.Trim();
            if (text?.EndsWith("px", StringComparison.Ordinal) == true) text = text.Substring(0, text.Length - 2);
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : fallback;
        }
    }
}
