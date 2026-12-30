using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Media;
using Avalonia.Skia;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using SkiaSharp;
using System.Diagnostics;

class GL:OpenGlControlBase {
 protected override void OnOpenGlRender(GlInterface gl,int fb) {
  Console.WriteLine("OpenGL callback "+gl.Version);
 }
}
class Surface:Control,ICustomDrawOperation {
 readonly SKPoint[] points=new SKPoint[30000];
 readonly SKColor[] colors=Enumerable.Repeat(SKColors.Teal,30000).ToArray();
 readonly Stopwatch elapsed=new();
 int frames;
 public override void Render(DrawingContext c)=>c.Custom(this);
 public bool HitTest(Point p)=>false;
 public bool Equals(ICustomDrawOperation? other)=>false;
 public void Dispose(){}
 public void Render(ImmediateDrawingContext c){
  using var lease=c.TryGetFeature<ISkiaSharpApiLeaseFeature>()!.Lease();
  var canvas=lease.SkCanvas;
  using var paint=new SKPaint();
  var clock=Stopwatch.StartNew();
  for(int j=0;j<100;j++){
   for(int i=0;i<5000;i++){
    int x=i%1000,y=i/1000+j*5;
    points[i*6]=points[i*6+3]=new(x,y);
    points[i*6+1]=new(x+1,y);
    points[i*6+2]=points[i*6+4]=new(x+1,y+1);
    points[i*6+5]=new(x,y+1);
   }
   using var v=SKVertices.CreateCopy(SKVertexMode.Triangles,points,null,colors);
   canvas.DrawVertices(v,SKBlendMode.SrcOver,paint);
  }
  canvas.Flush();
  Console.WriteLine($"Skia submit {clock.Elapsed.TotalMilliseconds:F2} ms GPU={canvas.Surface?.Context!=null}");
  if(frames++==0)elapsed.Start();
  if(frames==5)Console.WriteLine($"Interval {elapsed.Elapsed.TotalMilliseconds/4:F2} ms");
 }
}
class Probe:Application {
 [STAThread] static void Main(string[] args)=>AppBuilder.Configure<Probe>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
 public override void OnFrameworkInitializationCompleted(){
  var surface=new Surface();
  var w=new Window{Width=1000,Height=500,Content=new GL()};
  if(ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)desktop.MainWindow=w;
  w.Opened+=async (_,_)=>{
   await Task.Delay(750);w.Content=surface;
   for(int j=0;j<40;j++){surface.InvalidateVisual();await Task.Delay(20);}
   var pixels=new int[500000];
   var sw=Stopwatch.StartNew();
   for(int f=0;f<50;f++) for(int i=0;i<500000;i++){
    int x=i%1000,y=i/1000;
    int u=(int)(x*.93-y*.1)+f,v=(int)(x*.04+y*.9);
    if((uint)u<1000&&(uint)v<500)pixels[v*1000+u]=i;
   }
   Console.WriteLine($"Projected cell centres {sw.Elapsed.TotalMilliseconds/50:F2} ms {pixels.Max()}");
   w.Close();
  };
  base.OnFrameworkInitializationCompleted();
 }
}
