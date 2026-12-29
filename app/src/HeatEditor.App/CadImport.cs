using Avalonia.Layout;
using System.Globalization;

namespace HeatEditor.App;

sealed class CadCanvas : Control
{
    CadPreview? preview;
    public void Show(CadPreview? value) { preview=value; InvalidateVisual(); }
    public override void Render(DrawingContext c)
    {
        c.DrawRectangle(Field,null,new Rect(Bounds.Size),12,12);
        if (preview is not { } p) return;
        var points=p.Paths.Concat(p.Open).Concat(p.Removed).SelectMany(a=>a).ToArray();
        if (points.Length==0) return;
        double left=points.Min(q=>q.X),top=points.Min(q=>q.Y),width=points.Max(q=>q.X)-left,height=points.Max(q=>q.Y)-top;
        double scale=Math.Min((Bounds.Width-40)/Math.Max(.001,width),(Bounds.Height-40)/Math.Max(.001,height));
        Point Pixel(Position q)=>new((q.X-left-width/2)*scale+Bounds.Width/2,(q.Y-top-height/2)*scale+Bounds.Height/2);
        void Draw(Position[] line,IBrush brush,bool close)
        {
            if (line.Length<2) return;
            var path=new StreamGeometry();
            using (var ctx=path.Open())
            {
                ctx.BeginFigure(Pixel(line[0]),false);
                for (int i=1;i<line.Length;i++) ctx.LineTo(Pixel(line[i]));
                ctx.EndFigure(close);
            }
            c.DrawGeometry(null,new Pen(brush,2),path);
            if (!close) foreach (var pt in new[]{line[0],line[^1]}) c.DrawEllipse(brush,null,Pixel(pt),4,4);
        }
        IBrush[] colors=[Accent,Ink("#127764","#4FD2BA"),Ink("#3157A7","#89B7FF")];
        for (int i=0;i<p.Paths.Length;i++) Draw(p.Paths[i],colors[i%colors.Length],true);
        foreach (var open in p.Open) Draw(open,Brushes.OrangeRed,false);
        foreach (var small in p.Removed) Draw(small,Brushes.DarkOrange,small.Length>2);
    }
}

sealed class CadImport : Window
{
    readonly CadCanvas canvas=new();
    readonly TextBlock stats=Label("",16,true), warnings=Label("",13);
    readonly StackPanel inputs=new(){Spacing=9};
    readonly Dictionary<string,Func<CadLayer>> layers=[];
    readonly TextBox units,scale,join,chord,remove;
    readonly ComboBox detail;
    readonly CheckBox skip=new() { Name="skipOpen", Content=L("cadSkipOpen"), IsVisible=false };
    readonly Button apply;
    readonly Plate current;
    readonly Func<Stream> source;
    readonly bool dwg;
    readonly string libraryFile;
    CancellationTokenSource? active;
    CadDrawing? drawing;
    Plate? ready;
    MaterialSpec[] choices=[];
    bool initializing=true;
    public CadImport(Plate plate,Func<Stream> open,bool experimental,string? libraryPath=null)
    {
        libraryFile=libraryPath??MaterialLibrary.PathName;
        current=plate; source=open; dwg=experimental;
        Title=L("cadImport"); Width=980; Height=680; MinWidth=830; MinHeight=520;
        Background=Bg; Foreground=Fg; WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var grid=new Grid { Margin=new(18),ColumnDefinitions=new("*,390"),RowDefinitions=new("Auto,*,Auto"),ColumnSpacing=16,RowSpacing=12 };
        Place(grid,Label(Title,21,true),0,0);
        Place(grid,stats,1,0);
        var left=new Grid { RowDefinitions=new("*,Auto"),RowSpacing=8 };
        Place(left,canvas,0,0);
        warnings.TextWrapping=TextWrapping.Wrap;
        Place(left,new ScrollViewer { Content=warnings, MaxHeight=145 },0,1);
        Place(grid,left,0,1);
        Place(grid,Card(new ScrollViewer { Content=inputs }),1,1);
        var hint=Label(L(experimental?"dwgHint":"cadHint"),13);
        hint.TextWrapping=TextWrapping.Wrap;
        Place(grid,hint,0,2);
        var buttons=Row();
        buttons.HorizontalAlignment=HorizontalAlignment.Right;
        buttons.Children.Add(Btn(L("cancel"),()=>Close()));
        apply=Btn(L("cadApply"),()=>{ if (ready!=null) Close(ready); });
        apply.Name="importDrawing"; apply.Background=Accent; apply.Foreground=Ink("#FFFFFF","#240F18"); apply.IsEnabled=false;
        buttons.Children.Add(apply); Place(grid,buttons,1,2);
        Content=grid;
        TextBox Input(string key,string value)
        {
            var row=Row();
            var field=Box(value); field.Width=105;
            row.Children.Add(field); row.Children.Add(Label(L(key),13)); inputs.Children.Add(row);
            return field;
        }
        units=Input("cadUnits",""); scale=Input("cadScale","1");
        join=Input("cadJoin","0.01"); chord=Input("cadChord","0"); remove=Input("cadRemove","0");
        skip.IsCheckedChanged+=(_,_)=>Refresh(); inputs.Children.Add(skip);
        detail=Pick(["coarse","normal","fine"],1);
        inputs.Children.Add(Label(L("mesh"),14,true)); inputs.Children.Add(detail);
        inputs.Children.Add(Label(L("cadLayers"),15,true));
        Opened+=async (_,_)=>await LoadDrawing();
        Closed+=(_,_)=>active?.Cancel();
    }
    TextBox Box(string text)
    {
        var box=new TextBox { Text=text, Background=Field, Foreground=Fg, Width=85 };
        box.TextChanged+=(_,_)=>Refresh();
        return box;
    }
    ComboBox Pick(string[] keys,int index)
    {
        var combo=new ComboBox { ItemsSource=keys.Select(L).ToArray(), SelectedIndex=index,MinWidth=140 };
        combo.SelectionChanged+=(_,_)=>Refresh();
        return combo;
    }
    static double Number(TextBox field)=>double.TryParse(field.Text?.Replace(',','.'),NumberStyles.Float,
        CultureInfo.InvariantCulture,out double n) && double.IsFinite(n)?n:throw new InvalidDataException(L("cadValue"));
    async Task LoadDrawing()
    {
        stats.Text=L("wait");
        try
        {
            drawing=await Task.Run(()=>{using var file=source(); return CadDrawing.Read(file,dwg);});
            if (!IsVisible) return;
            units.Text=drawing.Unit?.ToString(CultureInfo.InvariantCulture)??"";
            units.PlaceholderText=L("cadRequired");
            choices=current.Materials.Select(current.Spec).Concat(MaterialLibrary.Load(libraryFile)).Distinct().ToArray();
            foreach (string name in drawing.Layers)
            {
                var include=new CheckBox { Content=drawing.Hidden.Contains(name)?name+" · "+L("cadHidden"):name, IsChecked=!drawing.Hidden.Contains(name) };
                include.IsCheckedChanged+=(_,_)=>Refresh();
                var material=new ComboBox {Width=162,ItemsSource=new[]{L("cadNested"),L("void")}.Concat(choices.Select(m=>m.Name)).ToArray(),SelectedIndex=0};
                material.SelectionChanged+=(_,_)=>Refresh();
                var condition=Pick(["insulated","fixed","convection"],0);
                var t=Box("20"); var h=Box("50");
                var selectors=Row(); selectors.Children.Add(material); selectors.Children.Add(condition);
                var values=Row(); values.Children.Add(t); values.Children.Add(Label("°C")); values.Children.Add(h); values.Children.Add(Label("W/(m² K)"));
                void Update() { values.IsVisible=condition.SelectedIndex!=0; h.IsEnabled=condition.SelectedIndex==2; }
                condition.SelectionChanged+=(_,_)=>Update(); Update();
                inputs.Children.Add(new StackPanel { Spacing=4, Children={include,selectors,values} });
                layers[name]=()=>{
                    if (include.IsChecked!=true) return new(false);
                    var kind=(Kind)condition.SelectedIndex;
                    var edge=new Edge(kind,kind==Kind.Insulated?20:Number(t),kind==Kind.Convection?Number(h):50);
                    if (edge.H<=0 || edge.Value is < -200 or > 2000) throw new InvalidDataException(L("cadValue"));
                    return new(include.IsChecked==true,material.SelectedIndex switch {0=>null,1=>Material.Void,_=>(Material)(5+material.SelectedIndex-2)},edge);
                };
            }
            initializing=false;
            Refresh();
        }
        catch(Exception e) { stats.Text=L("failed"); warnings.Text=e.Message; }
    }

    async void Refresh()
    {
        if (initializing || drawing==null) return;
        active?.Cancel(); active=new();
        var token=active.Token;
        apply.IsEnabled=false; ready=null; stats.Text=L("checking"); warnings.Text="";
        try
        {
            await Task.Delay(200,token);
            if (string.IsNullOrWhiteSpace(units.Text)) throw new InvalidDataException(L("cadMissing"));
            double error=Number(chord);
            bool block=current.Options.Geometry==GeometryKind.Block;
            var settings=new CadOptions(Number(units),Number(scale),Number(join),error==0?null:error,Number(remove),
                (MeshLevel)detail.SelectedIndex,layers.ToDictionary(k=>k.Key,k=>k.Value()),block?current.Nz:1,block?current.Depth:10,skip.IsChecked==true);
            var view=await Task.Run(()=>drawing.Preview(settings,token),token);
            token.ThrowIfCancellationRequested();
            canvas.Show(view);
            if (view.Open.Length>0) skip.IsVisible=true;
            stats.Text=$"{view.Width:G6} × {view.Height:G6} mm";
            warnings.Text=string.Join("\n",view.Warnings);
            if (view.Model is not { } p) return;
            var ids=new Dictionary<Material,Material>();
            foreach(var m in p.Used.ToArray()) if((int)m>=5)
            {
                p=p.Include(choices[(int)m-5],out var id);
                ids[m]=id;
            }
            Material Resolve(Material m)=>ids.GetValueOrDefault(m,m);
            p=p with {Base=Resolve(p.Base),Outline=p.Outline! with {Material=Resolve(p.Base)},
                Shapes=p.Shapes.Select(s=>s with {Material=Resolve(s.Material)}).ToArray(), Initial=current.Initial,Thickness=current.Thickness,
                Options=p.Options with { Geometry=block?GeometryKind.Block:GeometryKind.Plate } };
            int count=await Task.Run(()=>{
                var validated=CaseFile.Read(CaseFile.Write(p));
                using var solver=new PlanarSolver(validated,token);
                return solver.Grid.Points.Length*p.Nz;
            },token);
            token.ThrowIfCancellationRequested();
            stats.Text+=$" · {count:N0} {L("nodes")}";
            ready=p; apply.IsEnabled=true;
        }
        catch(OperationCanceledException) { }
        catch(Exception e) { if (!token.IsCancellationRequested) { warnings.Text+="\n"+e.Message; if (stats.Text==L("checking")) stats.Text=L("failed"); } }
    }
}
