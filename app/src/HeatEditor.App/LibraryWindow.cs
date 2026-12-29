using Avalonia.Layout;
using Avalonia.Platform.Storage;
using System.Globalization;

namespace HeatEditor.App;

public partial class EditorWindow
{
    async void EditMaterial(bool assign)
    {
        try
        {
            var dialog=new LibraryWindow(vm.Model,vm.Selection,assign,MaterialLibrary.PathName)
                {FontFamily=FontFamily,RequestedThemeVariant=ActualThemeVariant};
            if(await dialog.ShowDialog<Plate?>(this) is {} next) vm.Edit(next,vm.Selection);
        }
        catch(Exception e) { await LibraryWindow.Error(this,e); }
    }
}

sealed class LibraryWindow : Window
{
    readonly string file;
    readonly Plate model;
    readonly int target;
    readonly ListBox list=new(){Background=Field};
    readonly TextBox search=new(){PlaceholderText=L("findMaterial"),Background=Field};
    readonly ComboBox scope=new(){ItemsSource=new[]{L("library"),L("caseMaterials")},SelectedIndex=0,HorizontalAlignment=HorizontalAlignment.Stretch};
    readonly TextBlock status=Label("",13);
    readonly TextBlock capacity=Label("",14,true);
    readonly Border color=new(){Width=28,Height=24,CornerRadius=new(5)};
    readonly Dictionary<string,TextBox> fields=[];
    readonly Button remove,save,apply;
    MaterialSpec[] library;
    (MaterialSpec Spec,int Index)[] visible=[];
    int selected=-1;
    bool InCase=>scope.SelectedIndex==1;
    bool CasePreset=>InCase && selected<5;
    bool ConfirmDelete;
    static readonly FilePickerFileType Json=new("JSON"){Patterns=["*.json"],AppleUniformTypeIdentifiers=["public.json"]};

    public static async Task Error(Window owner,Exception e)
    {
        var dialog=new Window {Title=L("failed"),Width=480,SizeToContent=SizeToContent.Height,Background=Bg,
            WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var message=Label(e.Message,14);
        message.TextWrapping=TextWrapping.Wrap;
        dialog.Content=Card(new StackPanel {Spacing=12,Children={message,Btn(L("closeLibrary"),()=>dialog.Close())}});
        await dialog.ShowDialog(owner);
    }

    public LibraryWindow(Plate plate,int selection,bool assign,string path)
    {
        model=plate; target=selection; file=path;
        library=MaterialLibrary.Load(path);
        Title=L("materials"); Width=850; Height=735; MinWidth=800; MinHeight=570;
        WindowStartupLocation=WindowStartupLocation.CenterOwner; Background=Bg; Foreground=Fg;
        var grid=new Grid {Margin=new(18),ColumnDefinitions=new("280,*"),RowDefinitions=new("*,Auto"),ColumnSpacing=16,RowSpacing=12};
        var left=new Grid {RowDefinitions=new("Auto,Auto,*,Auto"),RowSpacing=8};
        Place(left,scope,0,0); Place(left,search,0,1); Place(left,list,0,2);
        var transfer=Row();
        transfer.Children.Add(Btn(L("importLibrary"),()=>Transfer(false)));
        transfer.Children.Add(Btn(L("exportLibrary"),()=>Transfer(true)));
        Place(left,transfer,0,3); Place(grid,left,0,0);
        var panel=new StackPanel {Spacing=7};
        var title=Row();
        title.Children.Add(color); title.Children.Add(Label(L("material"),19,true));
        panel.Children.Add(title);
        foreach(string key in new[]{"materialName","conductivity","density","specificHeat","materialColor","referenceC","materialSource"})
        {
            var box=new TextBox {Background=Field,Foreground=Fg,Name=key};
            if(key=="materialSource") { box.TextWrapping=TextWrapping.Wrap; box.MaxHeight=96; }
            fields[key]=box;
            panel.Children.Add(new StackPanel {Spacing=2,Children={Label(L(key),13),box}});
            box.TextChanged+=(_,_)=>Update();
        }
        panel.Children.Add(capacity);
        var tools=Row();
        tools.Children.Add(Btn(L("newMaterial"),()=>Draft(null)));
        tools.Children.Add(Btn(L("copyMaterial"),()=>Draft(Read())));
        remove=Btn(L("deleteMaterial"),Delete); tools.Children.Add(remove);
        panel.Children.Add(tools);
        Place(grid,Card(new ScrollViewer {Content=panel}),1,0);
        status.TextWrapping=TextWrapping.Wrap;
        Place(grid,status,0,1);
        var commands=Row();
        commands.HorizontalAlignment=HorizontalAlignment.Right;
        commands.Children.Add(Btn(L("closeLibrary"),()=>Close()));
        save=Btn(L("save"),()=>Submit(false));
        apply=Btn(L("useMaterial"),()=>Submit(true)); apply.Name="useMaterial";
        apply.IsVisible=target>=-1;
        var primary=assign && apply.IsVisible?apply:save;
        primary.Background=Accent; primary.Foreground=Ink("#ffffff","#2a0f1c");
        commands.Children.Add(save); commands.Children.Add(apply); Place(grid,commands,1,1);
        Content=grid;
        search.TextChanged+=(_,_)=>Refresh();
        scope.SelectionChanged+=(_,_)=>Refresh();
        list.SelectionChanged+=(_,_)=>{
            if(list.SelectedIndex is int i && i>=0 && i<visible.Length) ShowItem(visible[i].Spec,visible[i].Index);
        };
        Refresh();
    }

    void Refresh(int? index=null)
    {
        var items=InCase?model.Materials.Select(m=>(Spec:model.Spec(m),Index:(int)m)):library.Select((m,i)=>(Spec:m,Index:i));
        visible=items.Where(e=>e.Spec.Name.Contains(search.Text??"",StringComparison.OrdinalIgnoreCase)).ToArray();
        list.SelectedIndex=-1;
        list.ItemsSource=visible.Select(e=>e.Spec.Name).ToArray();
        if(visible.Length==0) { ShowItem(null,-1); status.Text=L("noMaterials"); return; }
        list.SelectedIndex=Math.Max(0,Array.FindIndex(visible,x=>x.Index==index));
        list.ScrollIntoView(list.SelectedIndex);
    }

    void Draft(MaterialSpec? item)
    {
        list.SelectedIndex=-1;
        if(InCase) {scope.SelectedIndex=0;list.SelectedIndex=-1;}
        ShowItem(item==null?null:item with {Name=item.Name+L("copySuffix")},-1);
        fields["materialName"].Focus();
    }

    void ShowItem(MaterialSpec? item,int index)
    {
        selected=index; ConfirmDelete=false;
        remove.IsEnabled=index>=0 && !CasePreset;
        save.IsEnabled=!CasePreset;
        apply.IsEnabled=!InCase || index>=0;
        foreach(var field in fields.Values) field.IsReadOnly=CasePreset;
        status.Text=L(InCase?"caseHint":"libraryHint");
        fields["materialName"].Text=item?.Name??"";
        fields["conductivity"].Text=item?.Conductivity.ToString()??"";
        fields["density"].Text=item?.Density.ToString()??"";
        fields["specificHeat"].Text=item?.SpecificHeat.ToString()??"";
        fields["materialColor"].Text=item?.Color??"#87C8BE";
        fields["referenceC"].Text=item?.ReferenceC.ToString()??"20";
        fields["materialSource"].Text=item?.Source??"";
        Update();
    }

    string Value(string key)=>fields[key].Text?.Trim()??"";
    double Number(string key)=>double.TryParse(Value(key).Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out double n)?n:double.NaN;
    void Update()
    {
        var c=Number("density")*Number("specificHeat");
        capacity.Text=L("volumetric")+" · "+(double.IsFinite(c)?$"{c:G7} J/(m³·K)":"—");
        color.Background=Color.TryParse(Value("materialColor"),out var tint)?new SolidColorBrush(tint):Field;
    }
    MaterialSpec Read()=>new(Value("materialName"),Number("conductivity"),Number("density"),Number("specificHeat"),
        Value("materialColor"),Number("referenceC"),Value("materialSource"));

    void Persist(MaterialSpec[] items,int index)
    {
        MaterialLibrary.Save(file,items);
        library=items; scope.SelectedIndex=0; search.Text=""; Refresh(index);
        status.Text=L("librarySaved");
    }

    void Submit(bool assign)
    {
        try
        {
            var spec=Read();
            try { spec.Validate(); } catch(InvalidDataException) { status.Text=L("materialError"); return; }
            var p=model;
            Material id;
            if(InCase && selected>=0)
            {
                id=(Material)selected;
                if(!CasePreset) p=p with {Extra=EditorViewModel.Replace(p.Extra,selected-5,spec)};
            }
            else
            {
                if(!assign)
                {
                    if(library.Where((m,i)=>i!=selected).Any(m=>string.Equals(m.Name,spec.Name,StringComparison.OrdinalIgnoreCase)))
                    { status.Text=L("duplicateName"); return; }
                    Persist(selected<0?[..library,spec]:EditorViewModel.Replace(library,selected,spec),selected<0?library.Length:selected);
                    return;
                }
                p=p.Include(spec,out id);
            }
            if(assign) p=target<0?p with {Base=id}:p with {Shapes=EditorViewModel.Replace(p.Shapes,target,p.Shapes[target] with {Material=id})};
            Close(p with {Embedded=true});
        }
        catch(Exception e){ status.Text=e.Message; }
    }

    void Delete()
    {
        if(selected<0 || CasePreset) return;
        try
        {
            if(InCase)
            {
                if(model.Used.Contains((Material)selected)) { status.Text=L("materialInUse"); return; }
                Close(model.RemoveMaterial((Material)selected)); return;
            }
            if(!ConfirmDelete) { status.Text=L("confirmLibraryDelete"); ConfirmDelete=true; return; }
            Persist(library.Where((_,i)=>i!=selected).ToArray(),0);
        }
        catch(Exception e) {status.Text=e.Message;}
    }

    async void Transfer(bool export)
    {
        try
        {
            if(export)
            {
                using var output=await StorageProvider.SaveFilePickerAsync(new(){SuggestedFileName="materials.json",FileTypeChoices=[Json]});
                if(output==null) return;
                var json=MaterialLibrary.Export(InCase?model.Materials.Select(model.Spec):library);
                await using var stream=await output.OpenWriteAsync();
                stream.SetLength(0);
                await using var writer=new StreamWriter(stream);
                await writer.WriteAsync(json);
            }
            else
            {
                using var input=(await StorageProvider.OpenFilePickerAsync(new(){FileTypeFilter=[Json]})).FirstOrDefault();
                if(input==null) return;
                using var reader=new StreamReader(await input.OpenReadAsync());
                var incoming=MaterialLibrary.Parse(await reader.ReadToEndAsync());
                Persist(library.Concat(incoming).Distinct().ToArray(),0);
            }
        }
        catch(Exception e) {status.Text=e.Message;}
    }
}
