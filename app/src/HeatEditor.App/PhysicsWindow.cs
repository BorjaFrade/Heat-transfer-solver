using System.Globalization;
namespace HeatEditor.App;

sealed class PhysicsWindow : Window
{
    internal static async void Open(Window owner,Plate p,Action<Plate> apply)
    {
        var dialog=new PhysicsWindow(p){FontFamily=owner.FontFamily,RequestedThemeVariant=owner.ActualThemeVariant};
        if(await dialog.ShowDialog<Plate?>(owner) is {} next)apply(next);
    }
    readonly StackPanel form=new(){Spacing=9,Margin=new(18)};
    readonly StackPanel fields=new(){Spacing=8};
    readonly ComboBox target=new(){MinWidth=320};
    readonly TextBox instant=new();
    readonly TextBlock error=Label("",13);
    readonly Plate plate;
    ThermalPhysics data;
    readonly Edge[] edges;
    PhysicsWindow(Plate p)
    {
        plate=p;edges=p.PhysicsEdges();data=p.Physics??new([]);
        Title=L("physics5");Width=470;Height=620;Background=Field;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Content=new ScrollViewer{Content=form};
        var names=edges.Select((e,i)=>$"{L(p.Imported!=null?"zone3":"surface5")} {i+1} · {L(e.Type switch{Kind.Temperature=>"fixed",Kind.Convection=>"convection",_=>"insulated"})}")
            .Concat(p.Points.Select((_,i)=>$"{L("pin3")} {i+1}"))
            .Concat(Enumerable.Range(0,p.Imported?.File.Bodies.Length??0).Select(i=>$"{L("generation3")} {i+1}")).ToArray();
        target.ItemsSource=names;target.SelectedIndex=0;
        target.SelectionChanged+=(_,_)=>Refresh();
        if(data.Axes is {Count:>0}) form.Children.Add(Label(L("axes5"),12));
        form.Children.Add(target);form.Children.Add(fields);
        form.Children.Add(Label(L("instant5"),13));
        instant.Text=data.Instant?.ToString(CultureInfo.InvariantCulture);
        form.Children.Add(instant);error.Foreground=Accent;error.TextWrapping=TextWrapping.Wrap;
        form.Children.Add(error);form.Children.Add(Btn(L("apply"),Save));
        Refresh();
    }
    void Save()
    {
        try{
            data=data with{Instant=string.IsNullOrWhiteSpace(instant.Text)?null:double.Parse(instant.Text,CultureInfo.InvariantCulture)};
            data.Validate(plate);
            Close(plate with{Physics=data.Tables().Any()||data.Contacts?.Length>0||data.Axes?.Count>0?data:null});
        }catch(Exception e){error.Text=e.Message;}
    }
    void Table(string title,string unit,double initial,Variation? current,Action<Variation?> set)
    {
        var check=new CheckBox{Content=L(title)+" · "+L("table"),IsChecked=current!=null};
        fields.Children.Add(check);
        check.IsCheckedChanged+=(_,_)=>{
            set(check.IsChecked==true?new Variation(VariationKind.Table){Points=[[0,initial],[1,initial]]}:null);
            Refresh();
        };
        if(current==null)return;
        var source=new Source(initial){Variation=current};
        fields.Children.Add(new PowerCurve(source,unit));
        EditorWindow.TableFields(this,fields,source,unit,l=>{set(l.Variation);Refresh();});
    }
    void Refresh()
    {
        fields.Children.Clear();
        int i=target.SelectedIndex;
        if(i<0)return;
        if(i>=edges.Length){
            int j=i-edges.Length;
            bool pin=j<plate.Points.Length;
            if(!pin)j-=plate.Points.Length;
            var map=new Dictionary<int,Variation>((pin?data.Fixed:data.Generation)??[]);
            Table(pin?"temp3":"generation3",pin?"°C":"W/m³",pin?plate.Points[j].Temperature:plate.Imported!.File.WattsPerM3[j],
                map.GetValueOrDefault(j),v=>{
                    if(v==null)map.Remove(j);else map[j]=v;
                    data=pin?data with{Fixed=map}:data with{Generation=map};
                });
            return;
        }
        var e=edges[i];var b=data.Boundaries.FirstOrDefault(b=>b.Index==i)??new(i);
        if(b.Emissivity>0){
            var warning=Label(L("cavity5"),13);warning.TextWrapping=TextWrapping.Wrap;warning.Foreground=Accent;fields.Children.Add(warning);
        }
        void Set(BoundaryLaw law)=>data=data with{Boundaries=data.Boundaries.Where(x=>x.Index!=i).Append(law).ToArray()};
        if(e.Type!=Kind.Insulated)Table("temp3","°C",e.Value,b.Temperature,v=>Set(b with{Temperature=v}));
        if(e.Type==Kind.Convection)Table("film3","W/(m² K)",e.H,b.Film,v=>Set(b with{Film=v}));
        if(e.Type!=Kind.Temperature)Table("applied",e.Total?"W":"W/m²",e.Heat,b.Flux,v=>Set(b with{Flux=v}));
    }
}
