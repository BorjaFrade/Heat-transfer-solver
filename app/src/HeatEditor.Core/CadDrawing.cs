using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using CSMath;
using static System.Math;

namespace HeatEditor.Core;

public record CadLayer(bool Include = true, Material? Material = null, Edge? Boundary = null);
public record CadOptions(double? Millimeters = null, double Scale = 1, double Join = .01,
    double? Chord = null, double RemoveBelow = 0, MeshLevel Detail = MeshLevel.Normal,
    IReadOnlyDictionary<string,CadLayer>? Layers = null, int DepthLayers = 1, double Depth = 10,
    bool SkipOpen = false);
/// Area ignores overlaps between contours that cross, which are listed in Warnings.
public record CadPreview(Plate? Model, Position[][] Paths, Position[][] Open, Position[][] Removed,
    string[] Warnings, double Width, double Height, double Area);

public sealed partial class CadDrawing
{
    readonly CadDocument document;
    public string[] Layers { get; }
    /// Layers turned off or frozen in the drawing. Excluded unless requested.
    public IReadOnlySet<string> Hidden { get; }
    public bool Experimental { get; }
    public double? Unit { get; }
    readonly string[] messages;
    CadDrawing(CadDocument doc, bool dwg, string[] warnings)
    {
        document = doc;
        Experimental = dwg;
        messages = warnings;
        Layers = doc.Layers.Select(l=>l.Name).ToArray();
        Hidden = doc.Layers.Where(l=>!l.IsOn || l.Flags.HasFlag(ACadSharp.Tables.LayerFlags.Frozen)).Select(l=>l.Name).ToHashSet();
        double[] units = [0,25.4,304.8,1609344,1,10,1000,1e6,.0000254,.0254,914.4,
            1e-7,1e-6,.001,100,10000,100000,1e12,1.495978707e14,9.4607304725808e18,
            3.085677581491367e19,1200000d/3937,100000d/3937,3600000d/3937,6336000000d/3937];
        int u=(int)doc.Header.InsUnits;
        Unit=u>0 && u<units.Length?units[u]:null;
    }

    public static CadDrawing Read(Stream stream, bool dwg=false)
    {
        try
        {
            var warnings=new HashSet<string>();
            void Notice(object? sender,NotificationEventArgs args)
            {
                if (args.Exception!=null || args.NotificationType.ToString().Contains("NotImplemented"))
                    warnings.Add(args.Message);
            }
            var doc=dwg ? DwgReader.Read(stream,new DwgReaderConfiguration { Failsafe=false },Notice)
                : DxfReader.Read(stream,new DxfReaderConfiguration { Failsafe=false, KeepUnknownEntities=true },Notice);
            if (!doc.Entities.Any()) throw new InvalidDataException("Empty model space.");
            return new(doc,dwg,warnings.ToArray());
        }
        catch (Exception e) { throw new InvalidDataException("Cannot read drawing. Check the file or export a new DXF.",e); }
    }

    readonly record struct Map(double A,double B,double C,double D,double X,double Y)
    {
        public Position At(double x,double y)=>new(A*x+B*y+X,C*x+D*y+Y);
        public Map Ocs(XYZ normal)
        {
            if (Abs(normal.X)>1e-9 || Abs(normal.Y)>1e-9)
                throw new InvalidDataException("Tilted entities require projection onto XY before import.");
            return normal.Z<0 ? this with { A=-A,C=-C } : this;
        }
        public Map Block(Insert i,int row,int column)
        {
            var m=Ocs(i.Normal);
            var (sin,cos)=SinCos(i.Rotation);
            var b=i.Block.BlockEntity.BasePoint;
            double x=column*i.ColumnSpacing-b.X*i.XScale, y=row*i.RowSpacing-b.Y*i.YScale;
            var o=m.At(i.InsertPoint.X+cos*x-sin*y,i.InsertPoint.Y+sin*x+cos*y);
            return new((m.A*cos+m.B*sin)*i.XScale,(m.B*cos-m.A*sin)*i.YScale,
                (m.C*cos+m.D*sin)*i.XScale,(m.D*cos-m.C*sin)*i.YScale,o.X,o.Y);
        }
        public double Det=>A*D-B*C;
        public bool Similar=>Abs(A*B+C*D)<1e-10*Abs(Det) && Abs(A*A+C*C-B*B-D*D)<1e-10*Abs(Det);
    }
    record Piece(Position A, Position B, double Angle, string Layer, int? Group=null, double Radius=0)
    {
        public Piece Reverse()=>this with { A=B,B=A,Angle=-Angle };
    }
    static double Length(Position a,Position b)=>double.Hypot(b.X-a.X,b.Y-a.Y);
    static double Sweep(double start,double end)=>end>start?end-start:end-start+Tau;

    List<Piece> Extract(CadOptions options,double factor,double error,List<string> warnings,CancellationToken cancel)
    {
        var pieces=new List<Piece>();
        var ignored=new Dictionary<string,int>();
        int group=0,visited=0;
        void Visit(Entity entity,Map transform,string parent,int depth)
        {
            cancel.ThrowIfCancellationRequested();
            if (++visited>200000 || depth>32 || pieces.Count>200000) throw new InvalidDataException("Drawing is too complex or contains recursive blocks.");
            string layer=entity.Layer.Name=="0"?parent:entity.Layer.Name;
            if (!(options.Layers?.GetValueOrDefault(layer)?.Include ?? !Hidden.Contains(layer))) return;
            void Add(Position a,Position b,double angle=0,int? id=null)
            {
                if (Length(a,b)>1e-8) pieces.Add(new(a,b,angle,layer,id));
            }
            // Automatic error is capped by the sagitta of a circle meshed at the
            // selected detail, taking half the short extent of the curve as radius.
            double Tolerance(IEnumerable<Position> outline)
            {
                if (options.Chord!=null) return error;
                var pts=outline.ToArray();
                double w=pts.Max(p=>p.X)-pts.Min(p=>p.X),h=pts.Max(p=>p.Y)-pts.Min(p=>p.Y);
                int turns=options.Detail==MeshLevel.Fine?64:options.Detail==MeshLevel.Coarse?16:32;
                return Min(error,Max(Min(w,h)/2*(1-Cos(PI/turns)),1e-6*Max(w,h)));
            }
            // Bound linear interpolation error by max |r''| times interval²/8.
            void Elliptic(Func<double,Position> point,Map map,double radius,double sweep)
            {
                double allowed=Tolerance(Enumerable.Range(0,65).Select(i=>point(i/64d)));
                double norm=Sqrt(map.A*map.A+map.B*map.B+map.C*map.C+map.D*map.D);
                int n=checked((int)Max(4,Ceiling(Abs(sweep)*Sqrt(norm*radius/(8*allowed)))));
                if (n>200000) throw new InvalidDataException("Increase chord tolerance.");
                int id=++group;
                for(int i=0;i<n;i++) Add(point((double)i/n),point((i+1d)/n),0,id);
            }
            void SplinePieces(Spline spline)
            {
                lock(spline) if (spline.ControlPoints.Count==0) spline.UpdateFromFitPoints();
                int degree=spline.Degree,id=++group;
                var knots=spline.Knots;
                if (degree is <1 or >25 || !spline.HasValidKnotCount)
                    throw new InvalidDataException("Invalid spline degree or knots.");
                var control=spline.ControlPoints.Select((q,j)=>{
                    var a=transform.At(q.X,q.Y);
                    double w=spline.Weights.Count==0?1:spline.Weights[j];
                    if (!(w>0)) throw new InvalidDataException("Only positive spline weights are supported.");
                    return new XYZ(a.X*w,a.Y*w,w);
                }).ToArray();
                double allowed=Tolerance(control.Select(c=>new Position(c.X/c.Z,c.Y/c.Z)));
                // Each positive-weight rational Bézier span lies in the convex
                // hull of its projected controls. Test against the finite chord.
                void Split(XYZ[] b,int level)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (level>25 || pieces.Count>200000) throw new InvalidDataException("Increase chord tolerance.");
                    Position Project(XYZ p)=>new(p.X/p.Z,p.Y/p.Z);
                    var a=Project(b[0]); var z=Project(b[^1]);
                    double u=z.X-a.X,v=z.Y-a.Y;
                    bool Close(Position p)
                    {
                        double t=Clamp(((p.X-a.X)*u+(p.Y-a.Y)*v)/Max(1e-30,u*u+v*v),0,1);
                        return Length(p,new(a.X+t*u,a.Y+t*v))<=allowed;
                    }
                    if (b.Select(Project).All(Close)) { Add(a,z,0,id); return; }
                    var right=new XYZ[degree+1];
                    for(int i=degree;i>=0;i--)
                    {
                        right[i]=b[degree];
                        for(int j=degree;j>degree-i;j--) b[j]=(b[j-1]+b[j])*.5;
                    }
                    Split(b,level+1); Split(right,level+1);
                }
                for(int i=degree;i<control.Length;i++)
                {
                    if (knots[i]>=knots[i+1]) continue;
                    // Evaluate the spline blossom at the span's two knots.
                    var b=new XYZ[degree+1];
                    for(int j=0;j<=degree;j++)
                    {
                        var d=control[(i-degree)..(i+1)];
                        for(int k=1;k<=degree;k++)
                        {
                            double t=k<=degree-j?knots[i]:knots[i+1];
                            for(int l=degree;l>=k;l--)
                            {
                                int h=i-degree+l;
                                double alpha=(t-knots[h])/(knots[h+degree+1-k]-knots[h]);
                                d[l]=d[l-1]*(1-alpha)+d[l]*alpha;
                            }
                        }
                        b[j]=d[degree];
                    }
                    Split(b,0);
                }
            }
            void Round(Map m,double cx,double cy,double radius,double start,double extent)
            {
                Position At(double t)=>m.At(cx+radius*Cos(start+t*extent),cy+radius*Sin(start+t*extent));
                if (!m.Similar)
                    Elliptic(At,m,radius,extent);
                else if (Abs(Abs(extent)-Tau)<1e-10)
                {
                    var center=m.At(cx,cy);
                    pieces.Add(new(center,center,Tau,layer,null,radius*Sqrt(Abs(m.Det))));
                }
                else Add(At(0),At(1),extent*Sign(m.Det));
            }
            void Poly(Map m,bool closed,(double X,double Y,double Bulge)[] points)
            {
                for (int j=0;j<points.Length-(closed?0:1);j++)
                {
                    var a=points[j]; var b=points[(j+1)%points.Length];
                    if (Abs(a.Bulge)<1e-12) Add(m.At(a.X,a.Y),m.At(b.X,b.Y));
                    else
                    {
                        double theta=4*Atan(a.Bulge), k=.5/Tan(theta/2);
                        double x=(a.X+b.X)/2-k*(b.Y-a.Y),y=(a.Y+b.Y)/2+k*(b.X-a.X);
                        Round(m,x,y,double.Hypot(a.X-x,a.Y-y),Atan2(a.Y-y,a.X-x),theta);
                    }
                }
            }
            switch(entity)
            {
                case Insert i:
                    for (int r=0;r<Max(1,(int)i.RowCount);r++)
                        for (int c=0;c<Max(1,(int)i.ColumnCount);c++)
                            foreach (var child in i.Block.Entities) Visit(child,transform.Block(i,r,c),layer,depth+1);
                    break;
                case Line l:
                    Add(transform.At(l.StartPoint.X,l.StartPoint.Y),transform.At(l.EndPoint.X,l.EndPoint.Y));
                    break;
                case LwPolyline p:
                    Poly(transform.Ocs(p.Normal),p.IsClosed,p.Vertices.Select(v=>(v.Location.X,v.Location.Y,v.Bulge)).ToArray());
                    break;
                case Polyline2D p:
                    Poly(transform.Ocs(p.Normal),p.IsClosed,p.Vertices.Select(v=>(v.Location.X,v.Location.Y,v.Bulge)).ToArray());
                    break;
                case Arc a:
                    Round(transform.Ocs(a.Normal),a.Center.X,a.Center.Y,a.Radius,a.StartAngle,Sweep(a.StartAngle,a.EndAngle));
                    break;
                case Circle c:
                    Round(transform.Ocs(c.Normal),c.Center.X,c.Center.Y,c.Radius,0,Tau);
                    break;
                case Ellipse e:
                    var axis=e.MajorAxisEndPoint;
                    double ratio=e.RadiusRatio*(e.Normal.Z<0?-1:1);
                    Elliptic(t=>{
                        double u=e.StartParameter+t*Sweep(e.StartParameter,e.EndParameter);
                        return transform.At(e.Center.X+axis.X*Cos(u)-axis.Y*ratio*Sin(u),
                            e.Center.Y+axis.Y*Cos(u)+axis.X*ratio*Sin(u));
                    },transform,double.Hypot(axis.X,axis.Y)*Max(1,Abs(ratio)),Sweep(e.StartParameter,e.EndParameter));
                    break;
                case Spline s:
                    SplinePieces(s);
                    break;
                default:
                    ignored[entity.ObjectName]=ignored.GetValueOrDefault(entity.ObjectName)+1;
                    break;
            }
        }
        foreach (var e in document.Entities) Visit(e,new(factor,0,0,-factor,0,0),"0",0);
        foreach (var (type,count) in ignored) warnings.Add($"Ignored {count} × {type}.");
        return pieces;
    }
}
