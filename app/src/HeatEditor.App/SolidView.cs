using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace HeatEditor.App;

// Orthographic cell faces. A cached depth/pick pass is independent of
// the scalar field. A new frame only recolors the visible pixels.
sealed class SolidView : Control
{
    readonly record struct Face(int Cell,int Direction,int Zone);
    Face[] faces=[];
    int[] hits=[],pixels=[],colors=[];
    float[] depth=[];
    WriteableBitmap? image;
    Plate? model;
    Frame? frame;
    int width,height;
    bool dirty=true,flat;
    double yaw=.68,pitch=.52,zoom=1;
    Avalonia.Vector pan;
    Point? drag;
    Point down;
    bool translate;
    int revision;
    public Action<int,int>? Pick;
    public int Highlight=-1;
    public bool Thermal;
    public double Peak {get;private set;}
    public (double Lo,double Hi) Range=(0,100);
    double detail=1;
    /// Pixels drawn per screen unit. Pictures use more than the screen.
    public double Detail {get=>detail;set{if(detail!=value){detail=value;Refresh();}}}
    // Position of the cell axes on the last raster, to place the probes.
    Vector3 origin;
    readonly Vector3[] axes=new Vector3[3];
    public HashSet<int> Hidden=new();

    public async Task Rebuild(Plate p,int axis=-1,int slice=0,bool section=false)
    {
        int request=++revision;
        var hidden=Hidden.ToHashSet();
        var g=p.Imported!.Grid;
        var next=await Task.Run(()=>{
            var result=new List<Face>(g.Faces.Length);
            int[] step=[1,p.Nx,p.Plane],size=[p.Nx,p.Ny,p.Nz];
            bool Visible(int i)
            {
                if(g.Cells[i]<0 || hidden.Contains(g.Cells[i]))return false;
                if(axis<0)return true;
                int j=i/step[axis]%size[axis];
                return section?j==slice:j<=slice;
            }
            foreach(var face in g.Faces)
            {
                int i=(int)face[0];
                if(Visible(i))result.Add(new(i,(int)face[1],(int)face[2]));
            }
            if(axis>=0 || hidden.Count>0)
                for(int i=0;i<g.Cells.Length;i++)
                {
                    if(!Visible(i))continue;
                    for(int d=0;d<6;d++)
                    {
                        int j=i+(d%2==0?-1:1)*step[d/2];
                        if(g.Cells[j]>=0&&!Visible(j))result.Add(new(i,d,-1));
                    }
                }
            return result.ToArray();
        });
        if(request!=revision)return;
        faces=next;flat=section;model=p;
        if(section)Camera(axis);else Refresh();
    }
    /// `seen` holds the extremes of the whole run, so its colors do not change.
    public void FieldData(Plate p,Frame? f,(double Lo,double Hi)? seen=null)
    {
        model=p;frame=f;
        double lo=p.Initial,hi=lo;
        foreach(var e in p.Imported!.File.Boundaries)if(e.Type!=Kind.Insulated){lo=Math.Min(lo,e.Value);hi=Math.Max(hi,e.Value);}
        foreach(var point in p.Points){lo=Math.Min(lo,point.Temperature);hi=Math.Max(hi,point.Temperature);}
        Peak=double.NegativeInfinity;
        if(f!=null)for(int i=0;i<f.Temperature.Length;i++)if(p.Imported.Grid.Cells[i]>=0)
        {
            Peak=Math.Max(Peak,f.Temperature[i]);
            lo=Math.Min(lo,f.Temperature[i]);hi=Math.Max(hi,f.Temperature[i]);
        }
        if(f!=null && seen is {} run){lo=Math.Min(lo,run.Lo);hi=Math.Max(hi,run.Hi);}
        Range=(lo,Math.Max(lo+1,hi));
        InvalidateVisual();
    }
    public void Camera(int axis)
    {
        if(axis==-1){yaw=.68;pitch=.52;}
        if(axis>=0){yaw=axis==0?Math.PI/2:0;pitch=axis==2?Math.PI/2:0;}
        zoom=1;pan=default;Refresh();
    }
    void Refresh(){dirty=true;InvalidateVisual();}
    public void Orbit(double dx,double dy)
    {
        if(flat)return;
        yaw+=dx;pitch+=dy;Refresh();
    }
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        down=e.GetPosition(this);drag=down;translate=flat || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed;
        e.Pointer.Capture(this);
    }
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if(drag is not Point old)return;
        var pos=e.GetPosition(this);var d=pos-old;drag=pos;
        if(translate){pan+=d;Refresh();}else Orbit(d.X*.012,d.Y*.012);
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        var pos=e.GetPosition(this);
        e.Pointer.Capture(null);drag=null;
        if(double.Hypot(pos.X-down.X,pos.Y-down.Y)>4 || dirty || Bounds.Width<=0 || Bounds.Height<=0)return;
        int x=(int)(pos.X*width/Bounds.Width),y=(int)(pos.Y*height/Bounds.Height);
        if((uint)x<width&&(uint)y<height&&hits[x+y*width] is int k && k>=0)
            Pick?.Invoke(faces[k].Cell,faces[k].Zone);
    }
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        zoom=Math.Clamp(zoom*Math.Pow(1.13,e.Delta.Y),.15,32);Refresh();e.Handled=true;
    }
    internal int Draws {get;private set;}
    void Raster(Plate p)
    {
        Array.Fill(depth,float.NegativeInfinity);Array.Fill(hits,-1);
        var (s,c)=MathF.SinCos((float)yaw);var (t,r)=MathF.SinCos((float)pitch);
        float scale=(float)(zoom*.9*Math.Min(width,height)/Math.Sqrt((double)p.Nx*p.Nx+(double)p.Ny*p.Ny+(double)p.Nz*p.Nz));
        axes[0]=new(c,s*t,s*r);axes[1]=new(s,-c*t,-c*r);axes[2]=new(0,-r,t);
        origin=new((float)(width*(.5+pan.X/Bounds.Width)),(float)(height*(.5+pan.Y/Bounds.Height)),0);
        origin-=(axes[0]*p.Nx+axes[1]*p.Ny+axes[2]*p.Nz)*(scale/2);
        for(int i=0;i<3;i++)axes[i]*=scale;
        for(int k=0;k<faces.Length;k++)
        {
            var f=faces[k];int i=f.Cell,a=f.Direction/2;
            if(axes[a].Z*(f.Direction%2==0?-1:1)<=1e-5f)continue;
            var u=axes[(a+1)%3];var v=axes[(a+2)%3];
            var q=origin+axes[0]*(i%p.Nx+.5f)+axes[1]*(i/p.Nx%p.Ny+.5f)+axes[2]*(i/p.Plane+.5f)+axes[a]*(f.Direction%2-.5f);
            float det=u.X*v.Y-u.Y*v.X;
            if(Math.Abs(det)<1e-9)continue;
            float w=(Math.Abs(u.X)+Math.Abs(v.X))/2,h=(Math.Abs(u.Y)+Math.Abs(v.Y))/2;
            int left=Math.Max(0,(int)(q.X-w)),right=Math.Min(width-1,(int)(q.X+w));
            int top=Math.Max(0,(int)(q.Y-h)),bottom=Math.Min(height-1,(int)(q.Y+h));
            for(int y=top;y<=bottom;y++)for(int x=left;x<=right;x++)
            {
                float dx=x+.5f-q.X,dy=y+.5f-q.Y;
                float b=(dx*v.Y-dy*v.X)/det,d=(dy*u.X-dx*u.Y)/det;
                if(Math.Abs(b)>.5001f||Math.Abs(d)>.5001f)continue;
                int index=x+y*width;
                float z=q.Z+b*u.Z+d*v.Z;
                if(z<=depth[index])continue;
                depth[index]=z;hits[index]=k;
            }
        }
        dirty=false;
    }
    public override void Render(DrawingContext context)
    {
        context.DrawRectangle(Ui.Field,null,new Rect(Bounds.Size),12,12);
        if(model is not {} p || Bounds.Width<1 || Bounds.Height<1)return;
        double fit=Math.Min(Detail,Math.Min(1600/Bounds.Width,1200/Bounds.Height));
        int w=Math.Max(1,(int)(Bounds.Width*fit)),h=Math.Max(1,(int)(Bounds.Height*fit));
        if(w!=width||h!=height)
        {
            width=w;height=h;
            image?.Dispose();
            image=new WriteableBitmap(new(w,h),new(96,96),PixelFormat.Bgra8888,AlphaFormat.Premul);
            hits=new int[w*h];depth=new float[w*h];pixels=new int[w*h];dirty=true;
        }
        if(dirty)Raster(p);
        Draws++;
        if(colors.Length!=faces.Length)colors=new int[faces.Length];
        var solid=p.Imported!;
        var palette=solid.File.Bodies.Select(m=>SkiaSharp.SKColor.Parse(p.Spec(m).Color)).ToArray();
        for(int j=0;j<faces.Length;j++)
        {
            var f=faces[j];
            var color=Thermal && frame!=null?Inferno.Get(frame.Temperature[f.Cell],Range.Lo,Range.Hi):palette[solid.Grid.Cells[f.Cell]];
            float light=flat||Thermal?1:(f.Direction/2) switch {0=>.76f,1=>.88f,_=>1f};
            int rgb=(int)(color.Red*light)<<16|(int)(color.Green*light)<<8|(int)(color.Blue*light);
            colors[j]=unchecked((int)0xff000000)|(Highlight>=0&&f.Zone==Highlight&&!Thermal?0xd5357a:rgb);
        }
        for(int i=0;i<hits.Length;i++)pixels[i]=hits[i]<0?0:colors[hits[i]];
        using(var target=image!.Lock())
            for(int y=0;y<h;y++)Marshal.Copy(pixels,y*w,target.Address+y*target.RowBytes,w);
        context.DrawImage(image,new Rect(Bounds.Size));
        for(int i=0;i<p.Probes.Length;i++)DrawProbe(context,p,i);
    }
    // A probe behind the visible faces is drawn faint.
    void DrawProbe(DrawingContext context,Plate p,int i)
    {
        var q=p.Probes[i];
        var at=origin+axes[0]*(float)(q.X/p.Dx)+axes[1]*(float)(q.Y/p.Dy)+axes[2]*(float)(q.Z/p.Dz);
        int x=(int)at.X,y=(int)at.Y;
        if((uint)x>=width||(uint)y>=height)return;
        var center=new Point(at.X*Bounds.Width/width,at.Y*Bounds.Height/height);
        using var fade=context.PushOpacity(depth[x+y*width]>at.Z+axes.Max(a=>a.Length())?.6:1);
        context.DrawEllipse(PanelColor,new Pen(new SolidColorBrush(Color.Parse(p.ProbeColors[i])),2.5),center,11,11);
        var text=new FormattedText(p.ProbeLetter(i),System.Globalization.CultureInfo.InvariantCulture,FlowDirection.LeftToRight,
            new Typeface(Avalonia.Controls.Documents.TextElement.GetFontFamily(this)),13,Fg);
        context.DrawText(text,center-new Point(text.Width/2,text.Height/2));
    }
}
