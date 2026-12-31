using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HeatEditor.Core;

public record SolidOptions(bool Obj,double MmPerUnit,bool YUp=false,double WeldMm=.00001,double Angle=30,bool BestEffort=false);
public record SolidAudit(int Open,int Multiple,int Mixed,int Degenerate,int Shells,double Area,double Volume,double[] Size,string[] Names,int Triangles);
public record VoxelGrid(int[] Dims,int[] Cells,double[][] Faces,int[] Zones,int Differences,int Thin,int[] Counts,double Area,double Volume,double[] Offset,double[][]? Contacts=null);
public record SolidArchive(SolidOptions Transform,string Sha256,byte[] Gzip,Material[] Bodies,Edge[] Boundaries,double[] WattsPerM3);
public record ImportedSolid(SolidArchive File,SolidAudit Audit,VoxelGrid Grid)
{
    public Material At(int i)=>Grid.Cells[i]<0?Material.Void:File.Bodies[Grid.Cells[i]];
    public double[] Areas(double cell)
    {
        var areas=new double[Grid.Zones.Length];
        foreach(var f in Grid.Faces) areas[(int)f[2]]+=f[3]*cell*cell/1e6;
        return areas;
    }
    internal object Loads(Plate p)
    {
        var areas=Areas(p.Cell);
        return new {
            faces=Grid.Faces,
            laws=File.Boundaries.Select((e,i)=>new object[]{(int)e.Type,e.Value,e.H,
                e.Total && e.Heat!=0 ? areas[i]>0?e.Heat/areas[i]:throw new InvalidDataException("Zone has no exposed area."):e.Heat}),
            generation=Grid.Cells.Select((b,i)=>(b,i)).Where(x=>x.b>=0 && File.WattsPerM3[x.b]!=0)
                .Select(x=>new object[]{x.i,File.WattsPerM3[x.b]}),
            points=p.Sources.Select(l=>new object[]{new[]{l.A!.Value.X/1000,l.A.Value.Y/1000,l.A.Value.Z/1000},l.Power})
        };
    }
}

public partial record Plate
{
    public ImportedSolid? Imported {get;init;}
    public bool UsesCells=>OneDimensional || Imported!=null;
}

public static class SolidImport
{
    public const int Limit=64*1024*1024;
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void Progress(nuint percentage);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void Receive(IntPtr bytes,nuint length,[MarshalAs(UnmanagedType.I1)]bool ok);
    [DllImport("heat_solver_rs",CallingConvention=CallingConvention.Cdecl)]
    static extern void hs_voxel(byte[] data,nuint length,[MarshalAs(UnmanagedType.I1)]bool obj,double unit,
        [MarshalAs(UnmanagedType.I1)]bool yUp,double weld,double h,double angle,[MarshalAs(UnmanagedType.I1)]bool best,
        PlanarHandle.Flag flag,Progress progress,Receive receive);

    static (SolidAudit,VoxelGrid?) Run(byte[] bytes,SolidOptions options,double h,CancellationToken cancel,Action<int>? progress)
    {
        cancel.ThrowIfCancellationRequested();
        if(bytes.Length>Limit || options.MmPerUnit is not (1 or 10 or 1000 or 25.4)) throw new InvalidDataException("Invalid file length or units.");
        using var flag=PlanarHandle.hs_flag();
        using var watch=cancel.Register(()=>PlanarHandle.hs_cancel(flag));
        byte[] buffer=[];
        bool success=false;
        void Copy(IntPtr ptr,nuint size,bool ok)
        {
            try {buffer=new byte[checked((int)size)];Marshal.Copy(ptr,buffer,0,buffer.Length);success=ok;}
            catch(Exception){buffer=[];}
        }
        void Report(nuint x){try{progress?.Invoke((int)x);}catch(Exception){PlanarHandle.hs_cancel(flag);}}
        hs_voxel(bytes,(nuint)bytes.Length,options.Obj,options.MmPerUnit/1000,options.YUp,options.WeldMm/1000,
            h/1000,options.Angle,options.BestEffort,flag,Report,Copy);
        cancel.ThrowIfCancellationRequested();
        if(!success)throw new InvalidDataException(Encoding.UTF8.GetString(buffer));
        using var doc=JsonDocument.Parse(buffer);
        var root=doc.RootElement;
        var audit=root[0].Deserialize<SolidAudit>(Settings.Json)!;
        var grid=root[1].Deserialize<VoxelGrid>(Settings.Json);
        cancel.ThrowIfCancellationRequested();
        return (audit,grid);
    }
    public static SolidAudit Inspect(byte[] data,SolidOptions options,CancellationToken token=default)=>Run(data,options,0,token,null).Item1;
    public static Plate Create(byte[] data,SolidOptions options,double cell,CancellationToken token=default,Action<int>? progress=null)
    {
        if(cell is not (>=.01 and <=10000))throw new InvalidDataException("Invalid cell size.");
        var (audit,result)=Run(data,options,cell,token,progress);
        var grid=result!;
        using var memory=new MemoryStream();
        using(var zip=new GZipStream(memory,CompressionLevel.Fastest,true)) zip.Write(data);
        var archive=new SolidArchive(options,Convert.ToHexString(SHA256.HashData(data)),memory.ToArray(),
            Enumerable.Repeat(Material.Steel,audit.Names.Length).ToArray(),Enumerable.Repeat(new Edge(),grid.Zones.Length).ToArray(),new double[audit.Names.Length]);
        var p=new Plate(grid.Dims[0]*cell,grid.Dims[1]*cell,cell,Material.Steel,20,[],Enumerable.Repeat(new Edge(),6).ToArray(),[])
        {
            Imported=new(archive,audit,grid),
            Options=new(){Geometry=GeometryKind.Block,Layers=grid.Dims[2],DepthMm=grid.Dims[2]*cell}
        };
        p.Options.Validate(p);
        token.ThrowIfCancellationRequested();
        return p;
    }
    internal static ImportedSolid Restore(SolidArchive archive,Plate p,CancellationToken token,bool advanced=false)
    {
        if (archive.Gzip==null || archive.Transform==null || archive.Gzip.Length>Limit+65536)throw new InvalidDataException("solid.gzip");
        using var zip=new GZipStream(new MemoryStream(archive.Gzip),CompressionMode.Decompress);
        using var memory=new MemoryStream();
        var chunk=new byte[65536];
        int n;
        while((n=zip.Read(chunk))!=0)
        {
            token.ThrowIfCancellationRequested();
            if(memory.Length+n>Limit)throw new InvalidDataException("solid.gzip");
            memory.Write(chunk,0,n);
        }
        // The cell engine receives these loads once, so a variation would be ignored.
        if(!advanced&&p.Sources.Any(l=>l.Variation!=null))throw new InvalidDataException("Imported solids only accept constant heat sources.");
        var original=memory.ToArray();
        if(Convert.ToHexString(SHA256.HashData(original))!=archive.Sha256)throw new InvalidDataException("solid.sha256");
        var (audit,result)=Run(original,archive.Transform,p.Cell,token,null);
        var grid=result!;
        if(p.Options.Geometry!=GeometryKind.Block || p.Shapes.Length!=0 || p.Outline!=null ||
           !grid.Dims.SequenceEqual(new[]{p.Nx,p.Ny,p.Nz}) || new[]{p.Dx,p.Dy,p.Dz}.Any(x=>Math.Abs(x-p.Cell)>1e-8) ||
           archive.Bodies?.Length!=audit.Names.Length || archive.Bodies.Contains(Material.Void) ||
           archive.WattsPerM3?.Length!=audit.Names.Length || archive.Boundaries?.Length!=grid.Zones.Length ||
           archive.Boundaries.Any(e=>e==null || e.Type==Kind.Convection && e.H<=0) ||
           p.Sources.Any(l=>l.A==null || l.B!=null)) throw new InvalidDataException("solid");
        return new(archive,audit,grid);
    }
}
