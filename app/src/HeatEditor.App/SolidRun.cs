namespace HeatEditor.App;

// Transient runs of an imported solid: the chart, its cursor and the video.
sealed partial class SolidWindow
{
    readonly TimeChart chart=new();
    readonly TextBlock time=Label("",29,true);
    readonly StackPanel values=new(){Spacing=2,VerticalAlignment=Avalonia.Layout.VerticalAlignment.Center};
    readonly Border footer;
    // Solids can have a million cells, so they get more room than drawings.
    readonly FieldHistory history=new(256);
    readonly List<(double Time,double Value)> highest=[],lowest=[];
    List<(double Time,double Value)>[] traces=[];
    Session? session;
    RunStats? cost;
    Frame? live;
    bool steady,presenting;
    CancellationTokenSource? filming;
    (double Lo,double Hi)? seen;

    double End=>live?.Time??0;
    internal double Last=>End;
    internal List<(double Time,double Value)>[] Traces=>traces;
    bool Running=>session is {Paused:false};
    bool CanRewind=>!steady&&End>0&&filming==null&&(active==null||session!=null);
    bool Rewound=>frame!=null&&live!=null&&frame.Time<live.Time;

    static Border BuildFooter(TimeChart chart,TextBlock time,StackPanel values)
    {
        var grid=new Grid {ColumnDefinitions=new("158,*,132"),ColumnSpacing=10,Height=104};
        Place(grid,time,0);Place(grid,chart,1);Place(grid,new ScrollViewer {Content=values},2);
        var card=Card(grid,10,14);card.IsVisible=false;
        return card;
    }
    void ConnectChart()
    {
        chart.Seek=t=>Show(t,true);
        chart.Neighbour=next=>history.Neighbour(frame?.Time??0,next)??End;
    }
    void ClearRun()
    {
        live=null;steady=false;seen=null;
        history.Clear();highest.Clear();lowest.Clear();
        traces=model.Probes.Select(_=>new List<(double,double)>()).ToArray();
        footer.IsVisible=false;
        UpdateRun();
    }
    (double Lo,double Hi) Extremes(Frame f)
    {
        double lo=double.PositiveInfinity,hi=double.NegativeInfinity;
        var cells=Solid.Grid.Cells;
        for(int i=0;i<cells.Length;i++)if(cells[i]>=0)
        {
            double t=f.Temperature[i];
            if(t<lo)lo=t;
            if(t>hi)hi=t;
        }
        return (lo,hi);
    }
    void Record(Frame f)
    {
        var (lo,hi)=Extremes(f);
        seen=seen is {} s?(Math.Min(s.Lo,lo),Math.Max(s.Hi,hi)):(lo,hi);
        history.Add(f);
        highest.Add((f.Time,hi));lowest.Add((f.Time,lo));
        for(int i=0;i<traces.Length;i++)
            if(model.Solid(model.Probes[i]))traces[i].Add((f.Time,f.Temperature[model.Index(model.Probes[i])]));
    }
    // A new probe reads the fields that were kept.
    void TraceProbes()
    {
        traces=model.Probes.Select(q=>{
            var trace=new List<(double,double)>();
            if(!model.Solid(q)||steady||history.At(0,true) is not {} first)return trace;
            int cell=model.Index(q);
            trace.Add((0,first.Temperature[cell]));history.Sample(cell,trace);
            return trace;
        }).ToArray();
    }
    void Poll()
    {
        if(session?.Latest is not {} next || next==live)return;
        if(next.Error!=null)throw new InvalidDataException(next.Error);
        bool follow=!Rewound;
        if(!steady)
        {
            while(session.Early.TryPeek(out var sample)&&sample.Time<next.Time&&session.Early.TryDequeue(out sample))Record(sample);
            Record(next);
        }
        live=next;
        if(follow)Display(next);else DrawChart();
    }
    internal void Run(bool direct)=>Work(async token=>{
        Apply();Configure();
        ClearRun();
        frame=null;steady=direct;
        session=new Session(model,Playback.Max,direct);
        using var cancel=token.Register(session.Cancel);
        try
        {
            session.Start();UpdateRun();
            while(live?.Finished!=true)
            {
                await Task.Delay(33,token);
                Poll();
            }
        }
        finally {cost=session.Stats;session=null;}
    });
    // The main button simulates, pauses, resumes and starts again.
    void Toggle()
    {
        if(filming!=null)return;
        if(session==null){Run(false);return;}
        session.Paused=!session.Paused;
        if(!session.Paused&&Rewound)Display(live!);
        UpdateRun();
    }
    void UpdateRun()
    {
        if(primary==null)return;
        string title=L(session!=null?Running?"pause":"resume":live!=null&&!steady?"restart":"run");
        primary.Content=(Running?"Ⅱ   ":"▶   ")+title;Named(primary,title);
        primary.IsEnabled=filming==null&&(active==null||session!=null&&!steady);
        stop.IsEnabled=active!=null||filming!=null;
        cuts.IsEnabled=filming==null;
        form.IsEnabled=actions.IsEnabled=active==null&&filming==null;
        camera.IsEnabled=video.IsEnabled=exports.IsEnabled=filming==null;
        DrawChart();
    }
    internal void Show(double seconds,bool exact)
    {
        if(steady||live==null)return;
        if(session!=null&&Running){session.Paused=true;UpdateRun();}
        Display(seconds<End?history.At(seconds,exact)??live:live);
    }
    void DrawChart()
    {
        footer.IsVisible=!steady&&End>0;
        if(!footer.IsVisible)return;
        double now=frame?.Time??0;
        EditorWindow.ShowTime(time,now,End);time.FontSize=22;
        Curve[] curves;
        if(model.Probes.Length==0)
        {
            var (lo,hi)=frame==null?(0,0):Extremes(frame);
            curves=[new(highest,EditorViewModel.Colors[0],L("max3"),hi),new(lowest,EditorViewModel.Colors[1],L("min3"),lo)];
        }
        else curves=model.Probes.Select((q,i)=>new Curve(traces[i],model.ProbeColors[i],model.ProbeTitle(i),
            frame!=null&&model.Solid(q)?frame.Temperature[model.Index(q)]:null)).ToArray();
        while(values.Children.Count>curves.Length)values.Children.RemoveAt(values.Children.Count-1);
        while(values.Children.Count<curves.Length)values.Children.Add(Label("",12,true));
        for(int i=0;i<curves.Length;i++)EditorWindow.Reading((TextBlock)values.Children[i],curves[i]);
        chart.Draw(curves,now,End,View.Range,CanRewind,filming!=null?CursorStyle.Film:presenting?CursorStyle.Line:
            CanRewind&&!Running?CursorStyle.Handle:CursorStyle.None);
    }

    // The solid, its color scale and the chart, as they are on screen.
    internal SkiaSharp.SKBitmap Picture(double scale=2,bool alone=false)
    {
        var root=(Control)Content!;
        presenting=true;
        try
        {
            if(filming==null){View.Detail=scale;DrawChart();}
            root.UpdateLayout();
            Control last=alone?View:footer.IsVisible?footer:(Control)legend.Parent!;
            var a=View.TranslatePoint(default,root)!.Value;
            var b=last.TranslatePoint(new(0,last.Bounds.Height),root)!.Value;
            return Snapshots.Render(root,new(a.X-8,a.Y-8,View.Bounds.Width+16,b.Y-a.Y+16),scale);
        }
        finally
        {
            presenting=false;
            if(filming==null){View.Detail=1;DrawChart();}
        }
    }
    internal ExportSource Source(bool picture)=>new(model,End,steady,session?.Stats??cost,Picture:picture?Picture(2,true):null);
    async void OpenExport(Func<Window,ExportSource,ExportWindow> dialog,bool picture)
    {
        if(filming!=null)return;
        if(live==null||!steady&&End<=0){status.Text=L("runFirst");return;}
        try
        {
            if(Running){session!.Paused=true;UpdateRun();}
            var source=Source(picture);
            using(source.Picture)await dialog(this,source).ShowDialog(this);
        }
        catch(Exception e){status.Text=e.Message;}
    }
    async void Screenshot()
    {
        if(model==null||filming!=null)return;
        try
        {
            using var image=Picture();
            if(await Snapshots.Save(this,image,"HeatSim-solid"))status.Text=L("saved3");
        }
        catch(Exception e){status.Text=e.Message;}
    }
    async void ExportVideo(int seconds)
    {
        if(!CanRewind){status.Text=L("videoFirst");return;}
        try
        {
            if(Running){session!.Paused=true;UpdateRun();}
            if(await Film.Save(this,"HeatSim-solid",path=>RecordVideo(path,seconds)))status.Text=L("saved3");
            else if(status.Text!="")status.Text=L("cancelled3");
        }
        catch(Exception e){status.Text=e.Message;}
    }
    internal async Task<bool> RecordVideo(string path,int seconds)
    {
        using var stopping=filming=new CancellationTokenSource();
        double shown=frame!.Time,scale=Math.Clamp(1920/(View.Bounds.Width+16),1,2);
        bool resizable=CanResize;
        try
        {
            CanResize=false;View.Detail=scale;UpdateRun();
            return await Film.Write(path,seconds,End,t=>Show(t,false),()=>Picture(scale),text=>status.Text=text,stopping.Token);
        }
        finally
        {
            filming=null;
            CanResize=resizable;View.Detail=1;
            Show(shown,true);UpdateRun();
        }
    }
}
