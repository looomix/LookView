using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Objects;
using ACadSharp.Tables;
using CSMath;

// Generates a small apartment floor-plan demo drawing (DWG + DXF) used for smoke tests and as a sample.
// Usage: CadDemoGen <output-directory>
var outDir = args.Length > 0 ? args[0] : ".";
Directory.CreateDirectory(outDir);

var doc = new CadDocument();
doc.Header.CodePage = "UTF-8";

// ACadSharp's FromTrueColor expects a COLORREF-style 0x00BBGGRR value, so convert from familiar 0xRRGGBB.
static Color Rgb(uint rgb) => Color.FromTrueColor(((rgb & 0xFF) << 16) | (rgb & 0xFF00) | ((rgb >> 16) & 0xFF));

var walls = new Layer("WALLS") { Color = Rgb(0xE6E8EC), LineWeight = LineWeightType.W50 };
var doors = new Layer("DOORS") { Color = Rgb(0x37C8F0), LineWeight = LineWeightType.W25 };
var furniture = new Layer("FURNITURE") { Color = Rgb(0xF2B84B), LineWeight = LineWeightType.W25 };
var text = new Layer("TEXT") { Color = Rgb(0x6FD08C), LineWeight = LineWeightType.W18 };
var axis = new Layer("AXIS") { Color = Rgb(0xF06C6C), LineWeight = LineWeightType.W18 };
doc.Layers.Add(walls);
doc.Layers.Add(doors);
doc.Layers.Add(furniture);
doc.Layers.Add(text);
doc.Layers.Add(axis);

// Linetypes: CENTER (dash-dot) for grid axes and DASHED for hidden/window lines.
var ltCenter = new LineType("CENTER") { Description = "Center ____ _ ____ _ ____" };
ltCenter.AddSegment(new LineType.Segment { Length = 1200 });
ltCenter.AddSegment(new LineType.Segment { Length = -300 });
ltCenter.AddSegment(new LineType.Segment { Length = 120 });
ltCenter.AddSegment(new LineType.Segment { Length = -300 });
var ltDashed = new LineType("DASHED") { Description = "Dashed __ __ __ __" };
ltDashed.AddSegment(new LineType.Segment { Length = 600 });
ltDashed.AddSegment(new LineType.Segment { Length = -300 });
try { doc.LineTypes.Add(ltCenter); doc.LineTypes.Add(ltDashed); } catch { }

T Add<T>(T e, Layer layer) where T : Entity
{
    e.Layer = layer;
    doc.Entities.Add(e);
    return e;
}

LwPolyline Poly(Layer layer, bool closed, params (double X, double Y)[] pts)
{
    var p = new LwPolyline();
    foreach (var (x, y) in pts) p.Vertices.Add(new LwPolyline.Vertex(x, y));
    p.IsClosed = closed;
    e_Layer(p, layer);
    doc.Entities.Add(p);
    return p;
}
void e_Layer(Entity e, Layer l) => e.Layer = l;

Line Seg(Layer layer, double x1, double y1, double x2, double y2) => Add(new Line(new XYZ(x1, y1, 0), new XYZ(x2, y2, 0)), layer);

// ---------- Outer walls (12000 x 9000 mm) ----------
Poly(walls, true, (0, 0), (12000, 0), (12000, 9000), (0, 9000));
// Inner partitions: bedroom on the right, bathroom top-left corner, kitchen bottom-left? Simple 3-room split.
Seg(walls, 7500, 0, 7500, 9000);          // vertical partition
Seg(walls, 0, 5600, 7500, 5600);          // horizontal partition (kitchen/living)
Seg(walls, 7500, 3600, 12000, 3600);      // bedroom partition

// ---------- Doors (leaf + 90 degree swing arc) ----------
void Door(Layer layer, double hx, double hy, double radius, double startDeg, bool horizontalLeaf)
{
    var arc = new Arc(new XYZ(hx, hy, 0), radius, startDeg, startDeg + 90);
    Add(arc, layer);
    if (horizontalLeaf) Seg(layer, hx, hy, hx + radius, hy);
    else Seg(layer, hx, hy, hx, hy + radius);
}
Door(doors, 7500, 1200, 850, 90, false);     // bedroom door
Door(doors, 900, 5600, 800, 0, true);        // kitchen door
Door(doors, 5600, 5600, 750, 0, true);       // bath door

// ---------- Windows (double line symbol on the outer walls) ----------
void Window(Layer layer, double x1, double y1, double x2, double y2, bool vertical)
{
    Seg(layer, x1, y1, x2, y2);
    double off = 120;
    if (vertical)
    {
        Seg(layer, x1 - off, y1, x2 - off, y2);
        Seg(layer, x1 + off, y1, x2 + off, y2);
    }
    else
    {
        Seg(layer, x1, y1 + off, x2, y2 + off);
        Seg(layer, x1, y1 - off, x2, y2 - off);
    }
}
Window(doors, 1800, 0, 4200, 0, false);
Window(doors, 8500, 9000, 10800, 9000, false);
Window(doors, 12000, 1600, 12000, 2900, true);
Window(doors, 0, 7000, 0, 8200, true);

// ---------- Furniture ----------
// Living room sofa + coffee table (bottom-left living area 0..7500 x 0..5600)
Poly(furniture, true, (300, 300), (3300, 300), (3300, 1100), (300, 1100));
Seg(furniture, 300, 700, 3300, 700);
Seg(furniture, 1000, 300, 1000, 1100);
Seg(furniture, 2000, 300, 2000, 1100);
Seg(furniture, 3000, 300, 3000, 1100);
Add(new Circle(new XYZ(4700, 1500, 0), 550), furniture);
Add(new Circle(new XYZ(4700, 1500, 0), 380), furniture);
// Kitchen counter (top-left 0..7500 x 5600..9000)
Poly(furniture, true, (300, 6000), (1200, 6000), (1200, 8700), (300, 8700));
Add(new Circle(new XYZ(750, 7200, 0), 260), furniture);
Add(new Circle(new XYZ(750, 7900, 0), 200), furniture);
// Bathroom fixtures (right-top region 7500..12000 x 3600..9000)
Add(new Circle(new XYZ(11200, 8200, 0), 420), furniture);
Poly(furniture, true, (10200, 7900), (10500, 7900), (10500, 8500), (10200, 8500));
// Bedroom bed (right-bottom 7500..12000 x 0..3600)
Poly(furniture, true, (8200, 500), (11300, 500), (11300, 2800), (8200, 2800));
Seg(furniture, 8200, 2200, 11300, 2200);
Add(new Circle(new XYZ(9000, 1600, 0), 320), furniture);
Add(new Circle(new XYZ(9600, 1600, 0), 120), furniture);
Add(new Circle(new XYZ(10500, 1600, 0), 320), furniture);

// ---------- Block with attributes: a chair symbol inserted twice ----------
var chairBlock = new BlockRecord("CHAIR");
chairBlock.Entities.Add(new Circle(new XYZ(0, 0, 0), 300));
chairBlock.Entities.Add(new Line(new XYZ(-300, 0, 0), new XYZ(300, 0, 0)));
doc.BlockRecords.Add(chairBlock);
Add(new Insert(chairBlock) { InsertPoint = new XYZ(3800, 1500, 0), Layer = furniture }, furniture);
Add(new Insert(chairBlock) { InsertPoint = new XYZ(5600, 1500, 0), Rotation = Math.PI / 4, Layer = furniture }, furniture);

// ---------- Axis grid lines ----------
Seg(axis, -800, 4500, 12800, 4500);
Seg(axis, 6000, -800, 6000, 9800);

// ---------- Labels ----------
TextEntity Label(string s, double x, double y, double h, TextHorizontalAlignment ha = TextHorizontalAlignment.Center)
{
    var t = new TextEntity(s)
    {
        InsertPoint = new XYZ(x, y, 0),
        AlignmentPoint = new XYZ(x, y, 0),
        Height = h,
        HorizontalAlignment = ha,
        VerticalAlignment = TextVerticalAlignmentType.Middle,
        Layer = text,
    };
    doc.Entities.Add(t);
    return t;
}
Label("客厅 LIVING", 3900, 4200, 380);
Label("厨房 KITCHEN", 4300, 6800, 320);
Label("卫生间 BATH", 9200, 6100, 320);
Label("卧室 BEDROOM", 9800, 3150, 340);
Label("LookView CAD 示例平面图", 6000, 10400, 520);
Label("单位：mm", 6000, 9950, 240);

// ---------- Grid axes drawn with CENTER linetype (dash-dot) ----------
try
{
    var a1 = new Line(new XYZ(-600, 4500, 0), new XYZ(12600, 4500, 0)) { Layer = axis, LineType = ltCenter };
    doc.Entities.Add(a1);
    var a2 = new Line(new XYZ(6000, -600, 0), new XYZ(6000, 9600, 0)) { Layer = axis, LineType = ltCenter };
    doc.Entities.Add(a2);
    Label("轴线 CENTER 线型", 2200, 4850, 260);
}
catch (Exception ex) { Console.WriteLine("linetype demo skipped: " + ex.Message); }

// ---------- Paper-space layout: drawing frame + title block ----------
try
{
    Layout? paper = null;
    foreach (var l in doc.Layouts) { if (l.IsPaperSpace) { paper = l; break; } }
    var blk = paper?.AssociatedBlock;
    if (blk is not null)
    {
        LwPolyline Rect(params (double X, double Y)[] pts)
        {
            var p = new LwPolyline();
            foreach (var (x, y) in pts) p.Vertices.Add(new LwPolyline.Vertex(x, y));
            p.IsClosed = true;
            return p;
        }
        var frame = Rect((10, 10), (410, 10), (410, 287), (10, 287)); frame.Layer = walls; blk.Entities.Add(frame);
        var inner = Rect((15, 15), (405, 15), (405, 282), (15, 282)); inner.Layer = doors; blk.Entities.Add(inner);
        var tb = Rect((250, 10), (410, 10), (410, 60), (250, 60)); tb.Layer = furniture; blk.Entities.Add(tb);
        var tb2 = Rect((250, 60), (410, 60), (410, 282), (250, 282)); tb2.Layer = furniture; blk.Entities.Add(tb2);
        var t1 = new TextEntity("专业看图 LookView") { InsertPoint = new XYZ(255, 42, 0), Height = 9, Layer = text };
        blk.Entities.Add(t1);
        var t2 = new TextEntity("图纸空间 Layout1 — 示例图框") { InsertPoint = new XYZ(255, 22, 0), Height = 6, Layer = text };
        blk.Entities.Add(t2);
        var t3 = new TextEntity("比例 1:100   单位 mm") { InsertPoint = new XYZ(255, 170, 0), Height = 6, Layer = text };
        blk.Entities.Add(t3);
        var t4 = new TextEntity("专业看图") { InsertPoint = new XYZ(255, 200, 0), Height = 12, Layer = axis, LineType = ltCenter };
        blk.Entities.Add(t4);
    }
}
catch (Exception ex) { Console.WriteLine("layout demo skipped: " + ex.Message); }

// ---------- Save ----------
var dwg = Path.Combine(outDir, "demo-floorplan.dwg");
var dxf = Path.Combine(outDir, "demo-floorplan.dxf");

using (var dw = new DwgWriter(dwg, doc)) dw.Write();
using (var dx = new DxfWriter(dxf, doc, false)) dx.Write();

Console.WriteLine($"DWG: {dwg} ({new FileInfo(dwg).Length} bytes)");
Console.WriteLine($"DXF: {dxf} ({new FileInfo(dxf).Length} bytes)");
