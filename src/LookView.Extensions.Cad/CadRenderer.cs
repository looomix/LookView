using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CSMath;
using SkiaSharp;
using AcadColor = ACadSharp.Color;

namespace LookView.Extensions.Cad;

public sealed class CadRenderStats
{
    public int Width { get; set; }
    public int Height { get; set; }
    public int Entities { get; set; }
    public int Layers { get; set; }
    public int Primitives { get; set; }
    public double MinX { get; set; }
    public double MinY { get; set; }
    public double MaxX { get; set; }
    public double MaxY { get; set; }
    public int SkippedEntities { get; set; }
}

/// <summary>
/// Lightweight DWG/DXF model-space renderer built on ACadSharp + SkiaSharp.
/// It extracts painting primitives in WCS and rasterises them to a PNG (fit-to-extents).
/// </summary>
public static class CadRenderer
{
    public static bool TryRender(string inputPath, string outputPath, int maxDim, bool darkTheme,
        out CadRenderStats? stats, out string? error, string? layoutName = null)
    {
        stats = null;
        error = null;
        try
        {
            var ext = Path.GetExtension(inputPath).ToLowerInvariant();
            CadDocument doc;
            if (ext == ".dwg")
                doc = DwgReader.Read(inputPath, (_, _) => { });
            else if (ext == ".dxf")
                doc = DxfReader.Read(inputPath, (_, _) => { });
            else
            {
                error = "不支持的 CAD 文件类型（仅支持 DWG / DXF）";
                return false;
            }

            var builder = new Builder(doc, darkTheme, maxDim, layoutName);
            builder.Collect();
            return builder.Rasterize(outputPath, maxDim, darkTheme, out stats, out error);
        }
        catch (Exception ex)
        {
            error = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    /// <summary>Lists the named paper-space layouts of a drawing (model space is always available and not listed).</summary>
    public static bool ListLayouts(string inputPath, out List<string> layouts, out string? error)
    {
        layouts = new List<string>();
        error = null;
        try
        {
            var ext = Path.GetExtension(inputPath).ToLowerInvariant();
            CadDocument doc;
            if (ext == ".dwg") doc = DwgReader.Read(inputPath, (_, _) => { });
            else if (ext == ".dxf") doc = DxfReader.Read(inputPath, (_, _) => { });
            else { error = "不支持的 CAD 文件类型（仅支持 DWG / DXF）"; return false; }

            try
            {
                foreach (var layout in doc.Layouts)
                {
                    if (layout is null || string.IsNullOrWhiteSpace(layout.Name)) continue;
                    bool isModel = !layout.IsPaperSpace;
                    if (isModel) continue;
                    if (!layouts.Contains(layout.Name, StringComparer.OrdinalIgnoreCase)) layouts.Add(layout.Name);
                }
            }
            catch { /* drawings without a layout dictionary */ }
            return true;
        }
        catch (Exception ex)
        {
            error = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    private sealed class Builder
    {
        private const int MaxDepth = 12;
        private const int MaxPrimitives = 400_000;

        private readonly CadDocument _doc;
        private readonly bool _dark;
        private readonly int _maxDim;
        private readonly string? _layoutName;
        private readonly PrimitiveBucket _bucket = new();
        private double[]? _currentDash;
        private bool _layoutMissing;
        private readonly HashSet<string> _layerNames = new(StringComparer.OrdinalIgnoreCase);
        private readonly SKTypeface _typeface;
        private readonly float _widthScale;

        private int _entityCount;
        private int _skipped;
        private double _minX = double.MaxValue, _minY = double.MaxValue;
        private double _maxX = double.MinValue, _maxY = double.MinValue;

        public Builder(CadDocument doc, bool dark, int maxDim, string? layoutName = null)
        {
            _doc = doc;
            _dark = dark;
            _maxDim = maxDim;
            _layoutName = layoutName;
            _widthScale = Math.Max(1f, maxDim / 2400f);
            _typeface = SKTypeface.FromFamilyName("Microsoft YaHei UI")
                         ?? SKTypeface.FromFamilyName("Arial")
                         ?? SKTypeface.Default;
        }

        private static bool IsModelSpaceName(string? name) =>
            string.IsNullOrWhiteSpace(name)
            || string.Equals(name, "Model", StringComparison.OrdinalIgnoreCase)
            || name == "模型" || name == "模型空间";

        public void Collect()
        {
            IEnumerable<Entity>? entities = null;
            if (IsModelSpaceName(_layoutName))
            {
                entities = _doc.ModelSpace?.Entities;
            }
            else
            {
                // Paper-space layout: entities live in the layout's associated block record.
                bool found = false;
                try
                {
                    foreach (var layout in _doc.Layouts)
                    {
                        if (layout is null || !string.Equals(layout.Name, _layoutName, StringComparison.OrdinalIgnoreCase)) continue;
                        found = true;
                        var block = layout.AssociatedBlock;
                        if (block?.Entities is not null) entities = block.Entities;
                        break;
                    }
                }
                catch { /* ignore malformed layout dictionaries */ }

                if (!found)
                {
                    _layoutMissing = true;
                    return;
                }
                if (entities is null)
                {
                    // Layout exists but has no dedicated block: fall back to the active paper space.
                    try { entities = _doc.PaperSpace?.Entities; } catch { entities = null; }
                }
            }
            if (entities is null) return;
            foreach (var entity in entities)
            {
                VisitEntity(entity, Affine.Identity, null, 0, null);
                if (_bucket.Count >= MaxPrimitives) break;
            }
        }

        private bool IsVisible(Entity e, Layer? layer)
        {
            if (e.IsInvisible) return false;
            if (layer is not null)
            {
                if (!layer.IsOn) return false;
                if (!layer.PlotFlag) return false;
                if (layer.Flags.HasFlag(LayerFlags.Frozen)) return false;
                if (string.Equals(layer.Name, "Defpoints", StringComparison.OrdinalIgnoreCase)) return false;
            }
            return true;
        }

        private Layer? EffectiveLayer(Entity e, Layer? parentLayer)
        {
            Layer? own = null;
            try { own = e.Layer; } catch { /* broken layer reference */ }
            if (own is null) return parentLayer;
            if (parentLayer is not null && string.Equals(own.Name, "0", StringComparison.Ordinal)) return parentLayer;
            return own;
        }

        private SKColor ResolveColor(Entity e, Layer? layer, SKColor? blockColor)
        {
            AcadColor color;
            try { color = e.Color; } catch { color = AcadColor.FromTrueColor(0xFFFFFF); }

            if (color.IsByBlock && blockColor.HasValue) return blockColor.Value;
            if (color.IsByBlock) color = AcadColor.FromTrueColor(0xFFFFFF);
            if (color.IsByLayer)
            {
                AcadColor lc = AcadColor.FromTrueColor(0xFFFFFF);
                if (layer is not null)
                {
                    try { lc = layer.Color; } catch { /* ignore */ }
                }
                color = lc;
            }
            if (color.IsByLayer || color.IsByBlock) return ToSkColor(AcadColor.FromTrueColor(0xFFFFFF));

            if (color.IsTrueColor) return new SKColor(color.R, color.G, color.B);
            int index = color.Index;
            if (index < 1 || index > 255) index = 7;
            try
            {
                if (index == 7 && _dark) return new SKColor(0xEA, 0xEC, 0xF0);
                var rgb = AcadColor.GetIndexRGB((byte)index);
                if (rgb.Length >= 3)
                {
                    byte r = rgb[0], g = rgb[1], b = rgb[2];
                    if (_dark && r + g + b < 90)
                    {
                        // Keep very dark CAD colours readable on the dark canvas.
                        r = (byte)Math.Min(255, r + 70);
                        g = (byte)Math.Min(255, g + 70);
                        b = (byte)Math.Min(255, b + 70);
                    }
                    return new SKColor(r, g, b);
                }
            }
            catch
            {
                // fall through
            }
            return new SKColor(0xEA, 0xEC, 0xF0);
        }

        private SKColor ToSkColor(AcadColor c) => c.IsTrueColor ? new SKColor(c.R, c.G, c.B) : new SKColor(0xEA, 0xEC, 0xF0);

        private float ResolveWidth(Entity e, Layer? layer)
        {
            LineWeightType lw;
            try { lw = e.LineWeight; } catch { lw = LineWeightType.ByLayer; }
            if (lw is LineWeightType.ByLayer or LineWeightType.ByBlock or LineWeightType.Default)
            {
                lw = LineWeightType.W25;
                if (layer is not null)
                {
                    try { lw = layer.LineWeight; } catch { /* ignore */ }
                }
            }
            double mm = lw switch
            {
                LineWeightType.W0 => 0.0,
                LineWeightType.W5 => 0.05,
                LineWeightType.W9 => 0.09,
                LineWeightType.W13 => 0.13,
                LineWeightType.W15 => 0.15,
                LineWeightType.W18 => 0.18,
                LineWeightType.W20 => 0.20,
                LineWeightType.W25 => 0.25,
                LineWeightType.W30 => 0.30,
                LineWeightType.W35 => 0.35,
                LineWeightType.W40 => 0.40,
                LineWeightType.W50 => 0.50,
                LineWeightType.W53 => 0.53,
                LineWeightType.W60 => 0.60,
                LineWeightType.W70 => 0.70,
                LineWeightType.W80 => 0.80,
                LineWeightType.W90 => 0.90,
                LineWeightType.W100 => 1.00,
                LineWeightType.W106 => 1.06,
                LineWeightType.W120 => 1.20,
                LineWeightType.W140 => 1.40,
                LineWeightType.W158 => 1.58,
                LineWeightType.W200 => 2.00,
                LineWeightType.W211 => 2.11,
                _ => 0.25,
            };
            float px = (float)(0.85 + mm * 1.5) * _widthScale;
            return Math.Clamp(px, 0.7f, 6f);
        }

        private void VisitEntity(Entity e, Affine transform, SKColor? blockColor, int depth, Layer? parentLayer)
        {
            if (depth > MaxDepth || _bucket.Count >= MaxPrimitives) return;
            try
            {
                var layer = EffectiveLayer(e, parentLayer);
                if (!IsVisible(e, layer)) return;
                _entityCount++;
                if (layer is not null) _layerNames.Add(layer.Name);
                _currentDash = ResolveDashPattern(e, layer, transform);

                switch (e)
                {
                    case Insert insert:
                        VisitInsert(insert, transform, blockColor, depth, layer);
                        break;
                    case Dimension dimension:
                        VisitDimension(dimension, transform, blockColor, depth, layer);
                        break;
                    case Leader leader:
                        VisitLeader(leader, transform, layer, blockColor);
                        break;
                    case Line line:
                        AddLine(transform, line.StartPoint, line.EndPoint, ResolveColor(line, layer, blockColor), ResolveWidth(line, layer));
                        break;
                    case LwPolyline lwp:
                        AddLwPolyline(lwp, transform, layer, blockColor);
                        break;
                    case Polyline2D p2:
                        AddPolyline2D(p2, transform, layer, blockColor);
                        break;
                    case Polyline3D p3:
                        AddPolyline3D(p3, transform, layer, blockColor);
                        break;
                    case Arc arc:
                        AddArc(arc, transform, layer, blockColor);
                        break;
                    case Circle circle:
                        AddCircle(circle, transform, layer, blockColor);
                        break;
                    case Ellipse ellipse:
                        AddEllipse(ellipse, transform, layer, blockColor);
                        break;
                    case Spline spline:
                        AddSpline(spline, transform, layer, blockColor);
                        break;
                    case Point point:
                        AddPoint(point, transform, layer, blockColor);
                        break;
                    case Solid solid:
                        AddSolid(solid, transform, layer, blockColor);
                        break;
                    case Face3D face:
                        AddFace3D(face, transform, layer, blockColor);
                        break;
                    case TextEntity text:
                        AddText(text, transform, layer, blockColor);
                        break;
                    case MText mtext:
                        AddMText(mtext, transform, layer, blockColor);
                        break;
                    case Hatch hatch:
                        AddHatch(hatch, transform, layer, blockColor);
                        break;
                    case Viewport viewport:
                        AddViewportBorder(viewport, transform, layer);
                        break;
                    default:
                        // Unsupported entity types are intentionally ignored for now (ray/xline/mline/table/wipeout...).
                        break;
                }
            }
            catch
            {
                _skipped++;
            }
        }

        private void VisitInsert(Insert insert, Affine transform, SKColor? blockColor, int depth, Layer? layer)
        {
            BlockRecord? block;
            try { block = insert.Block; } catch { return; }
            if (block is null) return;

            XYZ basePoint = new(0, 0, 0);
            try { if (block.BlockEntity is not null) basePoint = block.BlockEntity.BasePoint; } catch { /* ignore */ }

            var local = Affine.Translation(insert.InsertPoint.X, insert.InsertPoint.Y)
                        * Affine.Rotation(insert.Rotation)
                        * Affine.Scaling(NonZero(insert.XScale), NonZero(insert.YScale))
                        * Affine.Translation(-basePoint.X, -basePoint.Y);

            var insertColor = ResolveColor(insert, layer, blockColor);

            int cols = Math.Clamp((int)insert.ColumnCount, 1, 200);
            int rows = Math.Clamp((int)insert.RowCount, 1, 200);
            if ((long)cols * rows > 400)
            {
                cols = Math.Min(cols, 20);
                rows = Math.Min(rows, 20);
            }

            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < cols; c++)
                {
                    var arrayOffset = (cols == 1 && rows == 1)
                        ? Affine.Identity
                        : Affine.Translation(c * insert.ColumnSpacing, r * insert.RowSpacing);
                    var childTransform = transform * local * arrayOffset;
                    foreach (var child in block.Entities)
                    {
                        VisitEntity(child, childTransform, insertColor, depth + 1, layer);
                        if (_bucket.Count >= MaxPrimitives) return;
                    }
                }
            }
        }

        private void VisitDimension(Dimension dimension, Affine transform, SKColor? blockColor, int depth, Layer? layer)
        {
            // Dimensions are drawn through their anonymous geometry block (generated by AutoCAD / ACadSharp).
            BlockRecord? block;
            try { block = dimension.Block; } catch { return; }
            if (block is null) return;
            var dimColor = ResolveColor(dimension, layer, blockColor);
            foreach (var child in block.Entities)
            {
                VisitEntity(child, transform, dimColor, depth + 1, layer);
            }
            if (block.Entities.Count == 0)
            {
                // Fallback: draw the measurement text at its middle point.
                try
                {
                    var text = dimension.Text;
                    if (string.IsNullOrWhiteSpace(text)) text = dimension.GetMeasurementText();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        var p = transform.Apply(dimension.TextMiddlePoint.X, dimension.TextMiddlePoint.Y);
                        var height = dimension.Style?.TextHeight ?? 2.5;
                        if (height <= 0) height = 2.5;
                        AddTextPrimitive(text!, p.X, p.Y, height * transform.LinearScale, dimension.TextRotation + transform.RotationRadians,
                            0, 2, dimColor, 1.35);
                    }
                }
                catch
                {
                    // ignore
                }
            }
        }

        private void VisitLeader(Leader leader, Affine transform, Layer? layer, SKColor? blockColor)
        {
            var color = ResolveColor(leader, layer, blockColor);
            var width = ResolveWidth(leader, layer);
            var pts = new List<(double X, double Y)>(leader.Vertices.Count);
            foreach (var v in leader.Vertices)
            {
                pts.Add(transform.Apply(v.X, v.Y));
            }
            if (pts.Count >= 2) AddPathPrimitive(pts, closed: false, fill: false, color, width);
        }

        private static double NonZero(double v) => Math.Abs(v) < 1e-12 ? 1.0 : v;

        // ---------- Geometry helpers ----------

        private void TrackPoint(double x, double y)
        {
            if (x < _minX) _minX = x;
            if (y < _minY) _minY = y;
            if (x > _maxX) _maxX = x;
            if (y > _maxY) _maxY = y;
        }

        private void TrackPath(List<(double X, double Y)> pts)
        {
            foreach (var (x, y) in pts) TrackPoint(x, y);
        }

        private PathPrimitive AddPathPrimitive(List<(double X, double Y)> pts, bool closed, bool fill, SKColor color, float width)
        {
            var prim = new PathPrimitive { Closed = closed, Fill = fill, Color = color, Width = width, DashWorld = fill ? null : _currentDash };
            prim.Points.AddRange(pts);
            _bucket.Paths.Add(prim);
            TrackPath(pts);
            return prim;
        }

        /// <summary>
        /// Resolves the entity's effective linetype (entity -> layer) and converts its dash pattern into world units.
        /// The returned array alternates dash / gap lengths; zero entries are dots. Returns null for solid lines.
        /// </summary>
        private double[]? ResolveDashPattern(Entity e, Layer? layer, Affine transform)
        {
            try
            {
                LineType? lt = null;
                try { lt = e.LineType; } catch { /* ignore */ }
                if (lt is null || IsFallbackLineType(lt))
                {
                    try { lt = layer?.LineType; } catch { lt = null; }
                }
                if (lt is null || IsFallbackLineType(lt)) return null;
                string name = lt.Name ?? "";
                if (name.Equals("ByLayer", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("ByBlock", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("Continuous", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("Solid line", StringComparison.OrdinalIgnoreCase))
                    return null;

                var segs = lt.Segments;
                if (segs is null || !segs.Any()) return null;

                double lts = 1.0;
                try { double s = e.LineTypeScale; if (s > 0 && s < 1000) lts = s; } catch { /* default 1 */ }
                double unit = transform.LinearScale * lts;
                if (!(unit > 0) || double.IsInfinity(unit) || double.IsNaN(unit)) return null;

                var raw = new List<double>();
                foreach (var seg in segs)
                {
                    double len = seg.Length;
                    if (double.IsNaN(len) || double.IsInfinity(len)) continue;
                    raw.Add(len);
                }
                if (raw.Count == 0) return null;

                // CAD patterns alternate dash/gap. A leading gap is rotated to the end so the array starts "on".
                if (raw.Count >= 2 && raw[0] < 0 && raw[1] > 0)
                {
                    double first = raw[0];
                    raw.RemoveAt(0);
                    raw.Add(first);
                }

                bool anyDash = raw.Any(v => v > 0);
                if (!anyDash) return null;

                if (raw.Count % 2 != 0) raw.Add(raw[^1]); // Skia needs pairs

                var result = new double[raw.Count];
                double total = 0;
                for (int i = 0; i < raw.Count; i++)
                {
                    double v = Math.Abs(raw[i]) * unit;
                    result[i] = v; // 0 == dot (clamped to ~1px when rasterised)
                    if (i % 2 == 0) total += v;
                }
                // Absurdly long or degenerate patterns are treated as solid.
                if (total <= 0 && result.All(v => v <= 0)) return null;
                return result;
            }
            catch
            {
                return null;
            }
        }

        private static bool IsFallbackLineType(LineType lt) =>
            ReferenceEquals(lt, LineType.ByLayer) || ReferenceEquals(lt, LineType.ByBlock) || ReferenceEquals(lt, LineType.Continuous);

        private void AddViewportBorder(Viewport vp, Affine t, Layer? layer)
        {
            try
            {
                double w = vp.Width, h = vp.Height;
                if (!(w > 0) || !(h > 0)) return;
                double cx = vp.Center.X, cy = vp.Center.Y;
                var pts = new List<(double X, double Y)>
                {
                    t.Apply(cx - w / 2, cy - h / 2),
                    t.Apply(cx + w / 2, cy - h / 2),
                    t.Apply(cx + w / 2, cy + h / 2),
                    t.Apply(cx - w / 2, cy + h / 2),
                };
                var color = ResolveColor(vp, layer, null);
                var width = ResolveWidth(vp, layer);
                var saved = _currentDash;
                _currentDash = null; // viewport frames are always solid
                AddPathPrimitive(pts, closed: true, fill: false, color, width);
                _currentDash = saved;
            }
            catch { /* ignore broken viewport */ }
        }

        private void AddLine(Affine t, XYZ a, XYZ b, SKColor color, float width)
        {
            if (!IsFinite(a.X) || !IsFinite(a.Y) || !IsFinite(b.X) || !IsFinite(b.Y)) return;
            var p1 = t.Apply(a.X, a.Y);
            var p2 = t.Apply(b.X, b.Y);
            AddPathPrimitive(new List<(double, double)> { p1, p2 }, closed: false, fill: false, color, width);
        }

        private static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);

        private void AddCircle(Circle c, Affine t, Layer? layer, SKColor? blockColor)
        {
            var color = ResolveColor(c, layer, blockColor);
            var width = ResolveWidth(c, layer);
            AddArcPoints(c.Center.X, c.Center.Y, c.Radius, 0, Math.PI * 2, t, color, width, closed: true);
        }

        private void AddArc(Arc arc, Affine t, Layer? layer, SKColor? blockColor)
        {
            var color = ResolveColor(arc, layer, blockColor);
            var width = ResolveWidth(arc, layer);
            double start = arc.StartAngle * Math.PI / 180.0;
            double sweepDeg = arc.EndAngle - arc.StartAngle;
            while (sweepDeg <= 1e-6) sweepDeg += 360.0;
            if (sweepDeg > 360.0) sweepDeg = 360.0;
            AddArcPoints(arc.Center.X, arc.Center.Y, arc.Radius, start, sweepDeg * Math.PI / 180.0, t, color, width, closed: false);
        }

        private void AddArcPoints(double cx, double cy, double radius, double startRad, double sweepRad, Affine t,
            SKColor color, float width, bool closed)
        {
            if (!IsFinite(cx) || !IsFinite(cy) || !IsFinite(radius) || radius <= 0) return;
            int steps = Math.Clamp((int)Math.Ceiling(Math.Abs(sweepRad) / (Math.PI / 36.0)), 8, 360);
            var pts = new List<(double X, double Y)>(steps + 1);
            for (int i = 0; i <= steps; i++)
            {
                double a = startRad + sweepRad * i / steps;
                pts.Add(t.Apply(cx + radius * Math.Cos(a), cy + radius * Math.Sin(a)));
            }
            AddPathPrimitive(pts, closed, fill: false, color, width);
        }

        private void AddEllipse(Ellipse e, Affine t, Layer? layer, SKColor? blockColor)
        {
            var color = ResolveColor(e, layer, blockColor);
            var width = ResolveWidth(e, layer);
            List<XYZ> pts;
            try { pts = e.PolygonalVertexes(96); }
            catch { pts = new List<XYZ>(); }
            if (pts.Count < 2)
            {
                // Manual fallback: center + major/minor axis.
                double mx = e.MajorAxisEndPoint.X, my = e.MajorAxisEndPoint.Y;
                double ratio = e.RadiusRatio;
                double start = e.IsFullEllipse ? 0 : e.StartParameter;
                double end = e.IsFullEllipse ? Math.PI * 2 : e.EndParameter;
                int steps = 96;
                var manual = new List<(double X, double Y)>(steps + 1);
                for (int i = 0; i <= steps; i++)
                {
                    double a = start + (end - start) * i / steps;
                    double px = e.Center.X + mx * Math.Cos(a) - my * ratio * Math.Sin(a);
                    double py = e.Center.Y + my * Math.Cos(a) + mx * ratio * Math.Sin(a);
                    manual.Add(t.Apply(px, py));
                }
                AddPathPrimitive(manual, e.IsFullEllipse, fill: false, color, width);
                return;
            }
            var pts2 = new List<(double X, double Y)>(pts.Count);
            foreach (var p in pts) pts2.Add(t.Apply(p.X, p.Y));
            AddPathPrimitive(pts2, e.IsFullEllipse, fill: false, color, width);
        }

        private void AddSpline(Spline s, Affine t, Layer? layer, SKColor? blockColor)
        {
            var color = ResolveColor(s, layer, blockColor);
            var width = ResolveWidth(s, layer);
            List<XYZ>? pts = null;
            try { pts = s.PolygonalVertexes(64); } catch { /* fall through */ }
            if (pts is null || pts.Count < 2)
            {
                pts = new List<XYZ>();
                if (s.FitPoints is { Count: >= 2 }) pts.AddRange(s.FitPoints);
                else pts.AddRange(s.ControlPoints);
            }
            if (pts.Count < 2) return;
            var list = new List<(double X, double Y)>(pts.Count);
            foreach (var p in pts) list.Add(t.Apply(p.X, p.Y));
            AddPathPrimitive(list, s.IsClosed, fill: false, color, width);
        }

        private void AddPoint(Point p, Affine t, Layer? layer, SKColor? blockColor)
        {
            var color = ResolveColor(p, layer, blockColor);
            var c = t.Apply(p.Location.X, p.Location.Y);
            const double r = 0.0; // draw as tiny cross in world units via screen-side special handling
            AddPathPrimitive(new List<(double, double)> { (c.X - r, c.Y), (c.X + r, c.Y) }, false, false, color, 1.5f * _widthScale);
            // Represent points with a two-point degenerate path plus a marker flag would complicate; instead add small plus.
            double d = 0.5 * _widthScale;
            AddPathPrimitive(new List<(double, double)> { (c.X - d, c.Y), (c.X + d, c.Y) }, false, false, color, 1.5f * _widthScale);
            AddPathPrimitive(new List<(double, double)> { (c.X, c.Y - d), (c.X, c.Y + d) }, false, false, color, 1.5f * _widthScale);
        }

        private void AddSolid(Solid s, Affine t, Layer? layer, SKColor? blockColor)
        {
            var color = ResolveColor(s, layer, blockColor);
            var width = ResolveWidth(s, layer);
            // SOLID corner order is 1,2,4,3.
            var pts = new List<(double X, double Y)>
            {
                t.Apply(s.FirstCorner.X, s.FirstCorner.Y),
                t.Apply(s.SecondCorner.X, s.SecondCorner.Y),
                t.Apply(s.FourthCorner.X, s.FourthCorner.Y),
                t.Apply(s.ThirdCorner.X, s.ThirdCorner.Y),
            };
            AddPathPrimitive(pts, closed: true, fill: true, color, width);
        }

        private void AddFace3D(Face3D f, Affine t, Layer? layer, SKColor? blockColor)
        {
            var color = ResolveColor(f, layer, blockColor);
            var width = ResolveWidth(f, layer);
            var pts = new List<(double X, double Y)>
            {
                t.Apply(f.FirstCorner.X, f.FirstCorner.Y),
                t.Apply(f.SecondCorner.X, f.SecondCorner.Y),
                t.Apply(f.FourthCorner.X, f.FourthCorner.Y),
                t.Apply(f.ThirdCorner.X, f.ThirdCorner.Y),
            };
            AddPathPrimitive(pts, closed: true, fill: false, color, width);
        }

        private void AddLwPolyline(LwPolyline lwp, Affine t, Layer? layer, SKColor? blockColor)
        {
            var color = ResolveColor(lwp, layer, blockColor);
            var width = ResolveWidth(lwp, layer);
            var verts = lwp.Vertices;
            if (verts is null || verts.Count == 0) return;
            var pts = new List<(double X, double Y)>();
            int n = verts.Count;
            for (int i = 0; i < n; i++)
            {
                var v = verts[i];
                var p1 = t.Apply(v.Location.X, v.Location.Y);
                pts.Add(p1);
                if (Math.Abs(v.Bulge) > 1e-9)
                {
                    bool hasNext = i + 1 < n || lwp.IsClosed;
                    if (hasNext)
                    {
                        var next = verts[(i + 1) % n];
                        AppendBulge(pts, v.Location.X, v.Location.Y, next.Location.X, next.Location.Y, v.Bulge, t);
                    }
                }
            }
            AddPathPrimitive(pts, lwp.IsClosed, fill: false, color, width);
        }

        private void AddPolyline2D(Polyline2D poly, Affine t, Layer? layer, SKColor? blockColor)
        {
            var color = ResolveColor(poly, layer, blockColor);
            var width = ResolveWidth(poly, layer);
            var verts = poly.Vertices;
            if (verts is null) return;
            var list = new List<Vertex2D>();
            foreach (var v in verts) list.Add(v);
            if (list.Count == 0) return;
            var pts = new List<(double X, double Y)>();
            int n = list.Count;
            for (int i = 0; i < n; i++)
            {
                var v = list[i];
                pts.Add(t.Apply(v.Location.X, v.Location.Y));
                if (Math.Abs(v.Bulge) > 1e-9 && (i + 1 < n || poly.IsClosed))
                {
                    var next = list[(i + 1) % n];
                    AppendBulge(pts, v.Location.X, v.Location.Y, next.Location.X, next.Location.Y, v.Bulge, t);
                }
            }
            AddPathPrimitive(pts, poly.IsClosed, fill: false, color, width);
        }

        private void AddPolyline3D(Polyline3D poly, Affine t, Layer? layer, SKColor? blockColor)
        {
            var color = ResolveColor(poly, layer, blockColor);
            var width = ResolveWidth(poly, layer);
            var verts = poly.Vertices;
            if (verts is null) return;
            var pts = new List<(double X, double Y)>();
            foreach (var v in verts)
            {
                if (Math.Abs(v.Location.X) < 1e-12 && Math.Abs(v.Location.Y) < 1e-12 && Math.Abs(v.Location.Z) < 1e-12 && pts.Count == 0)
                {
                    // Vertex3D may start with an unused origin vertex in some DXF files.
                }
                pts.Add(t.Apply(v.Location.X, v.Location.Y));
            }
            if (pts.Count >= 2) AddPathPrimitive(pts, poly.IsClosed, fill: false, color, width);
        }

        /// <summary>Appends arc interior points for a polyline bulge segment (excluding endpoints).</summary>
        private static void AppendBulge(List<(double X, double Y)> pts, double x1, double y1, double x2, double y2, double bulge, Affine t)
        {
            double dx = x2 - x1, dy = y2 - y1;
            double chord = Math.Sqrt(dx * dx + dy * dy);
            if (chord < 1e-12) return;
            double sweep = 4.0 * Math.Atan(bulge);
            double radius = chord * (1 + bulge * bulge) / (4.0 * Math.Abs(bulge));
            // Center = midpoint + left-normal * chord*(1-b^2)/(4b)
            double nx = -dy / chord, ny = dx / chord;
            double mx = (x1 + x2) / 2.0, my = (y1 + y2) / 2.0;
            double off = chord * (1 - bulge * bulge) / (4.0 * bulge);
            double cx = mx + nx * off, cy = my + ny * off;
            double a1 = Math.Atan2(y1 - cy, x1 - cx);
            int steps = Math.Clamp((int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 24.0)), 4, 96);
            for (int i = 1; i < steps; i++)
            {
                double a = a1 + sweep * i / steps;
                pts.Add((t.M11 * (cx + radius * Math.Cos(a)) + t.M12 * (cy + radius * Math.Sin(a)) + t.DX,
                         t.M21 * (cx + radius * Math.Cos(a)) + t.M22 * (cy + radius * Math.Sin(a)) + t.DY));
            }
        }

        private void AddText(TextEntity text, Affine t, Layer? layer, SKColor? blockColor)
        {
            var value = text.Value;
            if (string.IsNullOrWhiteSpace(value)) return;
            var color = ResolveColor(text, layer, blockColor);
            var height = text.Height;
            if (!(height > 0)) height = 2.5;

            bool aligned = text.HorizontalAlignment != TextHorizontalAlignment.Left || text.VerticalAlignment != TextVerticalAlignmentType.Baseline;
            var anchor = aligned ? text.AlignmentPoint : text.InsertPoint;
            if (aligned && Math.Abs(anchor.X) < 1e-12 && Math.Abs(anchor.Y) < 1e-12 && Math.Abs(anchor.Z) < 1e-12)
                anchor = text.InsertPoint;

            int hAlign = text.HorizontalAlignment switch
            {
                TextHorizontalAlignment.Center => 0,
                TextHorizontalAlignment.Right => 1,
                TextHorizontalAlignment.Aligned => 0,
                TextHorizontalAlignment.Middle => 0,
                TextHorizontalAlignment.Fit => 0,
                _ => -1,
            };
            int vAlign = text.VerticalAlignment switch
            {
                TextVerticalAlignmentType.Bottom => 1,
                TextVerticalAlignmentType.Middle => 2,
                TextVerticalAlignmentType.Top => 3,
                _ => 0,
            };
            if (!aligned) { hAlign = -1; vAlign = 0; }

            var p = t.Apply(anchor.X, anchor.Y);
            AddTextPrimitive(value!, p.X, p.Y, height * t.LinearScale, text.Rotation + t.RotationRadians, hAlign, vAlign, color, 1.35);
        }

        private void AddMText(MText mt, Affine t, Layer? layer, SKColor? blockColor)
        {
            string[] lines;
            try { lines = mt.GetPlainTextLines(); }
            catch { lines = Array.Empty<string>(); }
            if (lines is null || lines.Length == 0)
            {
                var plain = mt.PlainText;
                if (string.IsNullOrWhiteSpace(plain)) return;
                lines = plain.Split('\n');
            }
            var joined = string.Join("\n", lines.Where(l => l is not null)).TrimEnd();
            if (string.IsNullOrWhiteSpace(joined)) return;

            var color = ResolveColor(mt, layer, blockColor);
            var height = mt.Height > 0 ? mt.Height : 2.5;
            int att = (int)mt.AttachmentPoint; // 0..8
            int hAlign = (att % 3) switch { 0 => -1, 1 => 0, 2 => 1, _ => -1 };
            int vAlign = (att / 3) switch { 0 => 3, 1 => 2, 2 => 1, _ => 3 };
            var p = t.Apply(mt.InsertPoint.X, mt.InsertPoint.Y);
            AddTextPrimitive(joined, p.X, p.Y, height * t.LinearScale, mt.Rotation + t.RotationRadians, hAlign, vAlign, color, Math.Max(1.0, mt.LineSpacing <= 0 ? 1.35 : 1.35 * mt.LineSpacing));
        }

        private void AddTextPrimitive(string text, double x, double y, double height, double rotation, int hAlign, int vAlign, SKColor color, double lineSpacing)
        {
            if (!IsFinite(x) || !IsFinite(y) || !IsFinite(height) || height <= 0) return;
            var prim = new TextPrimitive
            {
                Text = text,
                X = x,
                Y = y,
                Height = height,
                RotationRadians = rotation,
                Color = color,
                HorizontalAlign = hAlign,
                VerticalAlign = vAlign,
                LineSpacing = lineSpacing,
            };
            _bucket.Texts.Add(prim);

            // Conservative world-space bounds for text (keeps fit-to-extents safe).
            int maxLen = 0;
            foreach (var line in text.Split('\n')) maxLen = Math.Max(maxLen, line.Length);
            double w = Math.Max(maxLen * height * 0.62, height * 0.62);
            double minX = hAlign == 0 ? x - w / 2 : hAlign > 0 ? x - w : x;
            double top = vAlign switch { 3 => y - height, 2 => y - height / 2, _ => y - height };
            double bottom = vAlign switch { 3 => y, 2 => y + height / 2, _ => y + height * 0.2 };
            double pad = Math.Max(w, height) * 0.25;
            TrackPoint(minX - pad, top - pad);
            TrackPoint(minX + w + pad, bottom + pad);
        }

        private void AddHatch(Hatch hatch, Affine t, Layer? layer, SKColor? blockColor)
        {
            var color = ResolveColor(hatch, layer, blockColor);
            var width = ResolveWidth(hatch, layer);
            if (hatch.Paths is null || hatch.Paths.Count == 0) return;
            foreach (var boundary in hatch.Paths)
            {
                try
                {
                    var raw = boundary.GetPoints(48);
                    if (raw is null) continue;
                    var pts = new List<(double X, double Y)>();
                    foreach (var p in raw) pts.Add(t.Apply(p.X, p.Y));
                    if (pts.Count < 3) continue;
                    if (hatch.IsSolid) AddPathPrimitive(pts, closed: true, fill: true, color, width);
                    else AddPathPrimitive(pts, closed: true, fill: false, WithAlpha(color, 190), width * 0.8f);
                }
                catch
                {
                    // Ignore malformed boundary paths.
                }
            }
        }

        private static SKColor WithAlpha(SKColor c, byte a) => new(c.Red, c.Green, c.Blue, a);

        // ---------- Rasterisation ----------

        public bool Rasterize(string outputPath, int maxDim, bool darkTheme, out CadRenderStats? stats, out string? error)
        {
            error = null;
            stats = null;
            if (_layoutMissing)
            {
                error = $"找不到布局：{_layoutName}（可先查看模型空间，或核对布局名称）";
                return false;
            }
            if (_bucket.Count == 0)
            {
                error = IsModelSpaceName(_layoutName)
                    ? "图纸的模型空间中没有可显示的实体（或仅包含暂不支持的实体类型）"
                    : $"布局「{_layoutName}」中没有可显示的实体（可能只包含视口或暂不支持的实体类型）";
                return false;
            }

            double w = _maxX - _minX;
            double h = _maxY - _minY;
            if (!IsFinite(w) || w < 0) w = 1;
            if (!IsFinite(h) || h < 0) h = 1;
            if (w < 1e-9 && h < 1e-9) { w = 1; h = 1; }

            double pad = Math.Max(16, maxDim * 0.025);
            double scale = Math.Min((maxDim - 2 * pad) / w, (maxDim - 2 * pad) / h);
            if (!(scale > 0)) scale = 1;
            int outW = Math.Clamp((int)Math.Ceiling(w * scale + 2 * pad), 32, maxDim);
            int outH = Math.Clamp((int)Math.Ceiling(h * scale + 2 * pad), 32, maxDim);

            double ox = (outW - w * scale) / 2 - _minX * scale;
            double oy = (outH - h * scale) / 2 + _maxY * scale;

            using var bitmap = new SKBitmap(new SKImageInfo(outW, outH, SKColorType.Bgra8888, SKAlphaType.Premul));
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Clear(darkTheme ? new SKColor(0x14, 0x17, 0x1C) : SKColors.White);

                using var strokePaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
                using var fillPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
                using var textPaint = new SKPaint { IsAntialias = true, Typeface = _typeface };

                foreach (var prim in _bucket.Paths)
                {
                    if (prim.Points.Count == 0) continue;
                    if (prim.Points.Count == 1)
                    {
                        if (!prim.Fill)
                        {
                            strokePaint.Color = prim.Color;
                            strokePaint.StrokeWidth = Math.Max(1.2f, prim.Width);
                            canvas.DrawPoint((float)(ox + prim.Points[0].X * scale), (float)(oy - prim.Points[0].Y * scale), strokePaint);
                        }
                        continue;
                    }

                    using var path = new SKPath();
                    bool first = true;
                    foreach (var (px, py) in prim.Points)
                    {
                        float sx = (float)(ox + px * scale);
                        float sy = (float)(oy - py * scale);
                        if (first) { path.MoveTo(sx, sy); first = false; }
                        else path.LineTo(sx, sy);
                    }
                    if (prim.Closed) path.Close();

                    if (prim.Fill)
                    {
                        fillPaint.Color = prim.Color;
                        canvas.DrawPath(path, fillPaint);
                    }
                    else
                    {
                        strokePaint.Color = prim.Color;
                        strokePaint.StrokeWidth = prim.Width;
                        SKPathEffect? dashFx = null;
                        if (prim.DashWorld is { Length: >= 2 } dw)
                        {
                            var iv = new float[dw.Length];
                            double pxTotal = 0;
                            bool ok = true;
                            for (int k = 0; k < dw.Length; k++)
                            {
                                double px = dw[k] * scale;
                                if (double.IsNaN(px) || px > 200000) { ok = false; break; }
                                if (k % 2 == 0) pxTotal += px;
                                iv[k] = (float)Math.Max(1.0, px); // dots (0 length) render as ~1px dashes
                            }
                            // Only show dashes when at least one dash is visible at the output resolution.
                            if (ok && pxTotal >= 3.0)
                            {
                                try { dashFx = SKPathEffect.CreateDash(iv, 0f); } catch { dashFx = null; }
                            }
                        }
                        strokePaint.PathEffect = dashFx;
                        canvas.DrawPath(path, strokePaint);
                        strokePaint.PathEffect = null;
                        dashFx?.Dispose();
                    }
                }

                foreach (var text in _bucket.Texts)
                {
                    float fontSize = (float)(text.Height * scale);
                    if (fontSize < 3.2f || float.IsNaN(fontSize) || float.IsInfinity(fontSize)) continue;
                    if (fontSize > 800f) fontSize = 800f;

                    textPaint.Color = text.Color;
                    textPaint.TextSize = fontSize;
                    textPaint.TextAlign = text.HorizontalAlign switch
                    {
                        -1 => SKTextAlign.Left,
                        0 => SKTextAlign.Center,
                        _ => SKTextAlign.Right,
                    };

                    var lines = text.Text.Split('\n');
                    double lineHeight = fontSize * text.LineSpacing;
                    float blockHeight = (float)((lines.Length - 1) * lineHeight + fontSize);

                    float sx = (float)(ox + text.X * scale);
                    float sy = (float)(oy - text.Y * scale);

                    canvas.Save();
                    canvas.Translate(sx, sy);
                    canvas.RotateDegrees((float)(-text.RotationRadians * 180.0 / Math.PI));

                    float startBaseline = text.VerticalAlign switch
                    {
                        3 => 0.86f * fontSize,                                      // top
                        2 => -blockHeight / 2f + 0.86f * fontSize,                  // middle
                        1 => -blockHeight + 0.86f * fontSize,                       // bottom
                        _ => 0f,                                                     // baseline
                    };
                    for (int i = 0; i < lines.Length; i++)
                    {
                        if (lines[i].Length == 0) continue;
                        canvas.DrawText(lines[i], 0, startBaseline + i * (float)lineHeight, textPaint);
                    }
                    canvas.Restore();
                }
            }

            using (var image = SKImage.FromBitmap(bitmap))
            using (var data = image.Encode(SKEncodedImageFormat.Png, 92))
            using (var fs = File.Create(outputPath))
            {
                data.SaveTo(fs);
            }

            stats = new CadRenderStats
            {
                Width = outW,
                Height = outH,
                Entities = _entityCount,
                Layers = _layerNames.Count,
                Primitives = _bucket.Count,
                MinX = _minX,
                MinY = _minY,
                MaxX = _maxX,
                MaxY = _maxY,
                SkippedEntities = _skipped,
            };
            return true;
        }
    }
}
