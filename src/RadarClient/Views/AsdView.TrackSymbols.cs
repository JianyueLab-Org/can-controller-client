using System.Globalization;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Media;
using vatsys;

namespace RadarClient.Views;

public partial class AsdView
{
    private sealed record SymbolGeometry(Geometry Shape,double Stroke,bool Rotate);
    private static readonly Dictionary<(string,int),SymbolGeometry> Symbols=[];
    private static string? _symbolProfile;

    private static void LoadTrackSymbols()
    {
        string directory=vatsys.Profile.DatasetPath;
        if (_symbolProfile==directory) return;
        _symbolProfile=directory;
        Symbols.Clear();
        var custom=Path.Combine(directory,"Tracks.xml");
        var defaults=Path.Combine(Helpers.GetCommonDataFolder(),"DefaultTracks.xml");
        bool hasCustom=File.Exists(custom);
        if (hasCustom) Read(custom,false);
        Read(defaults,hasCustom && Symbols.Count>0);

        static void Read(string path,bool onlyMissing)
        {
            try
            {
                foreach (var node in XDocument.Load(path).Root?.Elements("TrackSymbol") ?? [])
                {
                    string type=(string?)node.Attribute("Type") ?? "";
                    int code=node.Attribute("SpecialCode") is { } attr?Convert.ToInt32(attr.Value,8):-1;
                    if (onlyMissing && (code!=-1 || Symbols.ContainsKey((type,-1)))) continue;
                    double stroke=(double?)node.Attribute("StrokeWidth") ?? 2;
                    bool rotate=bool.TryParse((string?)node.Attribute("RotateToTrack"),out var flag)?flag:type.StartsWith("Ground",StringComparison.Ordinal);
                    var shape=node.Elements().First();
                    Geometry geom=shape.Name.LocalName switch
                    {
                        "RectangleGeometry"=>new RectangleGeometry(new Rect(Point.Parse((string)shape.Attribute("TopLeft")!),Point.Parse((string)shape.Attribute("BottomRight")!))),
                        "EllipseGeometry"=>Ellipse(shape),
                        "PathGeometry"=>PathShape(shape),
                        _=>throw new FormatException("未知航迹符号几何类型 "+shape.Name.LocalName)
                    };
                    Symbols.TryAdd((type,code),new(geom,stroke,rotate));
                }
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Xml.XmlException or FormatException or InvalidOperationException or ArgumentException)
            { Errors.Add(ex,Path.GetFileName(path)); }
        }
        static EllipseGeometry Ellipse(XElement n)
        {
            var p=Point.Parse((string)n.Attribute("Center")!);
            double rx=(double)n.Attribute("RadiusX")!,ry=(double)n.Attribute("RadiusY")!;
            return new EllipseGeometry(new Rect(p.X-rx,p.Y-ry,2*rx,2*ry));
        }
        static StreamGeometry PathShape(XElement n)
        {
            var shape=new StreamGeometry();
            using var ctx=shape.Open();
            foreach(var figure in n.Elements("Figure"))
            {
                ctx.BeginFigure(Point.Parse((string)figure.Attribute("Start")!), (string?)figure.Attribute("FigureBegin")=="Filled");
                foreach(var segment in figure.Elements())
                {
                    if(segment.Name=="Line") ctx.LineTo(Point.Parse(segment.Value));
                    else if(segment.Name=="Bezier") ctx.CubicBezierTo(Point.Parse(segment.Element("Point1")!.Value),
                        Point.Parse(segment.Element("Point2")!.Value),Point.Parse(segment.Element("Point3")!.Value));
                }
                ctx.EndFigure((string?)figure.Attribute("FigureEnd")=="Closed");
            }
            return shape;
        }
    }

    private void DrawTrackSymbol(DrawingContext ctx,string type,Coordinate location,IBrush brush,int code,double heading)
    {
        if(!Symbols.TryGetValue((type,code),out var s) && !Symbols.TryGetValue((type,-1),out s)) return;
        var point=ConvertLLToScreen(location);
        var transform=Matrix.CreateTranslation(point.X,point.Y);
        if (s.Rotate && heading>=0)
        {
            // 取投影中正北的方向，包含雷达旋转和当前位置的真北收敛角。
            var north=ConvertLLToScreen(Conversions.CalculateLLFromBearingRange(location,1,0));
            double angle=Math.Atan2(north.X-point.X,point.Y-north.Y)+heading*Math.PI/180;
            transform=Matrix.CreateRotation(angle)*transform;
        }
        using (ctx.PushTransform(transform))
            ctx.DrawGeometry(s.Stroke==0?brush:null,s.Stroke>0?new Pen(brush,s.Stroke):null,s.Shape);
    }

    private void DrawTarget(DrawingContext ctx,Track t,RDP.RadarTrack r,FDP2.FDR? plan,Coordinate location,IBrush brush)
    {
        int code=r.ActualAircraft.TransponderCode;
        foreach(var sample in r.PositionHistory.ToArray().TakeLast(Math.Clamp(MMI.HistoryDots,0,9)))
            DrawTrackSymbol(ctx,"HistoryMarker",sample.LatLong,brush,code,sample.Heading);
        if(!IsGround && MMI.VelocityVectors>0 && r.GroundSpeed>0 && !r.Cancelled)
        {
            int step=MMI.VelocityVectors>5?5:1;
            var last=location;
            for(int minute=step;minute<=Math.Min(MMI.VelocityVectors,15);minute+=step)
            {
                var next=Conversions.CalculateLLFromBearingRange(last,r.GroundSpeed*step/60,r.Heading);
                ctx.DrawLine(new Pen(brush),ConvertLLToScreen(last),ConvertLLToScreen(next));
                if(minute<MMI.VelocityVectors) DrawTrackSymbol(ctx,"VelocityMarker",next,brush,code,r.Heading);
                last=next;
            }
        }
        string sensor=r.RadarTypes.HasFlag(RDP.RadarTypes.SSR_ModeS)?"ModeS":
            r.RadarTypes.HasFlag(RDP.RadarTypes.SSR_ModeC)?"ModeA":r.RadarTypes.HasFlag(RDP.RadarTypes.ADSB)?"ADSB":"Primary";
        if(IsGround && r.OnGround) sensor=plan?.AircraftWake switch { "L"=>"GroundLight","M"=>"GroundMedium","H"=>"GroundHeavy","J"=>"GroundSuper",_=>"Ground" };
        else if(IsGround && sensor!="Primary") sensor="ModeS";
        else if(r.Cancelled) sensor="Cancelled";
        else if(r.Coasting) sensor=sensor=="ADSB"?"CoastADSB":"CoastRadar";
        if(r.Identing) _animated=true;
        if(!r.Identing || _flash)
        {
            var targetBrush=r.Identing?new SolidColorBrush(C(Colours.Identities.IdentFlash)):brush;
            DrawTrackSymbol(ctx,sensor,location,targetBrush,code,r.Heading);
            if(sensor!="Primary" && r.RadarTypes.HasFlag(RDP.RadarTypes.PRI))
                DrawTrackSymbol(ctx,"Primary",location,targetBrush,-1,r.Heading);
        }
        if(t==(IsGround?MMI.SelectedGroundTrack:MMI.SelectedTrack))
            DrawTrackSymbol(ctx,"Selection",location,brush,-1,-1);
    }
}
