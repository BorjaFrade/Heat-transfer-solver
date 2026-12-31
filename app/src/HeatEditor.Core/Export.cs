using System.Globalization;
using System.Xml;
using static System.FormattableString;

namespace HeatEditor.Core;

public static class Export
{
    static string Number(double x) => x.ToString("R",CultureInfo.InvariantCulture);
    public static double Probe(Plate p, Frame f, Position q) => f.Grid is { } g
        ? g.Probe(q,p.Slice(q.Z))?.Invoke(f.Temperature) ?? double.NaN
        : p.Solid(q) ? f.Temperature[p.Index(q)] : double.NaN;

    public static void Probes(string path, Plate p, IEnumerable<(double Time,double[] Values)> rows)
    {
        using var w = new StreamWriter(path);
        w.Write("Time [s]");
        foreach (var name in p.ProbeNames.Take(p.Probes.Length))
            w.Write(",\"" + name.Replace("\"","\"\"") + " [°C]\"");
        w.WriteLine();
        foreach (var (time,values) in rows)
        {
            w.Write(Number(time));
            foreach (var t in values) w.Write("," + (double.IsFinite(t) ? Number(t) : ""));
            w.WriteLine();
        }
    }

    static IEnumerable<KeyValuePair<string,double>> Diagnostics(Frame f)
    {
        yield return new("Iterations",f.Iterations);
        yield return new("OutsideRange",f.OutsideRange?1:0);
        foreach(var rate in f.Balance)yield return new(rate.Key+" [W]",rate.Value);
        yield return new("Residual [W]",f.Balance.Values.Sum()-2*f.Balance.GetValueOrDefault("Stored"));
    }
    static void Data(TextWriter w,Plate p,Frame f)
    {
        if(p.Physics==null)return;
        w.WriteLine("<FieldData>");
        foreach(var item in Diagnostics(f))
            w.WriteLine($"<DataArray type='Float64' Name='{item.Key}' NumberOfTuples='1' format='ascii'>{Number(item.Value)}</DataArray>");
        w.WriteLine("</FieldData>");
    }

    public static void Field(string path, Plate p, Frame f)
    {
        using var w = new StreamWriter(path);
        if(p.Physics!=null){
            using var rates=new StreamWriter(Path.ChangeExtension(path,"balance.csv"));
            rates.WriteLine("Time [s],Quantity,Value");
            foreach(var item in Diagnostics(f))rates.WriteLine($"{Number(f.Time)},{item.Key},{Number(item.Value)}");
        }
        if (p.Imported is {} solid)
        {
            w.WriteLine("X [mm],Y [mm],Z [mm],Body,Temperature [°C]");
            for(int i=0;i<p.Count;i++) if(solid.Grid.Cells[i]>=0)
            {
                var q=p.Center(i);
                w.WriteLine(Invariant($"{q.X},{q.Y},{q.Z},{solid.Grid.Cells[i]+1},{f.Temperature[i]}"));
            }
            return;
        }
        if (f.Grid is not { } g)
        {
            w.WriteLine((p.Radial ? "Radius" : "X") + " [mm],Temperature [°C]");
            for (int i=0; i<f.Temperature.Length; i++)
            {
                var q = p.Center(i);
                if (p.Solid(q)) w.WriteLine(Invariant($"{q.X+(p.Radial?p.Options.InnerRadius:0)},{f.Temperature[i]}"));
            }
            return;
        }
        w.WriteLine("X [mm],Y [mm],Z [mm],Temperature [°C]");
        for (int i=0; i<f.Temperature.Length; i++)
        {
            var a = g.Points[i%g.Points.Length];
            double z = p.Options.Geometry == GeometryKind.Block ? (i/g.Points.Length+.5)*p.Dz : 0;
            if (g.SliceMaterials!=null && g.Probe(new(a[0]*1000,a[1]*1000),i/g.Points.Length)==null) continue;
            w.WriteLine(Invariant($"{a[0]*1000},{a[1]*1000},{z},{f.Temperature[i]}"));
        }
    }

    public static void Report(string path, Plate p, Frame f)
    {
        using var w = new StreamWriter(path);
        bool direct = f.Steady && f.Dt == 0;
        string method = direct ? $"Steady state / {(p.Nz>1?"CG":"Cholesky")}" :
            p.Options.Scheme == Integrator.Explicit ? "Forward Euler" : $"{p.Options.Scheme} / {p.Options.Method}";
        var materials=p.Imported is {} solid?string.Join(", ",solid.File.Bodies.Select(m=>p.Spec(m).Name)):p.Base.ToString();
        w.WriteLine($"# HeatSim · {(p.Imported==null?p.Options.Geometry.ToString():"Imported solid")}\n\n{p.SpacingText} · {materials} · {method}");
        w.WriteLine(Invariant($"\n{f.Temperature.Length} nodes or cells, {p.Nz} layers, t = {f.Time} s, initial temperature {p.Initial} °C."));
        w.WriteLine("\n## Energy balance (W, positive inward)\n");
        if (f.Grid is null && p.Imported==null)
        {
            for (int i=0;i<2;i++) w.WriteLine(Invariant($"- End {i+1} {f.Flux[i]} W"));
            w.WriteLine(Invariant($"- Net end input {f.Flux.Sum()} W (excludes internal loads and fixed cells)"));
        }
        else
        {
            foreach (var (port,rate) in f.Balance) w.WriteLine(Invariant($"- {port} {rate} W"));
            w.WriteLine(Invariant($"- Residual {f.Balance.Values.Sum()-2*f.Balance.GetValueOrDefault("Stored")} W"));
        }
        w.WriteLine("\n## Probes\n");
        for (int i=0;i<p.Probes.Length;i++)
            w.WriteLine(Invariant($"- {p.ProbeNames[i]} {Probe(p,f,p.Probes[i])} °C"));
        w.WriteLine("\n## Warnings\n");
        if(p.Physics is {} physics){
            w.WriteLine($"- Nonlinear model {physics.Nonlinear}, last iteration count {f.Iterations}");
            if(physics.Boundaries.Any(b=>b.Emissivity>0))w.WriteLine("- Large isothermal surroundings assumed. Cavity and fin self-view are omitted.");
        }
        if (f.OutsideRange) w.WriteLine("- Temperature outside the physical or tabulated range.");
        if (f.Grid?.Unbounded == true) w.WriteLine("- Isolated region with net power.");
        if (!f.OutsideRange && f.Grid?.Unbounded != true) w.WriteLine("None.");
        w.WriteLine("\n## Case definition\n\n```json");
        w.WriteLine(CaseFile.Write(p));
        w.WriteLine("```");
    }

    public static void Series(string path, Plate p, IEnumerable<Frame> frames)
    {
        using var xml = XmlWriter.Create(path,new XmlWriterSettings { Indent=true });
        xml.WriteStartElement("VTKFile");
        xml.WriteAttributeString("type","Collection");
        xml.WriteAttributeString("version","0.1");
        xml.WriteAttributeString("byte_order","LittleEndian");
        xml.WriteStartElement("Collection");
        int index=0;
        foreach (var f in frames)
        {
            string file = $"{Path.GetFileNameWithoutExtension(path)}_{index++:D5}.vtu";
            Vtu(Path.Combine(Path.GetDirectoryName(path)!,file),p,f);
            xml.WriteStartElement("DataSet");
            xml.WriteAttributeString("timestep",Number(f.Time));
            xml.WriteAttributeString("part","0");
            xml.WriteAttributeString("file",file);
            xml.WriteEndElement();
        }
        xml.WriteEndElement();
        xml.WriteEndElement();
    }

    public static void Vtu(string path, Plate p, Frame frame)
    {
        if(p.Imported!=null) {VoxelVtu(path,p,frame);return;}
        var g = frame.Grid ?? throw new InvalidDataException("A triangular mesh is required.");
        int n=g.Points.Length;
        bool block = p.Options.Geometry == GeometryKind.Block;
        bool layered=g.SliceMaterials!=null;
        int planes=layered?2*p.Nz+1:block?p.Nz+2:1, slabs=block?planes-1:1, size=block?6:3;
        double Z(int z) => layered ? z*p.Dz/2000 : block ? Math.Clamp(z-.5,0,p.Nz)*p.Dz/1000 : 0;
        int MaterialId(int[] tri,int z)=>g.MaterialAt(tri,z/2);
        int count=layered?2*g.SliceMaterials!.Count(m=>m>=0):g.Triangles.Length*slabs;
        double[]? conductivity=layered?new double[n*p.Nz]:null;
        if (layered) for(int layer=0;layer<p.Nz;layer++) foreach(var tri in g.Triangles)
        {
            int m=g.MaterialAt(tri,layer);
            if(m>=0) for(int j=0;j<3;j++) conductivity![layer*n+tri[j]]+=p.Conductivity((Material)m);
        }
        // Preserve the actual unknowns. Extend each end to the physical face
        // using the prescribed value or the half-layer film resistance.
        double T(int z,int i)
        {
            int layer=Math.Clamp(layered?z/2:z-1,0,p.Nz-1);
            double t = frame.Temperature[layer*n+i];
            if (!block || z>0 && z<planes-1 && (!layered || z%2==1)) return t;
            if (layered && z>0 && z<planes-1)
            {
                double a=conductivity![(layer-1)*n+i],b=conductivity[layer*n+i];
                return a+b>0?(a*frame.Temperature[(layer-1)*n+i]+b*t)/(a+b):t;
            }
            var edge=p.Edges[z==0?4:5];
            if (edge.Type==Kind.Temperature) return edge.Value;
            double h=edge.Type==Kind.Convection?edge.H:0;
            var q=g.Points[i];
            var mat=p.At(q[0]*1000,q[1]*1000,(layer+.5)*p.Dz);
            if (mat==Material.Void) return t;
            return t+(edge.Heat+h*(edge.Value-t))/(2000*p.Conductivity(mat)/p.Dz+h);
        }
        using var w=new StreamWriter(path);
        w.WriteLine("<VTKFile type=\"UnstructuredGrid\" version=\"0.1\" byte_order=\"LittleEndian\"><UnstructuredGrid>");
        Data(w,p,frame);
        w.WriteLine($"<Piece NumberOfPoints=\"{n*planes}\" NumberOfCells=\"{count}\">");
        void Start(string name,string type="Float64",int components=1) =>
            w.WriteLine($"<DataArray Name=\"{name}\" type=\"{type}\" NumberOfComponents=\"{components}\" format=\"ascii\">");
        void End() => w.WriteLine("</DataArray>");
        w.WriteLine("<Points>");
        Start("Coordinates","Float64",3);
        for (int z=0;z<planes;z++)
            foreach (var a in g.Points) w.WriteLine(Invariant($"{a[0]} {a[1]} {Z(z)}"));
        End();
        w.WriteLine("</Points><PointData Scalars=\"Temperature_C\">");
        Start("Temperature_C");
        for (int z=0;z<planes;z++) for (int i=0;i<n;i++) w.WriteLine(Number(T(z,i)));
        End();
        w.WriteLine("</PointData><Cells>");
        Start("connectivity","Int32");
        for (int z=0;z<slabs;z++) foreach (var tri in g.Triangles)
        {
            if (MaterialId(tri,z)<0) continue;
            int a=tri[0]+z*n,b=tri[1]+z*n,c=tri[2]+z*n;
            w.WriteLine(block?$"{a} {b} {c} {a+n} {b+n} {c+n}":$"{a} {b} {c}");
        }
        End();
        Start("offsets","Int32");
        for (int i=1;i<=count;i++) w.WriteLine(i*size);
        End();
        Start("types","UInt8");
        for (int i=0;i<count;i++) w.WriteLine(block?13:5);
        End();
        w.WriteLine("</Cells><CellData Scalars=\"Material\" Vectors=\"HeatFlux_W_m2\">");
        Start("Material","Int32");
        for (int z=0;z<slabs;z++) foreach (var tri in g.Triangles) if (MaterialId(tri,z)>=0) w.WriteLine(MaterialId(tri,z));
        End();
        Start("HeatFlux_W_m2","Float64",3);
        for (int z=0;z<slabs;z++) foreach (var tri in g.Triangles)
        {
            if (MaterialId(tri,z)<0) continue;
            var a=g.Points[tri[0]]; var b=g.Points[tri[1]]; var c=g.Points[tri[2]];
            double u=b[0]-a[0],v=b[1]-a[1],r=c[0]-a[0],s=c[1]-a[1],det=u*s-v*r;
            double Mid(int i)=>block ? .5*(T(z,i)+T(z+1,i)):T(z,i);
            double ta=Mid(tri[0]),tb=Mid(tri[1])-ta,tc=Mid(tri[2])-ta;
            double dz=0;
            if (block) for (int j=0;j<3;j++) dz+=(T(z+1,tri[j])-T(z,tri[j]))/(3*(Z(z+1)-Z(z)));
            double k=-p.Conductivity((Material)MaterialId(tri,z));
            w.WriteLine(Invariant($"{k*(tb*s-tc*v)/det} {k*(u*tc-r*tb)/det} {k*dz}"));
        }
        End();
        w.WriteLine("</CellData></Piece></UnstructuredGrid></VTKFile>");
    }

    static void VoxelVtu(string path,Plate p,Frame frame)
    {
        var solid=p.Imported!;
        var cells=solid.Grid.Cells;
        int n=solid.Grid.Counts.Sum(),nx=p.Nx+1,plane=nx*(p.Ny+1);
        using var w=new StreamWriter(path);
        w.WriteLine("""<VTKFile type="UnstructuredGrid" version="0.1" byte_order="LittleEndian"><UnstructuredGrid>""");
        Data(w,p,frame);
        w.WriteLine($"""<Piece NumberOfPoints="{plane*(p.Nz+1)}" NumberOfCells="{n}">""");
        w.WriteLine("""<Points><DataArray type="Float64" NumberOfComponents="3" format="ascii">""");
        double h=p.Cell/1000;
        for(int z=0;z<=p.Nz;z++)for(int y=0;y<=p.Ny;y++)for(int x=0;x<=p.Nx;x++)
            w.WriteLine(Invariant($"{x*h} {y*h} {z*h}"));
        w.WriteLine("</DataArray></Points><Cells>");
        void ArrayData(string name,string type,Func<int,int,string> value)
        {
            w.WriteLine($"""<DataArray Name="{name}" type="{type}" format="ascii">""");
            int j=0;
            for(int i=0;i<cells.Length;i++)if(cells[i]>=0)w.WriteLine(value(i,++j));
            w.WriteLine("</DataArray>");
        }
        ArrayData("connectivity","Int32",(i,_)=>{
            int a=i%p.Nx+nx*(i/p.Nx%p.Ny)+plane*(i/p.Plane),b=a+plane;
            return $"{a} {a+1} {a+nx+1} {a+nx} {b} {b+1} {b+nx+1} {b+nx}";
        });
        ArrayData("offsets","Int32",(_,j)=>(8*j).ToString());
        ArrayData("types","UInt8",(_,_)=>"12");
        w.WriteLine("""</Cells><CellData Scalars="Temperature_C">""");
        ArrayData("Temperature_C","Float64",(i,_)=>Number(frame.Temperature[i]));
        ArrayData("Body","Int32",(i,_)=>(cells[i]+1).ToString());
        ArrayData("Material","Int32",(i,_)=>((int)solid.At(i)).ToString());
        w.WriteLine("</CellData></Piece></UnstructuredGrid></VTKFile>");
    }
}
