using HeatEditor.Core;
using System.Xml.Linq;
using System.Globalization;

public class ExportTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void ReadVtu(int layers)
    {
        var p=new Plate(10,10,2,Material.Steel,0,[],
            [new(Kind.Temperature,0),new(Kind.Temperature,10),new(),new(),new(),new()],[new(5,5)]) {
                Options=new() { Geometry=layers==1?GeometryKind.Plate:GeometryKind.Block, Layers=layers,DepthMm=9 }
            };
        var f=Equilibrium.Solve(p);
        var g=f.Grid!;
        string dir=Directory.CreateTempSubdirectory().FullName;
        try
        {
            Export.Series(Path.Combine(dir,"case.pvd"),p,[f,f with { Time=1.5 }]);
            var files=XDocument.Load(Path.Combine(dir,"case.pvd")).Descendants("DataSet").ToArray();
            Assert.Equal("1.5",(string?)files[1].Attribute("timestep"));
            var data=XDocument.Load(Path.Combine(dir,files[0].Attribute("file")!.Value));
            double[] Values(string name) => data.Descendants("DataArray").Single(a=>(string?)a.Attribute("Name")==name)
                .Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Select(x=>double.Parse(x,CultureInfo.InvariantCulture)).ToArray();
            var xyz=Values("Coordinates");
            var t=Values("Temperature_C");
            int n=g.Points.Length, width=layers==1?3:6;
            Assert.Equal(n*(layers==1?1:layers+2),t.Length);
            Assert.Equal(3*t.Length,xyz.Length);
            for (int i=0;i<t.Length;i++)
            {
                Assert.Equal(g.Points[i%n][0],xyz[3*i]);
                Assert.Equal(g.Points[i%n][1],xyz[3*i+1]);
                Assert.Equal(1000*xyz[3*i],t[i],6);
            }
            var cells=Values("connectivity").Select(x=>checked((int)x)).ToArray();
            var types=Values("types");
            var flux=Values("HeatFlux_W_m2");
            Assert.Equal(g.Triangles.Length*(layers==1?1:layers+1),types.Length);
            Assert.Equal(types.Length*width,cells.Length);
            Assert.All(Values("Material"),v=>Assert.Equal(0,v));
            for (int i=0;i<types.Length;i++)
            {
                Assert.Equal(width==3?5:13,types[i]);
                int j=i*width, a=cells[j]*3,b=cells[j+1]*3,c=cells[j+2]*3;
                Assert.True((xyz[b]-xyz[a])*(xyz[c+1]-xyz[a+1])>(xyz[c]-xyz[a])*(xyz[b+1]-xyz[a+1]));
                for (int k=0;k<width;k++)
                    Assert.Equal(g.Triangles[i%g.Triangles.Length][k%3]+n*(i/g.Triangles.Length+k/3),cells[j+k]);
                if (width==6) Assert.True(xyz[a+3*n+2]>xyz[a+2]);
                Assert.Equal(-45000,flux[3*i],4);
                Assert.Equal(0,flux[3*i+1],4);
                Assert.Equal(0,flux[3*i+2],4);
            }
            Export.Probes(Path.Combine(dir,"test.csv"),p,[(.5,[1.25])]);
            Assert.Equal("0.5,1.25",File.ReadAllLines(Path.Combine(dir,"test.csv"))[1]);
        }
        finally { Directory.Delete(dir,true); }
    }
}
