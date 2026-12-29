using static System.Math;
namespace HeatEditor.Core;

public sealed partial class CadDrawing
{
    static Position[] Sample(Shape shape)=>shape.Sides().SelectMany((_,i)=>shape.Curve(i).Skip(1)).ToArray();
    static double Area(Shape s)
    {
        if (s.Circle) return PI*s.W*s.W;
        double area=0;
        var path=s.Sides();
        for (int i=0;i<path.Length;i++)
        {
            var a=path[i].Start; var b=path[(i+1)%path.Length].Start;
            area+=a.X*b.Y-b.X*a.Y;
            double angle=path[i].Sweep*PI/180;
            if (angle!=0)
            {
                double r=Length(a,b)/(2*Sin(angle/2));
                area+=r*r*(angle-Sin(angle));
            }
        }
        return Abs(area)/2;
    }
    static bool Crosses(Position[] pts)
    {
        static double Turn(Position a,Position b,Position p)=>(b.X-a.X)*(p.Y-a.Y)-(b.Y-a.Y)*(p.X-a.X);
        var edges=pts.Select((a,i)=>(a,b:pts[(i+1)%pts.Length],i)).OrderBy(e=>Min(e.a.X,e.b.X)).ToArray();
        for (int i=0;i<edges.Length;i++)
        {
            var (a,b,u)=edges[i];
            for (int j=i+1;j<edges.Length;j++)
            {
                var (c,d,v)=edges[j];
                if (Min(c.X,d.X)>Max(a.X,b.X)) break;
                if (Abs(u-v)==1 || Abs(u-v)==edges.Length-1 || Max(a.Y,b.Y)<Min(c.Y,d.Y) || Max(c.Y,d.Y)<Min(a.Y,b.Y)) continue;
                if (Turn(a,b,c)*Turn(a,b,d)<=0 && Turn(c,d,a)*Turn(c,d,b)<=0) return true;
            }
        }
        return false;
    }

    enum Relation { Outside, Inside, Crossing }
    sealed class Loop(Position[] points)
    {
        readonly double left=points.Min(p=>p.X),right=points.Max(p=>p.X),top=points.Min(p=>p.Y),bottom=points.Max(p=>p.Y);
        // Straight sides only list their ends, so probe along them as well.
        readonly Position[] probes=points.Length>200?points:points.SelectMany((a,i)=>{
            var b=points[(i+1)%points.Length];
            return Enumerable.Range(0,8).Select(k=>new Position(a.X+(b.X-a.X)*k/8,a.Y+(b.Y-a.Y)*k/8));
        }).ToArray();
        // 1 inside, -1 outside, 0 on the boundary within a nanometre.
        int Locate(Position p)
        {
            const double near=1e-6;
            if (p.X<left-near || p.X>right+near || p.Y<top-near || p.Y>bottom+near) return -1;
            bool inside=false;
            var a=points[^1];
            foreach (var b in points)
            {
                double u=b.X-a.X,v=b.Y-a.Y,t=Clamp(((p.X-a.X)*u+(p.Y-a.Y)*v)/Max(1e-30,u*u+v*v),0,1);
                if (Length(p,new(a.X+t*u,a.Y+t*v))<=near) return 0;
                if ((a.Y>p.Y)!=(b.Y>p.Y) && p.X<u*(p.Y-a.Y)/v+a.X) inside=!inside;
                a=b;
            }
            return inside?1:-1;
        }
        /// Position of this loop relative to a larger one. Touching is not crossing.
        public Relation To(Loop other)
        {
            if (right<other.left || left>other.right || bottom<other.top || top>other.bottom) return Relation.Outside;
            bool inside=false,outside=false;
            foreach (var p in probes)
            {
                int side=other.Locate(p);
                inside|=side>0; outside|=side<0;
                if (inside && outside) return Relation.Crossing;
            }
            if (!outside) return Relation.Inside;
            return other.probes.Any(p=>Locate(p)>0)?Relation.Crossing:Relation.Outside;
        }
    }

    public CadPreview Preview(CadOptions o,CancellationToken cancel=default)
    {
        double factor=(o.Millimeters??Unit??throw new InvalidDataException("Choose drawing units."))*o.Scale;
        if (!(factor>0 && double.IsFinite(factor) && o.Join>=0 && o.RemoveBelow>=0) || o.Chord<=0)
            throw new InvalidDataException("Invalid scale or tolerance.");
        var warnings=messages.ToList();
        if (Experimental) warnings.Add("Experimental DWG. Export to DXF if anything is missing.");
        var pieces=Extract(o,factor,o.Chord??1,warnings,cancel);
        if (pieces.Count==0) throw new InvalidDataException("No supported geometry on selected layers.");
        if (o.Chord==null && pieces.Any(p=>p.Group.HasValue))
        {
            double width=pieces.Max(p=>Max(p.A.X,p.B.X)+p.Radius)-pieces.Min(p=>Min(p.A.X,p.B.X)-p.Radius);
            double height=pieces.Max(p=>Max(p.A.Y,p.B.Y)+p.Radius)-pieces.Min(p=>Min(p.A.Y,p.B.Y)-p.Radius);
            warnings.Clear(); warnings.AddRange(messages);
            if (Experimental) warnings.Add("Experimental DWG. Export to DXF if anything is missing.");
            pieces=Extract(o,factor,Max(1,Min(width,height))/(o.Detail==MeshLevel.Fine?240:o.Detail==MeshLevel.Coarse?60:120),warnings,cancel);
        }
        var paths=new List<Position[]>(); var gaps=new List<Position[]>(); var removed=new List<Position[]>();
        var rings=new List<(Shape Shape,string Layer,double Area)>();
        bool invalid=false;
        CadLayer Rule(string layer)=>o.Layers?.GetValueOrDefault(layer)??new();
        Edge Condition(string layer)=>Rule(layer).Boundary??new();
        void Ring(Shape shape,string layer)
        {
            var points=Sample(shape);
            if (Crosses(points) || Area(shape)<1e-10)
            {
                warnings.Add($"Self-intersection or degenerate loop on {layer}.");
                invalid=true; gaps.Add(points); return;
            }
            if ((shape.Circle?2*shape.W:Max(shape.W,shape.H))<o.RemoveBelow)
            {
                removed.Add(points); return;
            }
            paths.Add(points);
            rings.Add((shape,layer,Area(shape)));
        }
        // Bucket endpoints in millimetres. Each vertex of an unambiguous
        // closed contour has two incident edges, regardless of entity order.
        double tol=Max(o.Join,1e-8);
        var vertices=new List<Position>();
        var bins=new Dictionary<(long,long),List<int>>();
        int Vertex(Position p)
        {
            long x=checked((long)Floor(p.X/tol)),y=checked((long)Floor(p.Y/tol));
            for (int j=-1;j<=1;j++) for(int i=-1;i<=1;i++)
                if (bins.TryGetValue((x+i,y+j),out var candidates))
                    foreach(int k in candidates) if (Length(p,vertices[k])<=tol) return k;
            if (!bins.TryGetValue((x,y),out var list)) bins[(x,y)]=list=[];
            list.Add(vertices.Count); vertices.Add(p); return vertices.Count-1;
        }
        var unique=new HashSet<(int,int,double)>();
        var edges=new List<(int A,int B,Piece Piece)>();
        var graph=new Dictionary<int,List<int>>();
        int duplicates=0;
        foreach (var piece in pieces)
        {
            cancel.ThrowIfCancellationRequested();
            int a=Vertex(piece.A), b=Vertex(piece.B);
            if (!unique.Add((Min(a,b),Max(a,b),Round(piece.Radius>0?piece.Radius:(a<b?piece.Angle:-piece.Angle),10))))
            { duplicates++; continue; }
            if (piece.Radius>0)
            {
                var shape=new Shape(true,piece.A.X,piece.A.Y,piece.Radius,0,Material.Steel)
                    { Path=[new(0,new(piece.Radius,0),360,[new(0,Condition(piece.Layer))])] };
                Ring(shape,piece.Layer); continue;
            }
            if (a==b) continue;
            foreach (var v in new[]{a,b})
            {
                if (!graph.TryGetValue(v,out var list)) graph[v]=list=[];
                list.Add(edges.Count);
            }
            edges.Add((a,b,piece with { A=vertices[a], B=vertices[b] }));
        }
        if (duplicates>0) warnings.Add($"Removed {duplicates} duplicates.");
        if (graph.Values.Any(v=>v.Count>2)) { warnings.Add("Branch or intersection at a shared endpoint."); invalid=true; }
        var used=new bool[edges.Count];
        foreach (int start in graph.Keys.OrderBy(i=>graph[i].Count))
        {
            cancel.ThrowIfCancellationRequested();
            var chain=new List<Piece>();
            int current=start;
            do
            {
                int next=graph[current].FirstOrDefault(i=>!used[i],-1);
                if (next<0) break;
                used[next]=true;
                var e=edges[next];
                chain.Add(current==e.A?e.Piece:e.Piece.Reverse());
                current=current==e.A?e.B:e.A;
            } while (current!=start);
            if (chain.Count==0) continue;
            if (current!=start)
            {
                warnings.Add($"Open contour on {chain[0].Layer}, gap {Length(vertices[start],vertices[current]):G6} mm.");
                gaps.Add(chain.Select(p=>p.A).Append(vertices[current]).ToArray()); continue;
            }
            // Replace a small chamfer or fillet by the intersection of its tangents.
            for (int i=chain.Count-1; i>=0 && chain.Count>3 && o.RemoveBelow>0; i--)
            {
                int prev=(i+chain.Count-1)%chain.Count,next=(i+1)%chain.Count;
                var a=chain[prev]; var b=chain[i]; var c=chain[next];
                if (b.Group!=null || Length(b.A,b.B)>=o.RemoveBelow || a.Angle!=0 || c.Angle!=0) continue;
                double u=a.B.X-a.A.X,v=a.B.Y-a.A.Y,r=c.B.X-c.A.X,s=c.B.Y-c.A.Y;
                double det=u*s-v*r;
                if (Abs(det)<1e-12) continue;
                double t=((c.A.X-a.A.X)*s-(c.A.Y-a.A.Y)*r)/det;
                var corner=new Position(a.A.X+u*t,a.A.Y+v*t);
                if (Max(Length(corner,b.A),Length(corner,b.B))>o.RemoveBelow) continue;
                removed.Add([b.A,b.B]); chain[prev]=a with { B=corner }; chain[next]=c with { A=corner };
                chain.RemoveAt(i);
            }
            var side=chain.Select((p,i)=>new Side(i,p.A,p.Angle*180/PI,[new(0,Condition(p.Layer))]) { Group=p.Group }).ToArray();
            var raw=new Shape(false,0,0,1,1,Material.Steel){Path=side};
            var samples=Sample(raw);
            double x=samples.Min(p=>p.X),y=samples.Min(p=>p.Y);
            Ring(raw with { X=x,Y=y,W=samples.Max(p=>p.X)-x,H=samples.Max(p=>p.Y)-y,
                Path=side.Select(s=>s with { Start=new(s.Start.X-x,s.Start.Y-y) }).ToArray() },chain[0].Layer);
        }
        if (removed.Count>0) warnings.Add($"Removing {removed.Count} marked details.");
        if (o.SkipOpen && !invalid && gaps.Count>0 && rings.Count>0)
        {
            // A chain around the whole part is a broken outline, not a stray line.
            static (double Left,double Top,double Right,double Bottom) Box(IEnumerable<Position> q)
            {
                var a=q.ToArray();
                return (a.Min(p=>p.X),a.Min(p=>p.Y),a.Max(p=>p.X),a.Max(p=>p.Y));
            }
            var part=Box(paths.SelectMany(p=>p));
            bool Surrounds(Position[] chain)
            {
                var b=Box(chain);
                return b.Left<=part.Left+tol && b.Top<=part.Top+tol && b.Right>=part.Right-tol && b.Bottom>=part.Bottom-tol;
            }
            if (gaps.Any(Surrounds)) warnings.Add("An open contour surrounds the part. Repair it before importing.");
            else
            {
                warnings.RemoveAll(w=>w.StartsWith("Open contour on "));
                warnings.Add($"Leaving out {gaps.Count} open lines.");
                removed.AddRange(gaps); gaps.Clear();
            }
        }
        // Lines left out may extend past the part and must not change its size.
        var all=(gaps.Count==0 && paths.Count>0?paths:paths.Concat(gaps).Concat(removed)).SelectMany(a=>a).ToArray();
        if (all.Length==0) throw new InvalidDataException("No measurable contours.");
        // The largest contour is the part. Others may cross it and stick out.
        var sorted=rings.OrderByDescending(r=>r.Area).ToArray();
        var loops=sorted.Select(r=>new Loop(Sample(r.Shape))).ToArray();
        if (gaps.Count==0 && !invalid && sorted.Length>0 && Enumerable.Range(1,loops.Length-1).All(i=>loops[i].To(loops[0])!=Relation.Outside))
            all=Sample(sorted[0].Shape);
        double left=all.Min(q=>q.X),top=all.Min(q=>q.Y),w=all.Max(q=>q.X)-left,h=all.Max(q=>q.Y)-top;
        CadPreview Result(Plate? p,double area)=>new(p,paths.ToArray(),gaps.ToArray(),removed.ToArray(),warnings.ToArray(),w,h,area);
        if (invalid || gaps.Count>0 || rings.Count==0) return Result(null,0);
        if (w<1 || h<1 || w>10000 || h>10000)
        { warnings.Add("Part dimensions must be 1–10000 mm. Check scale."); return Result(null,0); }
        var output=new List<Shape>();
        double total=0; int outside=0;
        var crossings=new SortedSet<string>();
        for (int i=0;i<sorted.Length;i++)
        {
            var (s,layer,area)=sorted[i];
            cancel.ThrowIfCancellationRequested();
            var parents=new List<int>();
            for (int j=0;j<i;j++)
            {
                var relation=loops[i].To(loops[j]);
                // Contours that cut the outline belong to the part. Those that
                // cut each other stay at the same level, so two holes merge.
                if (relation==Relation.Inside || relation==Relation.Crossing && j==0) parents.Add(j);
                if (relation==Relation.Crossing) crossings.Add(j==0?$"A contour on {layer} crosses the outline. Only the part inside it counts."
                    :$"Contours on {layer} and {sorted[j].Layer} overlap. The smaller one is drawn on top.");
            }
            if (parents.Count==0) outside++;
            var material=Rule(layer).Material??(parents.Count%2==0?Material.Steel:Material.Void);
            bool before=parents.Count>0 && output[parents[^1]].Material!=Material.Void;
            total+=area*((material==Material.Void?0:1)-(before?1:0));
            output.Add(s with { X=s.X-left,Y=s.Y-top,Material=material });
        }
        warnings.AddRange(crossings);
        if (outside!=1)
        { warnings.Add($"The drawing has {outside} separate parts. Keep the layers of only one."); return Result(null,0); }
        if (output[0].Material==Material.Void)
        { warnings.Add($"The outer contour on {sorted[0].Layer} is set to void. Choose a material."); return Result(null,0); }
        var model=new Plate(w,h,Min(w,h)/12,output[0].Material,20,output.Skip(1).ToArray(),Enumerable.Repeat(new Edge(),6).ToArray(),[])
        {
            Outline=output[0], Options=new() { Level=o.Detail, Geometry=o.DepthLayers>1?GeometryKind.Block:GeometryKind.Plate,
                Layers=o.DepthLayers,DepthMm=o.Depth }
        };
        return Result(model,total);
    }
}
