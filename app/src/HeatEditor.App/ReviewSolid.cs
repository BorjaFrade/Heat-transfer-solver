using Avalonia.VisualTree;
using System.Diagnostics;
using System.Xml.Linq;

namespace HeatEditor.App;

public partial class EditorWindow
{
    static byte[] TestStl()
    {
        using var buffer=new MemoryStream();
        using var writer=new BinaryWriter(buffer);
        writer.Write(new byte[80]);writer.Write(12);
        foreach(var face in new int[][]{[0,2,3,1],[4,5,7,6],[0,1,5,4],[2,6,7,3],[0,4,6,2],[1,3,7,5]})
            foreach(int j in new[]{1,2})
            {
                writer.Write(new byte[12]);
                foreach(int v in new[]{face[0],face[j],face[j+1]})
                    for(int i=0;i<3;i++)writer.Write(98f*((v>>i)&1));
                writer.Write((ushort)0);
            }
        return buffer.ToArray();
    }
    async Task ReviewSolid(string directory,Action<string,Window> capture)
    {
        var dialog=new SolidWindow("cube.stl",false,_=>Task.FromResult(TestStl())) {FontFamily=FontFamily,RequestedThemeVariant=ActualThemeVariant};
        var closed=dialog.ShowDialog(this);
        T Find<T>(string name) where T:Control=>dialog.GetVisualDescendants().OfType<T>().Single(c=>c.Name==name);
        void Click(string name)
        {
            var b=Find<Button>(name);
            if(!b.IsEffectivelyEnabled)throw new InvalidOperationException(name);
            b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        }
        async Task Wait()
        {
            await Task.Delay(150);
            var timer=Stopwatch.StartNew();
            while(dialog.Busy && timer.Elapsed.TotalSeconds<60)await Task.Delay(30);
            if(dialog.Busy)throw new TimeoutException();
            await Task.Delay(120);
        }
        try
        {
            await Wait();
            Find<TextBox>("spacing3").Text="1";
            Find<CheckBox>("confirm3").IsChecked=true;
            await Wait();
            Click("preview3");await Wait();
            capture("solid-preview",dialog);
            if(dialog.Model.Count!=1000000)throw new InvalidOperationException("Expected 100³ grid.");
            int start=dialog.View.Draws;
            var watch=Stopwatch.StartNew();
            for(int i=0;i<60;i++){dialog.View.Orbit(.04,.005);await Task.Delay(16);}
            Console.WriteLine($"100³ grid, {dialog.View.Draws-start} draws in {watch.Elapsed.TotalSeconds:F3} s");
            Find<TextBox>("spacing3").Text="4.9";
            await Wait();Click("preview3");await Wait();
            Click("accept3");await Wait();
            var zones=Find<ComboBox>("zoneSelect3");
            for(int i=0;i<2;i++)
            {
                zones.SelectedIndex=(int)dialog.Model.Imported!.Grid.Faces.First(f=>f[1]==i)[2];
                Find<ComboBox>("condition3").SelectedIndex=1;
                Find<TextBox>("temp3").Text=i==0?"100":"0";
                dialog.Run(true);await Wait();
            }
            capture("solid-field",dialog);
            using(var image=dialog.Picture())File.WriteAllBytes(Path.Combine(directory,"solid-screenshot.png"),Snapshots.Encode(image,false));
            if(dialog.Result==null || Math.Abs(dialog.Result.Balance.Values.Max()-441)>.001)throw new InvalidOperationException("3D wall solve failed.");
            Console.WriteLine($"STL wall {dialog.Result.Balance.Values.Max():G12} W");
            var path=Path.Combine(directory,"solid.vtu");
            HeatEditor.Core.Export.Vtu(path,dialog.Model,dialog.Result);
            if(XDocument.Load(path).Descendants("Piece").Single().Attribute("NumberOfCells")?.Value!="8000")throw new InvalidDataException(path);
            File.WriteAllText(Path.Combine(directory,"solid.json"),CaseFile.Write(dialog.Model));
            var mode=dialog.GetVisualDescendants().OfType<ComboBox>().Single(c=>c.Items.Contains(L("section3")));
            mode.SelectedIndex=2;await Wait();
            capture("solid-slice",dialog);
            Click("run");await Wait();
            if(dialog.Result?.AtEnd!=true)throw new InvalidOperationException("Transient failed.");
            Console.WriteLine("Solid review complete");
        }
        finally {dialog.Close();await closed;}
    }
}
