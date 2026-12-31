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
            mode.SelectedIndex=1;await Wait();
            Find<TextBox>("end3").Text="2000";
            Click("run");await Wait();
            if(dialog.Result?.AtEnd!=true)throw new InvalidOperationException("Transient failed.");
            capture("solid-chart",dialog);
            var last=dialog.Result;
            foreach(var px in new[]{"10","88"})
            {
                Find<TextBox>("x3").Text=px;Find<TextBox>("y3").Text=Find<TextBox>("z3").Text="49";
                dialog.GetVisualDescendants().OfType<Button>().Single(b=>Avalonia.Automation.AutomationProperties.GetName(b)==L("probe"))
                    .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            }
            if(dialog.Result!=last || dialog.Model.ProbeLetter(1)!="B" || dialog.Traces.Any(t=>t.Count<20 || t[^1].Time!=last.Time))
                throw new InvalidOperationException("Solid probes lost the history.");
            dialog.Show(300,true);await Task.Delay(100);
            if(Math.Abs(dialog.Result.Time-300)>20 || dialog.Result.Temperature.SequenceEqual(last.Temperature))
                throw new InvalidOperationException("Solid rewind failed.");
            capture("solid-rewind",dialog);
            using(var image=dialog.Picture())File.WriteAllBytes(Path.Combine(directory,"solid-screenshot-rewind.png"),Snapshots.Encode(image,false));
            string film=Path.Combine(directory,"solid.mp4");
            double shown=dialog.Result.Time;
            var filmed=Stopwatch.StartNew();
            if(!await dialog.RecordVideo(film,5) || new FileInfo(film).Length<30000 || dialog.Result.Time!=shown)
                throw new InvalidOperationException("Solid video failed.");
            Console.WriteLine($"Solid video in {filmed.Elapsed.TotalSeconds:F1} s, {new FileInfo(film).Length/1024} KiB");
            var cancelled=dialog.RecordVideo(Path.Combine(directory,"solid-cancelled.mp4"),5);
            await Task.Delay(300);Click("stop");
            if(await cancelled)throw new InvalidOperationException("Solid video cancel failed.");
            dialog.Show(1e9,true);
            if(dialog.Result!=last)throw new InvalidOperationException("The solid did not return to its last instant.");
            var export=ExportWindow.Report(dialog,dialog.Source(true));
            var closing=export.ShowDialog(dialog);
            await export.WriteReport(Path.Combine(directory,"solid.pdf"),"Imported wall","HeatSim review","");
            export.Close();await closing;
            await ExportWindow.Data(dialog,dialog.Source(false)).WriteData(new RawData(dialog.Model){AllNodes=true,Every=10,Format=RawFormat.Json},Path.Combine(directory,"solid-data.json"));
            // Pause, look back, resume and stop a run that would take hours.
            var tree=dialog.GetVisualDescendants().OfType<Expander>().Single();
            tree.IsExpanded=true;await Task.Delay(300);
            Find<TextBox>("end3").Text="1e9";Find<TextBox>("step3").Text="0.01";
            Click("run");await Task.Delay(700);
            if(!dialog.Busy)throw new InvalidOperationException("The long solid run ended early. "+dialog.Last);
            Click("run");await Task.Delay(300);
            double paused=dialog.Last;await Task.Delay(300);
            if(dialog.Last!=paused || paused<=0)throw new InvalidOperationException("Solid pause failed.");
            dialog.Show(paused/2,true);await Task.Delay(100);
            if(dialog.Result.Time>=paused || !dialog.Busy)throw new InvalidOperationException("Solid rewind while paused failed.");
            capture("solid-paused",dialog);
            Click("run");await Task.Delay(400);
            if(dialog.Last<=paused || dialog.Result.Time!=dialog.Last)throw new InvalidOperationException("Solid resume failed.");
            Click("stop");await Wait();
            if(dialog.Result==null)throw new InvalidOperationException("Stop lost the solid field.");
            Console.WriteLine("Solid review complete");
        }
        finally {dialog.Close();await closed;}
    }
}
