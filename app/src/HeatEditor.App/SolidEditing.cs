using Avalonia.Platform.Storage;

namespace HeatEditor.App;

sealed partial class SolidWindow
{
    ComboBox bodies=null!,zones=null!,materials=null!,law=null!,powerUnit=null!;
    TextBox generation=null!,temperature=null!,film=null!,heat=null!,x=null!,y=null!,z=null!,pointValue=null!;
    TextBox initial=null!,end=null!,step=null!;
    ComboBox method=null!,scheme=null!;
    CheckBox visible=null!;
    TextBlock readings=null!;
    Button vtk=null!;
    Material[] choices=[];
    bool selecting;
    ImportedSolid Solid=>model.Imported!;
    SolidArchive FileData=>Solid.File;
    void BuildEditor()
    {
        Section("body3");
        bodies=Select("bodySelect3",Solid.Audit.Names.Select((s,i)=>$"{i+1} · {s}").ToArray(),0);
        visible=new CheckBox {Content=L("visible3"),IsChecked=true};
        form.Children.Add(visible);
        materials=Select("material",[], -1);
        form.Children.Add(Btn(L("library"),Library));
        generation=Input("generation3",0);
        Section("zone3");
        zones=Select("zoneSelect3",Solid.Grid.Zones.Select((b,i)=>$"{i+1} · {Solid.Audit.Names[b]} ({b+1})").ToArray(),0);
        law=Select("condition3",new[]{"insulated","fixed","convection"}.Select(L).ToArray(),0);
        temperature=Input("temp3",20);film=Input("film3",50);
        powerUnit=Select("load3",["W/m²","W"],0);
        heat=Input("applied",0);
        form.Children.Add(Btn(L("apply"),()=>TryEdit(Apply)));
        Note(L("assign3"));
        form.Children.Add(Btn(L("physics5"),()=>PhysicsWindow.Open(this,model,Changed)));
        Section("sample3");
        x=Input("x3",0);y=Input("y3",0);z=Input("z3",0);
        pointValue=Input("value3",20);
        var points=Row();
        foreach(var (key,index) in new[]{("probe",0),("pin3",1),("watts3",2)})
            points.Children.Add(Btn(L(key),()=>TryEdit(()=>AddPoint(index))));
        form.Children.Add(points);
        readings=Label("",13);readings.TextWrapping=TextWrapping.Wrap;form.Children.Add(readings);
        form.Children.Add(Btn(L("clear3"),()=>Changed(model with {Points=[],Probes=[],Sources=[]})));
        Section("time");
        initial=Input("startTemp",model.Initial);
        end=Input("end3",saved==null?10:model.Options.FinalTime);
        var advanced=new StackPanel {Spacing=7};
        scheme=Select("integration",(model.Physics?.Nonlinear==true?new[]{"explicit","implicit","bdf2","bdf3","semi5"}:new[]{"explicit","implicit","bdf2","bdf3"}).Select(L).ToArray(),(int)model.Options.Scheme,advanced);
        method=Select("linear",[L("automatic"),L("cholesky"),L("cg"),"LU","QR"],(int)model.Options.Method,advanced);
        method.IsEnabled=scheme.SelectedIndex!=0;
        scheme.SelectionChanged+=(_,_)=>method.IsEnabled=scheme.SelectedIndex!=0;
        step=Input("step3",model.Options.Dt,advanced);
        form.Children.Add(new Expander{Header=L("advanced"),Content=advanced});
        void Enable(){film.IsEnabled=law.SelectedIndex==2;temperature.IsEnabled=law.SelectedIndex!=0;heat.IsEnabled=powerUnit.IsEnabled=law.SelectedIndex!=1;}
        law.SelectionChanged+=(_,_)=>Enable();
        bodies.SelectionChanged+=(_,_)=>{
            if(selecting)return;
            int first=Array.IndexOf(Solid.Grid.Zones,bodies.SelectedIndex);
            zones.SelectedIndex=first;
            SelectBody();
        };
        zones.SelectionChanged+=(_,_)=>SelectZone();
        visible.IsCheckedChanged+=(_,_)=>{
            if(selecting)return;
            if(visible.IsChecked==true)View.Hidden.Remove(bodies.SelectedIndex);else View.Hidden.Add(bodies.SelectedIndex);
            Slice(false);
        };
        primary=Btn(L("run"),Toggle);primary.Name="run";
        primary.Background=Accent;primary.Foreground=Ink("#FFFFFF","#240F18");primary.MinWidth=118;
        lead.Children.Add(primary);
        ActionButton("steady",()=>Run(true));
        ActionButton("save",()=>Save(false));
        vtk=ActionButton("vtk3",()=>Save(true));vtk.IsEnabled=false;
        ClearRun();SelectZone();Enable();Readings();
    }
    void SelectBody()
    {
        int b=bodies.SelectedIndex;
        if(b<0)return;
        selecting=true;
        choices=model.Materials.ToArray();
        materials.ItemsSource=choices.Select(m=>model.Spec(m).Name).ToArray();
        materials.SelectedIndex=Array.IndexOf(choices,FileData.Bodies[b]);
        generation.Text=FileData.WattsPerM3[b].ToString();
        visible.IsChecked=!View.Hidden.Contains(b);
        selecting=false;
    }
    void SelectZone()
    {
        int i=zones.SelectedIndex;
        if(i<0){View.Highlight=-1;View.InvalidateVisual();return;}
        selecting=true;bodies.SelectedIndex=Solid.Grid.Zones[i];selecting=false;
        SelectBody();
        var e=FileData.Boundaries[i];
        law.SelectedIndex=(int)e.Type;temperature.Text=e.Value.ToString();film.Text=e.H.ToString();
        heat.Text=e.Heat.ToString();powerUnit.SelectedIndex=e.Total?1:0;
        View.Highlight=i;UpdateView();
    }
    void Picked(int i,int zone)
    {
        if(!accepted || Busy)return;
        bodies.SelectedIndex=Solid.Grid.Cells[i];
        zones.SelectedIndex=zone;
        var q=model.Center(i);
        x.Text=q.X.ToString();y.Text=q.Y.ToString();z.Text=q.Z.ToString();
        status.Text=$"{q.X:G5}, {q.Y:G5}, {q.Z:G5} mm · {frame?.Temperature[i]??model.Initial:G6} °C";
    }
    void TryEdit(Action edit)
    {
        try{edit();}catch(Exception e){status.Text=e.Message;}
    }
    void Changed(Plate p)
    {
        if((model.Physics?.Nonlinear==true)!=(p.Physics?.Nonlinear==true)){
            int chosen=scheme.SelectedIndex;
            scheme.ItemsSource=(p.Physics?.Nonlinear==true?new[]{"explicit","implicit","bdf2","bdf3","semi5"}:new[]{"explicit","implicit","bdf2","bdf3"}).Select(L).ToArray();
            scheme.SelectedIndex=chosen==4&&p.Physics?.Nonlinear!=true?2:chosen;
        }
        model=p;frame=null;vtk.IsEnabled=View.Thermal=false;
        ClearRun();UpdateView();Readings();status.Text=L("changed3");
    }
    void Apply()
    {
        int i=zones.SelectedIndex,b=bodies.SelectedIndex;
        var file=FileData with {
            Bodies=EditorViewModel.Replace(FileData.Bodies,b,choices[materials.SelectedIndex]),
            WattsPerM3=EditorViewModel.Replace(FileData.WattsPerM3,b,Value(generation))
        };
        if(i>=0)
        {
            var type=(Kind)law.SelectedIndex;
            var edge=new Edge(type,type==Kind.Insulated?20:Value(temperature,-200,2000),type==Kind.Convection?Value(film,.00001,1e8):50,
                type==Kind.Temperature?0:Value(heat),powerUnit.SelectedIndex==1);
            file=file with {Boundaries=EditorViewModel.Replace(file.Boundaries,i,edge)};
        }
        if(file.Bodies[b]!=FileData.Bodies[b] || file.WattsPerM3[b]!=FileData.WattsPerM3[b] ||
            i>=0 && file.Boundaries[i]!=FileData.Boundaries[i])
            Changed(model with {Imported=Solid with {File=file}});
    }
    async void Library()
    {
        try
        {
            var dialog=new LibraryWindow(model,-1,true,MaterialLibrary.PathName){FontFamily=FontFamily,RequestedThemeVariant=ActualThemeVariant};
            if(await dialog.ShowDialog<Plate?>(this) is {} p)
            {
                var file=p.Imported!.File;
                Changed(p with {Base=Material.Steel,Imported=p.Imported with {File=file with {Bodies=EditorViewModel.Replace(file.Bodies,bodies.SelectedIndex,p.Base)}}});
                SelectBody();
            }
        }
        catch(Exception e){status.Text=e.Message;}
    }
    void AddPoint(int mode)
    {
        var q=new Position(Value(x,0,model.Width),Value(y,0,model.Height),Value(z,0,model.Depth));
        if(!model.Solid(q))throw new InvalidDataException(L("empty3"));
        if(mode==0)
        {
            if(model.Probes.Length>=12)throw new InvalidDataException(L("probeLimit3"));
            int i=model.Probes.Length;
            var names=model.ProbeNames.Take(i).ToArray();
            string name=Enumerable.Range(0,26).Select(j=>((char)('A'+j)).ToString()).First(n=>!names.Contains(n,StringComparer.OrdinalIgnoreCase));
            var colors=model.ProbeColors.Take(i).ToArray();
            string color=EditorViewModel.Colors.First(c=>!colors.Contains(c,StringComparer.OrdinalIgnoreCase));
            model=model with {Probes=[..model.Probes,q],ProbeNames=[..names,name],ProbeColors=[..colors,color]};
            TraceProbes();DrawChart();UpdateView();Readings();return;
        }
        if(mode==1)
        {
            var points=model.Points.Where(pt=>model.Index(pt.Position)!=model.Index(q)).Append(new(q,Value(pointValue,-200,2000))).ToArray();
            Changed(model with {Points=points});
        }
        else Changed(model with {Sources=[..model.Sources,new(Value(pointValue),A:q)]});
    }
    void Readings()
    {
        var probes=model.Probes.Select((q,i)=>$"{model.ProbeTitle(i)} · {q.X:G4}, {q.Y:G4}, {q.Z:G4} mm · {frame?.Temperature[model.Index(q)]??model.Initial:G6} °C");
        readings.Text=string.Join("\n",probes.Concat(model.Points.Select(pt=>$"{pt.Position.X:G4}, {pt.Position.Y:G4}, {pt.Position.Z:G4} mm · {pt.Temperature:G6} °C"))
            .Concat(model.Sources.Select(l=>$"{l.A?.X:G4}, {l.A?.Y:G4}, {l.A?.Z:G4} mm · {l.Power:G6} W")));
    }
    void Configure()
    {
        var options=model.Options with {FinalTime=Value(end,0,1e10),Dt=Value(step,0,1e8),Scheme=(Integrator)scheme.SelectedIndex,
            Method=(LinearMethod)method.SelectedIndex,SteadyTolerance=Value(end)==0?.002:0};
        options.Validate(model);
        model=model with {Initial=Value(initial,-200,2000),Options=options};
    }
    void Display(Frame f)
    {
        frame=f;View.Thermal=vtk.IsEnabled=true;
        UpdateView();Readings();
        DrawChart();
        if(filming==null)status.Text=(f.OutsideRange?L("rangeWarning")+" · ":"")+(model.Physics?.Nonlinear==true?$"{L("nonlinear5")} · {f.Iterations} {L("iterations5")} · ":"")+(Rewound?L("rewound"):(steady?L("steady")+" · ":"")+$"{View.Peak:G6} °C · ΔQ {f.Balance.Values.Sum()-2*f.Balance.GetValueOrDefault("Stored"):G4} W");
    }
    void Save(bool export)=>Work(async token=>{
        var ext=export?"vtu":"json";
        using var file=await StorageProvider.SaveFilePickerAsync(new(){Title=L(export?"vtk3":"save"),DefaultExtension=ext,SuggestedFileName="solid."+ext});
        if(file==null)return;
        if(export)
        {
            var path=file.TryGetLocalPath()??throw new InvalidDataException(L("path3"));
            await Task.Run(()=>Export.Vtu(path,model,frame!),token);
        }
        else
        {
            Apply();Configure();
            var json=await Task.Run(()=>CaseFile.Write(model),token);
            await using var stream=await file.OpenWriteAsync();
            stream.SetLength(0);
            await using var writer=new StreamWriter(stream);
            await writer.WriteAsync(json);
        }
        status.Text=L("saved3");
    });
}
