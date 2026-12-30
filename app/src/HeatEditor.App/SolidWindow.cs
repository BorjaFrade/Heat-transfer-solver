using Avalonia.Layout;
using Avalonia.Platform.Storage;
using System.Globalization;
using System.Diagnostics;

namespace HeatEditor.App;

sealed partial class SolidWindow : Window
{
    internal readonly SolidView View=new();
    readonly StackPanel form=new(){Spacing=9},actions=Row(),tools=Row();
    readonly TextBlock status=Label("",13),stats=Label("",13),legend=Label("",13,true);
    readonly ComboBox cut=new(){Width=145},axis=new(){ItemsSource=new[]{"X","Y","Z"},SelectedIndex=2};
    readonly Slider slider=new(){Minimum=0,Maximum=1,TickFrequency=1,IsSnapToTickEnabled=true,Width=164};
    readonly Button stop;
    readonly StackPanel colorBar;

    CancellationTokenSource? active;
    Plate model=null!;
    Frame? frame;
    readonly Func<CancellationToken,Task<byte[]>>? source;
    readonly string? saved;
    readonly bool obj;
    byte[] bytes=[];
    bool accepted;
    internal bool Busy=>active!=null;
    internal Frame? Result=>frame;
    internal Plate Model=>model;

    public SolidWindow(string name,bool isObj,Func<CancellationToken,Task<byte[]>>? load=null,string? json=null)
    {
        Title=L("solidTitle")+" · "+name; Width=1160;Height=770;MinWidth=980;MinHeight=590;
        Background=Bg;Foreground=Fg;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        source=load;saved=json;obj=isObj;
        var grid=new Grid {Margin=new(18),Background=Bg,ColumnDefinitions=new("*,357"),RowDefinitions=new("Auto,*,Auto,Auto"),ColumnSpacing=14,RowSpacing=10};
        Place(grid,tools,0,0);
        Place(grid,Label(L("solidTitle"),20,true),1,0);
        var scene=new Grid {RowDefinitions=new("*,Auto,Auto,Auto"),RowSpacing=8};
        Place(scene,View,0,0);
        var scale=Row(0);scale.IsVisible=false;
        for(int i=0;i<32;i++)
        {
            var c=Inferno.Get(i,0,31);
            scale.Children.Add(new Border {Background=new SolidColorBrush(Color.FromRgb(c.Red,c.Green,c.Blue)),Width=4,Height=11});
        }
        var legendRow=Row(10);
        legendRow.Children.Add(scale);legendRow.Children.Add(legend);Place(scene,legendRow,0,1);
        colorBar=scale;
        var cuts=Row();
        cut.ItemsSource=new[]{L("surface3"),L("cut3"),L("section3")};cut.SelectedIndex=0;
        cuts.Children.Add(cut);cuts.Children.Add(axis);cuts.Children.Add(slider);
        cuts.Children.Add(Btn(L("material"),()=>{View.Thermal=false;UpdateView();}));
        cuts.Children.Add(Btn("°C",()=>{View.Thermal=true;UpdateView();}));
        var camera=Btn(L("screenshot"),()=>{if(model!=null)Work(async _=>{
            using var image=Picture();
            if(await Snapshots.Save(this,image,"HeatSim-solid"))status.Text=L("saved3");
        });},new Avalonia.Controls.Shapes.Path{Data=Geometry.Parse(EditorWindow.CameraIcon),Stroke=Fg,StrokeThickness=1.8,Width=20,Height=20,Stretch=Stretch.Uniform});
        camera.Name="screenshot3";camera.Padding=new(8,6);
        cuts.Children.Add(camera);
        Place(scene,cuts,0,2);
        var note=Label(L("orbit3"),12);note.TextWrapping=TextWrapping.Wrap;Place(scene,note,0,3);
        Place(grid,scene,0,1);
        Place(grid,Card(new ScrollViewer {Content=form}),1,1);
        stats.TextWrapping=status.TextWrapping=TextWrapping.Wrap;
        Place(grid,stats,0,2,2);
        var line=Row();
        stop=Btn(L("stop"),()=>active?.Cancel());stop.IsEnabled=false;
        line.Children.Add(stop);line.Children.Add(actions);
        Place(grid,line,0,3);Place(grid,status,1,3);
        Content=grid;
        foreach(var (label,d) in new[]{(L("fit"),-2),("3D",-1),("X",0),("Y",1),("Z",2)})
            tools.Children.Add(Btn(label,()=>{if(d!=-2)cut.SelectedIndex=0;View.Camera(d);}));
        axis.SelectionChanged+=(_,_)=>Slice(true);
        cut.SelectionChanged+=(_,_)=>Slice(true);
        slider.ValueChanged+=(_,_)=>Slice(false);
        View.Pick=Picked;
        Opened+=(_,_)=>Work(async token=>{
            if(saved!=null)
            {
                var p=await Task.Run(()=>CaseFile.Read(saved,out _,token),token);
                await ShowModel(p);Accept();return;
            }
            bytes=await source!(token);
            var info=await Task.Run(()=>SolidImport.Inspect(bytes,new(obj,1,WeldMm:.0000001),token),token);
            Wizard(info);
        });
        Closed+=(_,_)=>active?.Cancel();
    }
    async void Work(Func<CancellationToken,Task> job)
    {
        if(active!=null)return;
        using var cts=new CancellationTokenSource();active=cts;
        form.IsEnabled=actions.IsEnabled=false;stop.IsEnabled=true;status.Text=L("checking");
        try {await job(cts.Token);if(status.Text==L("checking"))status.Text="";}
        catch(OperationCanceledException){status.Text=L("cancelled3");}
        catch(Exception e){status.Text=e.Message;}
        finally {active=null;form.IsEnabled=actions.IsEnabled=true;stop.IsEnabled=false;}
    }
    void Progress(int n)=>Dispatcher.UIThread.Post(()=>{if(Busy)status.Text=$"{n}%";});
    void Section(string key)=>form.Children.Add(Label(L(key),16,true));
    void Note(string text)
    {
        var label=Label(text,13);label.TextWrapping=TextWrapping.Wrap;form.Children.Add(label);
    }
    TextBox Input(string key,double number,StackPanel? parent=null)
    {
        var box=new TextBox {Text=number.ToString("G12",CultureInfo.InvariantCulture),Background=Field,Foreground=Fg,Name=key};
        (parent??form).Children.Add(new StackPanel {Spacing=2,Children={Label(L(key),13),box}});
        return box;
    }
    static double Value(TextBox box,double min=-1e12,double max=1e12)
    {
        if(!double.TryParse(box.Text?.Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out double v)||
            !double.IsFinite(v)||v<min||v>max)throw new InvalidDataException(L(box.Name!)+" · "+string.Format(L("invalid"),min,max));
        return v;
    }
    ComboBox Select(string key,string[] labels,int index,StackPanel? parent=null)
    {
        var combo=new ComboBox {ItemsSource=labels,SelectedIndex=index,HorizontalAlignment=HorizontalAlignment.Stretch,Name=key};
        (parent??form).Children.Add(new StackPanel {Spacing=2,Children={Label(L(key),13),combo}});
        return combo;
    }
    Button ActionButton(string key,Action action,bool main=false)
    {
        var b=Btn(L(key),action);b.Name=key;
        if(main){b.Background=Accent;b.Foreground=Ink("#FFFFFF","#240F18");}
        actions.Children.Add(b);return b;
    }
    void Wizard(SolidAudit info)
    {
        Section("prepare3");Note(L("uniform3"));
        double[] factors=[1,10,1000,25.4];
        int suggested=info.Size.Max()<.002?2:0;
        var unit=Select("unit3",["mm","cm","m",L("inch3")],suggested);
        var up=Select("vertical3",["Z","Y"],0);
        var cell=Input("spacing3",Math.Max(.01,Math.Round(info.Size.Max()*1000*factors[suggested]/50,5)));
        var weld=Input("weld3",.00001);
        var angle=Input("angle3",30);
        var confirm=new CheckBox {Content=L("confirm3"),Name="confirm3"};
        var best=new CheckBox {Content=L("effort3"),Name="effort3"};
        form.Children.Add(confirm);form.Children.Add(best);
        var estimate=Label("",13);estimate.TextWrapping=TextWrapping.Wrap;form.Children.Add(estimate);
        var preview=ActionButton("preview3",()=>Work(async token=>{
            var options=new SolidOptions(obj,factors[unit.SelectedIndex],up.SelectedIndex==1,Value(weld,.000001,1000),Value(angle,0,180),best.IsChecked==true);
            double h=Value(cell,.01,10000);
            var p=await Task.Run(()=>SolidImport.Create(bytes,options,h,token,Progress),token);
            await ShowModel(p);
            status.Text=L("checked3");
        }),true);
        var accept=ActionButton("accept3",Accept);
        void Estimate()
        {
            accept.IsEnabled=false;
            preview.IsEnabled=confirm.IsChecked==true;
            try
            {
                var size=info.Size.Select(x=>x*1000*factors[unit.SelectedIndex]).ToArray();
                if(up.SelectedIndex==1)(size[1],size[2])=(size[2],size[1]);
                double h=Value(cell,.01,10000);
                double count=size.Aggregate(1d,(a,b)=>a*(Math.Max(1,Math.Ceiling(b/h-1e-9))+2));
                estimate.Text=string.Join(" × ",size.Select(x=>x.ToString("G6")))+" mm\n"+string.Format(L("estimate3"),count,count*560/1048576);
                if(count>1e6){preview.IsEnabled=false;estimate.Text+="\n"+L("limit3");}
            }
            catch(Exception e){preview.IsEnabled=false;estimate.Text=e.Message;}
        }
        foreach(var input in new[]{cell,weld,angle})input.TextChanged+=(_,_)=>Estimate();
        unit.SelectionChanged+=(_,_)=>{confirm.IsChecked=false;Estimate();};
        up.SelectionChanged+=(_,_)=>Estimate();
        confirm.IsCheckedChanged+=(_,_)=>Estimate();best.IsCheckedChanged+=(_,_)=>Estimate();
        stats.Text=AuditText(info);
        Estimate();
    }
    // The solid with its color scale, as it is on screen.
    internal SkiaSharp.SKBitmap Picture()
    {
        var root=(Control)Content!;
        var a=View.TranslatePoint(default,root)!.Value;
        var row=(Control)legend.Parent!;
        var b=row.TranslatePoint(new(0,row.Bounds.Height),root)!.Value;
        return Snapshots.Render(root,new(a.X,a.Y,View.Bounds.Width,b.Y-a.Y+6),2);
    }
    static string AuditText(SolidAudit a)=>string.Format(L("audit3"),a.Triangles,a.Open,a.Multiple,a.Mixed,a.Degenerate,a.Shells,a.Names.Length);
    async Task ShowModel(Plate p)
    {
        model=p;frame=null;
        var solid=p.Imported!;
        var g=solid.Grid;var a=solid.Audit;
        stats.Text=AuditText(a)+"\n"+string.Format(L("metrics3"),g.Counts.Sum(),g.Volume*1e9,g.Volume/a.Volume-1,g.Area*1e6,g.Area/a.Area-1,g.Differences);
        if(g.Thin>0)stats.Text+=" · "+string.Format(L("thin3"),g.Thin);
        if(g.Counts.Contains(0))stats.Text+=" · "+L("missing3");
        if(solid.File.Transform.BestEffort)stats.Text+=" · "+L("effort3");
        cut.SelectedIndex=0;View.Camera(-1);
        await View.Rebuild(p);UpdateView();
        foreach(var b in actions.Children.OfType<Button>())if(b.Name=="accept3")b.IsEnabled=true;
    }
    void Accept()
    {
        accepted=true;form.Children.Clear();actions.Children.Clear();
        BuildEditor();
    }
    async void Slice(bool reset)
    {
        if(model==null || axis.SelectedIndex<0)return;
        int d=axis.SelectedIndex;
        slider.IsEnabled=axis.IsEnabled=cut.SelectedIndex>0;
        if(reset)
        {
            slider.Maximum=model.Imported!.Grid.Dims[d]-2;
            slider.Minimum=1;slider.Value=Math.Round(slider.Maximum/2);
            if(cut.SelectedIndex==0)View.Camera(-1);
        }
        await View.Rebuild(model,cut.SelectedIndex==0?-1:d,(int)slider.Value,cut.SelectedIndex==2);
        UpdateView();
    }
    void UpdateView()
    {
        if(model==null)return;
        colorBar.IsVisible=View.Thermal&&frame!=null;
        View.FieldData(model,frame);
        legend.Text=(View.Thermal&&frame!=null?$"{View.Range.Lo:G5} – {View.Range.Hi:G5} °C":L("material"))+
            (cut.SelectedIndex>0?$"    {axis.SelectedItem} = {(slider.Value+.5)*model.Cell:G5} mm":"");
        if(accepted && frame!=null && zones.SelectedIndex>=0)
            legend.Text+=$"    {L("zone3")} {zones.SelectedIndex+1} · {frame.Balance.GetValueOrDefault($"Zone({zones.SelectedIndex+1})"):G6} W";
    }
}
