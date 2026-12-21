using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using LibrarySearch.Serialization;

namespace LibrarySearch {
 // Preview geometry DTOs mirroring converter --preview-geometry JSON:
 // millimeters, Y up. Points are [x,y], faces [i,j,k,materialIndex].
 public sealed class PreviewData {
  public int Version;public string Code,Unit,YAxis;
  // Original converter JSON, forwarded verbatim to the WebView2 page.
  public string RawJson;
  public PreviewSymbol Symbol;public PreviewFootprint Footprint;public PreviewModel Model3d;
 }
 public sealed class PreviewSymbol {public string Name;public PreviewSymbolUnit[] Units;}
 public sealed class PreviewSymbolUnit {
  public string Prefix;
  public PreviewPin[] Pins;public PreviewRect[] Rectangles;public PreviewCircle[] Circles;
  public PreviewEllipse[] Ellipses;public PreviewPolyline[] Polylines;public PreviewPolyline[] Arcs;
  public PreviewText[] Texts;
 }
 public sealed class PreviewPin {
  public string Number,Name;public double X,Y,EndX,EndY,Rotation,Length;
  public bool Visible,NameVisible,NumberVisible,Inverted,Clock;
 }
 public sealed class PreviewRect {public double X,Y,Width,Height,StrokeWidth;public int Layer;public bool Fill;}
 public sealed class PreviewCircle {public double X,Y,Radius,Width,StrokeWidth;public int Layer;public bool Fill;}
 public sealed class PreviewEllipse {public double X,Y,RadiusX,RadiusY,StrokeWidth;public bool Fill;}
 public sealed class PreviewPolyline {public double[][] Points;public double Width,StrokeWidth;public int Layer;public bool Fill;}
 public sealed class PreviewText {
  public double X,Y,Rotation,FontSize;public string Text,Anchor,Kind;public int Layer;public bool Hidden,Visible;
 }
 public sealed class PreviewFootprint {
  public string Name;public PreviewPad[] Pads;public PreviewPolyline[] Tracks;public PreviewCircle[] Circles;
  public PreviewPolyline[] Arcs;public PreviewRect[] Rectangles;public PreviewText[] Texts;
  public PreviewHole[] Holes;public PreviewPolyline[] Regions;
 }
 public sealed class PreviewPad {
  public string Number,Shape;public double X,Y,Width,Height,Rotation,HoleDiameter,HoleLength,SlotAngle;
  public int Layer;public bool Plated;public double[][] Points;
 }
 public sealed class PreviewHole {public double X,Y,Diameter;}
 public sealed class PreviewModel {
  public string Name;public double[][] Vertices;public int[][] Faces;public double[][] Materials;
  public double[] Size;public int SourceFaceCount;public bool Truncated;
 }

 // Runs the converter in --preview-geometry mode on a background thread.
 // Best-effort only: failures surface as preview text, never block placement.
 internal static class PreviewLoader {
  public static PreviewData Load(string converter,string cacheDirectory,string code,CancellationToken cancellation){
   if(code==null||!Regex.IsMatch(code,"^C[0-9]+$"))throw new IOException("C 编号无效，无法预览。");
   if(string.IsNullOrWhiteSpace(converter)||!File.Exists(converter))throw new IOException("预览程序缺失，请安装完整新版插件。");
   string run=Path.Combine(Path.GetTempPath(),"LibrarySearchPreview",Guid.NewGuid().ToString("N"));
   Directory.CreateDirectory(run);
   try{
    string output=Path.Combine(run,"preview.json");
    string cache=string.IsNullOrWhiteSpace(cacheDirectory)?run:cacheDirectory;
    Directory.CreateDirectory(cache);
    var info=new ProcessStartInfo(converter,"--preview-geometry "+code+" --cache-dir \""+cache+"\" --output \""+output+"\""){WorkingDirectory=run,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
    using(var process=Process.Start(info)){
     if(process==null)throw new IOException("无法启动预览程序。");
     var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();
     var timer=Stopwatch.StartNew();
     try{
      while(!process.WaitForExit(100)){cancellation.ThrowIfCancellationRequested();if(timer.ElapsedMilliseconds>90000)throw new TimeoutException("预览获取超时，请检查网络后重试。");}
      cancellation.ThrowIfCancellationRequested();
      string log=stderr.GetAwaiter().GetResult()+stdout.GetAwaiter().GetResult();
      if(process.ExitCode!=0){UserLog.Write("Preview "+code+" exit="+process.ExitCode+Environment.NewLine+log);throw new IOException(ConverterFailure.PreviewMessage(log));}
     }finally{try{if(!process.HasExited){process.Kill();process.WaitForExit(2000);}}catch{}}
    }
    if(!File.Exists(output)||new FileInfo(output).Length>32*1024*1024)throw new IOException("预览数据无效。");
    string json=File.ReadAllText(output,Encoding.UTF8);
    var data=new JavaScriptSerializer{MaxJsonLength=32*1024*1024}.Deserialize<PreviewData>(json);
    if(data==null||data.Version!=1||!code.Equals(data.Code,StringComparison.OrdinalIgnoreCase))throw new IOException("预览数据与所选元件不一致。");
    data.RawJson=json;
    return data;
   }finally{try{if(Directory.Exists(run))Directory.Delete(run,true);}catch{}}
  }
 }

 // Preview host: WebView2 page by default, GDI rendering as fallback.
 // A WebView2 failure (no Runtime, no assemblies, timeout) swaps in the
 // GDI pane with a one-line notice and replays the last state; the
 // panel itself never crashes over preview.
 internal sealed class PreviewPane : UserControl {
  readonly Label notice=new Label();
  readonly GdiPreviewPane gdi=new GdiPreviewPane();
  WebPreviewPane web;
  bool useWeb=true;
  PreviewData lastData;string lastStatus="选择元件后显示预览";bool lastIsData;
  SymbolAppearance appearance;
  public PreviewPane(){
   BackColor=PanelTheme.Background;ForeColor=PanelTheme.Ink;AccessibleName="元件预览";
   notice.Dock=DockStyle.Top;notice.Height=20;notice.Visible=false;
   notice.TextAlign=ContentAlignment.MiddleLeft;notice.ForeColor=PanelTheme.Warning;
   notice.BackColor=PanelTheme.Background;notice.AutoEllipsis=true;
   gdi.Dock=DockStyle.Fill;gdi.Visible=false;
   gdi.SplitWidthChanged+=delegate(float percent){RaiseSplitWidthChanged(percent);};
   Controls.Add(gdi);Controls.Add(notice);
   try{
    web=new WebPreviewPane();web.Dock=DockStyle.Fill;
    web.Failed+=OnWebFailed;
    web.SplitWidthChanged+=delegate(float percent){RaiseSplitWidthChanged(percent);};
    Controls.Add(web);web.BringToFront();notice.BringToFront();
   }catch(Exception error){
    UserLog.Write("WebView2 preview create",error);
    OnWebFailed("网页预览初始化失败");
   }
  }
  void OnWebFailed(string reason){
   if(!useWeb)return;
   useWeb=false;
   notice.Text="网页预览不可用（"+reason+"），已切换到内置预览。";
   notice.Visible=true;
   if(web!=null){web.Visible=false;var failed=web;web=null;
    if(IsHandleCreated)BeginInvoke(new Action(delegate{Controls.Remove(failed);failed.Dispose();}));}
   gdi.Visible=true;gdi.BringToFront();notice.BringToFront();gdi.SetAppearance(appearance);
   if(lastIsData&&lastData!=null)gdi.SetData(lastData);
   else gdi.Clear(lastStatus);
  }
  public void SetLoading(string code){
   lastIsData=false;lastStatus="正在加载 "+code+" 预览…";
   if(useWeb&&web!=null)web.SetLoading(code);else gdi.SetLoading(code);
  }
  public void SetError(string message){
   lastIsData=false;lastStatus=message;
   if(useWeb&&web!=null)web.SetError(message);else gdi.SetError(message);
  }
  public void Clear(string message){
   lastIsData=false;lastStatus=message;
   if(useWeb&&web!=null)web.Clear(message);else gdi.Clear(message);
  }
  public void SetData(PreviewData data){
   lastIsData=true;lastData=data;
   if(useWeb&&web!=null)web.SetData(data);else gdi.SetData(data);
  }
  public void SetAppearance(SymbolAppearance value){
   appearance=value;
   if(web!=null)web.SetAppearance(value);
   gdi.SetAppearance(value);
  }
  public void SetTheme(UiTheme theme){
   if(web!=null)web.SetTheme(theme);
  }
  /* 预览两格中间分隔比例（PanelLayout.PreviewSplitWidth）：
     Web 版走 setSplit，GDI 回退版走 DragSplitter 同口径。 */
  float splitWidth=50F;
  public event Action<float> SplitWidthChanged;
  public void SetSplitWidth(float percent){
   splitWidth=Math.Min(PanelLayout.MaxPreviewSplitWidth,Math.Max(PanelLayout.MinPreviewSplitWidth,percent));
   if(web!=null)web.SetSplitWidth(splitWidth);
   gdi.SetSplitWidth(splitWidth);
  }
  internal void RaiseSplitWidthChanged(float percent){
   splitWidth=percent;
   if(SplitWidthChanged!=null)SplitWidthChanged(percent);
  }
 }

 // Symbol / footprint / 3D preview with self-rendered GDI+ drawing
 // (no WebView): 2D fit + wheel zoom + drag pan, 3D software rendering
 // with drag rotation. Layout mirrors the candidate list below it.
 // Workbench layout: schematic preview left, PCB preview right;
 // clicking the PCB pane (or its 3D button) toggles the 3D model in
 // the same cell. Data from lceda.cn via converter preview geometry.
 internal sealed class GdiPreviewPane : UserControl {
  readonly PreviewCanvas symbolCanvas=new PreviewCanvas();
  readonly PreviewCanvas pcbCanvas=new PreviewCanvas();
  readonly PanelButton toggle3d=new PanelButton();
  readonly DragSplitter splitBar=new DragSplitter();
  readonly TableLayoutPanel grid=new TableLayoutPanel();
  float splitWidth=50F;
  bool show3d;
  public event Action<float> SplitWidthChanged;
  public void SetSplitWidth(float percent){
   splitWidth=Math.Min(PanelLayout.MaxPreviewSplitWidth,Math.Max(PanelLayout.MinPreviewSplitWidth,percent));
   ApplySplit();
  }
  void ApplySplit(){
   if(grid.ColumnStyles.Count<3)return;
   /* local.27 预览两格分隔 MouseMove 同步立即布局+上屏。 */
   grid.SuspendLayout();
   try{
    grid.ColumnStyles[0]=new ColumnStyle(SizeType.Percent,splitWidth);
    grid.ColumnStyles[2]=new ColumnStyle(SizeType.Percent,100F-splitWidth);
   }finally{grid.ResumeLayout(true);}
   grid.PerformLayout(); /* local.32 实时布局，WM_PAINT合并绘制 */
  }
  public GdiPreviewPane(){
   BackColor=PanelTheme.Background;ForeColor=PanelTheme.Ink;AccessibleName="元件预览";
   grid.Dock=DockStyle.Fill;grid.ColumnCount=3;grid.RowCount=1;grid.Margin=Padding.Empty;grid.Padding=Padding.Empty;
   grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
   grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,8));
   grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
   symbolCanvas.Dock=DockStyle.Fill;symbolCanvas.Margin=Padding.Empty;symbolCanvas.Tab=0;
   /* 中间分隔恢复（local.13）：与 Web 版同为 8px 凹槽可拖。 */
   splitBar.Vertical=true;splitBar.DefaultPercent=PanelLayout.DefaultPreviewSplitWidth;
   splitBar.KeyboardSign=1F;splitBar.BackColor=PanelTheme.Background;
   splitBar.AccessibleName="调整原理图与 PCB 封装的宽度比例";
   splitBar.CurrentPercent=delegate{return splitWidth;};
   splitBar.PercentFromScreenPoint=delegate(Point screen){
    int pool=Math.Max(0,grid.ClientSize.Width-8);if(pool<=0)return splitWidth;
    int x=grid.PointToClient(screen).X;
    return DragSplitter.ClampPercent((float)x*100F/pool,pool,120,120,PanelLayout.MinPreviewSplitWidth,PanelLayout.MaxPreviewSplitWidth);
   };
   splitBar.ApplyPercent=delegate(float percent){
    int pool=Math.Max(0,grid.ClientSize.Width-8);
    splitWidth=DragSplitter.ClampPercent(percent,pool,120,120,PanelLayout.MinPreviewSplitWidth,PanelLayout.MaxPreviewSplitWidth);
    ApplySplit();
   };
   splitBar.Committed=delegate(float percent){ApplySplit();if(SplitWidthChanged!=null)SplitWidthChanged(splitWidth);};
   splitBar.OverlayRoot=delegate{return grid;}; /* local.44 快照覆盖 */
   var pcbHost=new Panel{Dock=DockStyle.Fill,Margin=Padding.Empty};
   pcbCanvas.Dock=DockStyle.Fill;pcbCanvas.Tab=1;
   toggle3d.Text="3D";toggle3d.Kind=PanelButtonKind.Navigation;toggle3d.Size=new Size(44,26);
   toggle3d.Anchor=AnchorStyles.Top|AnchorStyles.Right;toggle3d.AccessibleName="切换 3D 预览";
   toggle3d.Click+=(s,e)=>Toggle3d();
   pcbCanvas.ClickToggle+=Toggle3d;
   pcbHost.Controls.Add(pcbCanvas);pcbHost.Controls.Add(toggle3d);
   toggle3d.BringToFront();
   pcbHost.Resize+=(s,e)=>{toggle3d.Location=new Point(Math.Max(0,pcbHost.Width-toggle3d.Width-6),6);};
   grid.Controls.Add(symbolCanvas,0,0);grid.Controls.Add(splitBar,1,0);grid.Controls.Add(pcbHost,2,0);
   Controls.Add(grid);
  }
  void Toggle3d(){show3d=!show3d;pcbCanvas.Tab=show3d?2:1;toggle3d.Text=show3d?"2D":"3D";toggle3d.Active=show3d;}
  public void SetAppearance(SymbolAppearance appearance){symbolCanvas.Appearance=appearance;symbolCanvas.Invalidate();}
  public void SetLoading(string code){symbolCanvas.SetStatus("正在加载 "+code+" 原理图预览…");pcbCanvas.SetStatus("正在加载 "+code+" PCB 预览…");}
  public void SetError(string message){symbolCanvas.SetStatus(message);pcbCanvas.SetStatus(message);}
  public void Clear(string message){symbolCanvas.SetStatus(message);pcbCanvas.SetStatus(message);}
  public void SetData(PreviewData data){symbolCanvas.SetData(data);pcbCanvas.SetData(data);}
 }

 internal sealed class PreviewCanvas : Control {
  PreviewData data;string status="选择元件后显示预览";
  int tab;bool fitted;double scale=10,centerX,centerY,panX,panY;
  double yaw=-0.55,pitch=-0.95,zoom3d=1;
  bool dragging;Point dragStart;double dragPanX,dragPanY,dragYaw,dragPitch;
  public event Action ClickToggle;
  public int Tab {get{return tab;}set{tab=value;fitted=false;Invalidate();}}
  public SymbolAppearance Appearance;
  static Color Hex(string value,Color fallback){
   try{return ColorTranslator.FromHtml(value);}catch(Exception){return fallback;}
  }
  // 经典/无外观 = 官方配色；现代/自定义套用户外观（同网页预览）。
  void SymbolPalette(out Color ink,out Color pinInk,out Color body,out Color name,out Color number,out Color background,out float lineFactor,out Color graphicBorder,out Color graphicFill){
   var a=Appearance;
   if(a==null||a.Mode=="Classic"){
    ink=Color.FromArgb(136,0,0);pinInk=ink;body=Color.White;name=Color.Blue;
    number=Color.FromArgb(79,79,79);background=Color.White;lineFactor=1;
    graphicBorder=GraphicBlue;graphicFill=GraphicBlue;return;
   }
   var e=SymbolAppearance.Effective(a);
   ink=Hex(e.BorderColor,Color.FromArgb(51,51,51));
   graphicBorder=Hex(e.GraphicBorderColor,GraphicBlue);
   graphicFill=Hex(e.GraphicFillColor,GraphicBlue);
   /* local.53 引脚线独立色，边框只管主体描边。 */
   pinInk=Hex(e.PinColor,ink);
   body=e.FillBody?Hex(e.BodyFill,Color.White):Color.Transparent;
   name=Hex(e.TextColor,ink);number=Hex(e.PinNumberColor,ink);
   background=Hex(e.Background,Color.White);
   lineFactor=e.LineWidth==0?1:e.LineWidth==2?2.5F:1.7F;
  }
  public PreviewCanvas(){
   SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw|ControlStyles.Selectable,true);
   BackColor=PanelTheme.Input;ForeColor=PanelTheme.Ink;TabStop=false;Cursor=Cursors.SizeAll;AccessibleName="预览画布";
  }
  public void SetStatus(string message){data=null;status=message;fitted=false;Invalidate();}
  public void SetData(PreviewData value){data=value;status=null;fitted=false;yaw=-0.55;pitch=-0.95;zoom3d=1;Invalidate();}
  protected override void OnResize(EventArgs e){base.OnResize(e);fitted=false;}
  protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);if(!Focused)Focus();}
  protected override void OnMouseDown(MouseEventArgs e){
   base.OnMouseDown(e);if(e.Button!=MouseButtons.Left)return;Focus();
   dragging=true;dragStart=e.Location;dragPanX=panX;dragPanY=panY;dragYaw=yaw;dragPitch=pitch;Capture=true;
  }
  protected override void OnMouseMove(MouseEventArgs e){
   base.OnMouseMove(e);if(!dragging)return;
   int dx=e.X-dragStart.X,dy=e.Y-dragStart.Y;
   if(tab==2){yaw=dragYaw+dx*0.01;pitch=Math.Max(-Math.PI/2,Math.Min(Math.PI/2,dragPitch+dy*0.01));}
   else{panX=dragPanX+dx;panY=dragPanY+dy;}
   Invalidate();
  }
  protected override void OnMouseUp(MouseEventArgs e){
   base.OnMouseUp(e);bool wasDragging=dragging;dragging=false;Capture=false;
   if(wasDragging&&(tab==1||tab==2)&&Math.Abs(e.X-dragStart.X)<4&&Math.Abs(e.Y-dragStart.Y)<4&&ClickToggle!=null)ClickToggle();
  }
  protected override void OnMouseDoubleClick(MouseEventArgs e){base.OnMouseDoubleClick(e);fitted=false;yaw=-0.55;pitch=-0.95;zoom3d=1;Invalidate();}
  protected override void OnMouseWheel(MouseEventArgs e){
   base.OnMouseWheel(e);if(data==null)return;
   double factor=e.Delta>0?1.15:1/1.15;
   if(tab==2){zoom3d=Math.Max(0.2,Math.Min(8,zoom3d*factor));}
   else{
    EnsureFit();
    // Keep the world point under the cursor fixed while zooming.
    double worldX=centerX+(e.X-Width/2.0-panX)/scale;
    double worldY=centerY-(e.Y-Height/2.0-panY)/scale;
    scale=Math.Max(0.05,Math.Min(2000,scale*factor));
    panX=e.X-Width/2.0-(worldX-centerX)*scale;
    panY=e.Y-Height/2.0+(worldY-centerY)*scale;
   }
   Invalidate();
  }
  PreviewSymbolUnit Unit {get{return data!=null&&data.Symbol!=null&&data.Symbol.Units!=null&&data.Symbol.Units.Length>0?data.Symbol.Units[0]:null;}}
  void EnsureFit(){
   if(fitted||data==null||Width<10||Height<10)return;
   double minX=double.MaxValue,minY=double.MaxValue,maxX=double.MinValue,maxY=double.MinValue;
   Action<double,double> add=(x,y)=>{if(x<minX)minX=x;if(y<minY)minY=y;if(x>maxX)maxX=x;if(y>maxY)maxY=y;};
   Action<double[][]> addPoints=points=>{if(points!=null)foreach(var p in points)if(p!=null&&p.Length>=2)add(p[0],p[1]);};
   if(tab==0&&Unit!=null){
    var unit=Unit;
    if(unit.Pins!=null)foreach(var pin in unit.Pins){add(pin.X,pin.Y);add(pin.EndX,pin.EndY);}
    if(unit.Rectangles!=null)foreach(var r in unit.Rectangles){add(r.X,r.Y);add(r.X+r.Width,r.Y+r.Height);}
    if(unit.Circles!=null)foreach(var c in unit.Circles){add(c.X-c.Radius,c.Y-c.Radius);add(c.X+c.Radius,c.Y+c.Radius);}
    if(unit.Ellipses!=null)foreach(var el in unit.Ellipses){add(el.X-el.RadiusX,el.Y-el.RadiusY);add(el.X+el.RadiusX,el.Y+el.RadiusY);}
    if(unit.Polylines!=null)foreach(var line in unit.Polylines)addPoints(line.Points);
    if(unit.Arcs!=null)foreach(var line in unit.Arcs)addPoints(line.Points);
    if(unit.Texts!=null)foreach(var text in unit.Texts)add(text.X,text.Y);
   }else if(tab==1&&data.Footprint!=null){
    var fp=data.Footprint;
    if(fp.Pads!=null)foreach(var pad in fp.Pads){double r=Math.Max(pad.Width,pad.Height)/2;add(pad.X-r,pad.Y-r);add(pad.X+r,pad.Y+r);addPoints(pad.Points);}
    if(fp.Tracks!=null)foreach(var line in fp.Tracks)addPoints(line.Points);
    if(fp.Arcs!=null)foreach(var line in fp.Arcs)addPoints(line.Points);
    if(fp.Regions!=null)foreach(var line in fp.Regions)addPoints(line.Points);
    if(fp.Circles!=null)foreach(var c in fp.Circles){add(c.X-c.Radius,c.Y-c.Radius);add(c.X+c.Radius,c.Y+c.Radius);}
    if(fp.Rectangles!=null)foreach(var r in fp.Rectangles){add(r.X,r.Y);add(r.X+r.Width,r.Y+r.Height);}
    if(fp.Texts!=null)foreach(var text in fp.Texts)add(text.X,text.Y);
    if(fp.Holes!=null)foreach(var hole in fp.Holes){add(hole.X-hole.Diameter/2,hole.Y-hole.Diameter/2);add(hole.X+hole.Diameter/2,hole.Y+hole.Diameter/2);}
   }
   if(minX==double.MaxValue){minX=-5;minY=-5;maxX=5;maxY=5;}
   double width=Math.Max(0.1,maxX-minX),height=Math.Max(0.1,maxY-minY);
   centerX=(minX+maxX)/2;centerY=(minY+maxY)/2;panX=0;panY=0;
   scale=Math.Max(0.05,Math.Min((Width-36)/width,(Height-44)/height));
   fitted=true;
  }
  PointF Pt(double x,double y){return new PointF((float)(Width/2.0+(x-centerX)*scale+panX),(float)(Height/2.0-(y-centerY)*scale+panY));}
  float Px(double mm){return (float)(mm*scale);}
  static Color LayerColor(int layer){
   switch(layer){
    case 1:return Color.FromArgb(255,32,32);case 2:return Color.FromArgb(46,125,255);
    case 3:return Color.FromArgb(245,232,20);case 4:return Color.FromArgb(78,168,255);
    case 7:case 8:return Color.FromArgb(124,20,143);
    case 11:case 12:return Color.FromArgb(0,180,42);case 13:case 14:case 15:return Color.FromArgb(170,183,196);
    default:return Color.FromArgb(140,140,140);
   }
  }
  static int LayerRank(int layer){return layer==3||layer==4?3:layer==1||layer==11?2:layer==2?0:1;}
  protected override void OnPaint(PaintEventArgs e){
   var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
   if(data==null){
    g.Clear(PanelTheme.Input);
    TextRenderer.DrawText(g,status??"",Font,ClientRectangle,PanelTheme.Muted,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.WordBreak);
    return;
   }
   if(tab==2)Paint3d(g);
   else if(tab==1)PaintFootprint(g);
   else PaintSymbol(g);
   PaintHint(g);
  }
  void PaintHint(Graphics g){
   string hint=tab==2?"拖动旋转 · 滚轮缩放 · 双击复位":"拖动平移 · 滚轮缩放 · 双击复位";
   string info="";
   if(tab==0&&data.Symbol!=null){
    info=data.Symbol.Name??"";
    if(data.Symbol.Units!=null&&data.Symbol.Units.Length>1)info+=" · 共 "+data.Symbol.Units.Length+" 个单元，仅显示第 1 个";
   }else if(tab==1&&data.Footprint!=null)info=data.Footprint.Name??"";
   else if(tab==2&&data.Model3d!=null&&data.Model3d.Size!=null&&data.Model3d.Size.Length>=3){
    info=string.Format(CultureInfo.InvariantCulture,"{0:0.##} × {1:0.##} × {2:0.##} mm",data.Model3d.Size[0],data.Model3d.Size[1],data.Model3d.Size[2]);
    if(data.Model3d.Truncated)info+=" · 面数已抽稀（源 "+data.Model3d.SourceFaceCount+" 面）";
   }
   Color color=tab==1?Color.FromArgb(170,175,170):Color.FromArgb(120,120,120);
   TextRenderer.DrawText(g,hint,Font,new Rectangle(6,Height-Font.Height-4,Width/2,Font.Height+2),color,TextFormatFlags.Left|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
   TextRenderer.DrawText(g,info,Font,new Rectangle(Width/2,Height-Font.Height-4,Width/2-6,Font.Height+2),color,TextFormatFlags.Right|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
  }
  void PaintGrid(Graphics g,Color color){
   double[] steps={0.5,1,2.54,5,10,25.4,50};
   double step=steps[steps.Length-1];
   foreach(double candidate in steps)if(candidate*scale>=16){step=candidate;break;}
   double left=centerX-(Width/2.0+panX)/scale,right=centerX+(Width/2.0-panX)/scale;
   double bottom=centerY-(Height/2.0-panY)/scale,top=centerY+(Height/2.0+panY)/scale;
   using(var pen=new Pen(color)){
    for(double x=Math.Floor(left/step)*step;x<=right;x+=step){var a=Pt(x,bottom);var b=Pt(x,top);g.DrawLine(pen,a.X,0,a.X,Height);}
    for(double y=Math.Floor(bottom/step)*step;y<=top;y+=step){var a=Pt(left,y);g.DrawLine(pen,0,a.Y,Width,a.Y);}
   }
  }
  Font ScaledFont(double mm,double min,double max,bool bold){
   float size=(float)Math.Max(min,Math.Min(max,mm*scale*0.72));
   return new Font(Font.FontFamily,size,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel);
  }
  void DrawWorldText(Graphics g,string text,double x,double y,double fontMm,double rotationDeg,Color color,StringAlignment horizontal,StringAlignment vertical){
   if(string.IsNullOrEmpty(text))return;
   var point=Pt(x,y);
   using(var font=ScaledFont(fontMm,6,30,false))
   using(var brush=new SolidBrush(color))
   using(var format=new StringFormat{Alignment=horizontal,LineAlignment=vertical}){
    var state=g.Save();g.TranslateTransform(point.X,point.Y);g.RotateTransform((float)-rotationDeg);
    g.DrawString(text,font,brush,0,0,format);g.Restore(state);
   }
  }
  void PaintSymbol(Graphics g){
   EnsureFit();Color ink,pinInk,body,nameColor,numberColor,background,graphicBorder,graphicFill;float lineFactor;
   SymbolPalette(out ink,out pinInk,out body,out nameColor,out numberColor,out background,out lineFactor,out graphicBorder,out graphicFill);
   g.Clear(background);PaintGrid(g,Color.FromArgb(236,236,236));
   var unit=Unit;if(unit==null)return;
   /* local.54 层序同网页预览：主体填充 -> 内部线条 -> 引脚线 ->
      主体边框描边（压引脚线）-> 引脚文字 -> 标注。填充/描边
      两遍，边框上层但填充不盖引脚名；颜色口径不变。 */
   PaintSymbolBody(g,unit,ink,body,graphicBorder,graphicFill,true);
   PaintSymbolLines(g,unit.Polylines,graphicBorder,graphicFill);PaintSymbolLines(g,unit.Arcs,graphicBorder,graphicFill);
   if(unit.Pins!=null)foreach(var pin in unit.Pins){
    if(!pin.Visible)continue;
    var from=Pt(pin.X,pin.Y);var to=Pt(pin.EndX,pin.EndY);
    using(var pen=new Pen(pinInk,Math.Max(1,Px(0.05))*lineFactor))g.DrawLine(pen,from,to);
    double dx=pin.EndX-pin.X,dy=pin.EndY-pin.Y;double length=Math.Sqrt(dx*dx+dy*dy);
    if(length<0.001){dx=1;dy=0;length=1;}dx/=length;dy/=length;
    if(pin.Inverted){
     var c=Pt(pin.EndX+dx*0.35,pin.EndY+dy*0.35);float r=Math.Max(2,Px(0.35));
     using(var brush=new SolidBrush(Color.White))g.FillEllipse(brush,c.X-r,c.Y-r,r*2,r*2);
     using(var pen=new Pen(pinInk))g.DrawEllipse(pen,c.X-r,c.Y-r,r*2,r*2);
    }
    if(pin.Clock){
     var tip=Pt(pin.EndX+dx*0.7,pin.EndY+dy*0.7);
     var left=Pt(pin.EndX-dy*0.35,pin.EndY+dx*0.35);var right=Pt(pin.EndX+dy*0.35,pin.EndY-dx*0.35);
     using(var pen=new Pen(pinInk)){g.DrawLine(pen,left,tip);g.DrawLine(pen,right,tip);}
    }
   }
   PaintSymbolBody(g,unit,ink,body,graphicBorder,graphicFill,false);
   if(unit.Pins!=null)foreach(var pin in unit.Pins){
    if(!pin.Visible)continue;
    double dx=pin.EndX-pin.X,dy=pin.EndY-pin.Y;double length=Math.Sqrt(dx*dx+dy*dy);
    if(length<0.001){dx=1;dy=0;length=1;}dx/=length;dy/=length;
    if(pin.NameVisible&&!string.IsNullOrEmpty(pin.Name)){
     var horizontal=dx>0.5?StringAlignment.Near:dx<-0.5?StringAlignment.Far:StringAlignment.Center;
     var vertical=dy>0.5?StringAlignment.Far:dy<-0.5?StringAlignment.Near:StringAlignment.Center;
     DrawWorldText(g,pin.Name,pin.EndX+dx*0.3,pin.EndY+dy*0.3,1.27,0,nameColor,horizontal,vertical);
    }
    if(pin.NumberVisible&&!string.IsNullOrEmpty(pin.Number)){
     double px=-dy,py=dx;if(py<0||(py==0&&px<0)){px=-px;py=-py;}
     DrawWorldText(g,pin.Number,(pin.X+pin.EndX)/2+px*0.35,(pin.Y+pin.EndY)/2+py*0.35,1.0,0,numberColor,StringAlignment.Center,StringAlignment.Center);
    }
   }
   if(unit.Texts!=null)foreach(var text in unit.Texts){
    if(text.Hidden)continue;
    var horizontal=text.Anchor=="middle"?StringAlignment.Center:text.Anchor=="end"?StringAlignment.Far:StringAlignment.Near;
    DrawWorldText(g,text.Text,text.X,text.Y,text.FontSize>0?text.FontSize:1.27,text.Rotation,nameColor,horizontal,StringAlignment.Center);
   }
  }
  /* local.56 (Sato): chip body rectangle (largest rect of a
     non-passive unit) uses custom border/fill; non-body
     graphics are AD blue border/fill, never recolored by
     custom border/fill. Resistor outline blue no fill,
     arrow/diode blue border and blue fill. */
  static readonly Color GraphicBlue=Color.FromArgb(0,0,255);
  static bool IsPassivePrefix(string prefix){
   string p=(prefix??"").Trim().TrimEnd('?').ToUpperInvariant();
   return p=="LED"||p=="D"||p=="ZD"||p=="Q"||p=="R"||p=="C"||p=="L"||p=="F";
  }
  static int BodyRectIndex(PreviewSymbolUnit unit){
   if(unit==null||unit.Rectangles==null||IsPassivePrefix(unit.Prefix))return -1;
   int best=-1;double area=0;
   for(int i=0;i<unit.Rectangles.Length;i++){
    double a=Math.Abs(unit.Rectangles[i].Width*unit.Rectangles[i].Height);
    if(a>area){area=a;best=i;}
   }
   return best;
  }
  void PaintSymbolBody(Graphics g,PreviewSymbolUnit unit,Color ink,Color body,Color graphicBorder,Color graphicFill,bool fillPass){
   int bodyRect=BodyRectIndex(unit);
   if(unit.Rectangles!=null)for(int i=0;i<unit.Rectangles.Length;i++){
    var r=unit.Rectangles[i];bool isBody=i==bodyRect;
    var a=Pt(r.X,r.Y+r.Height);var rect=new RectangleF(a.X,a.Y,Px(r.Width),Px(r.Height));
    if(fillPass){
     if(isBody){if(body!=Color.Transparent)using(var brush=new SolidBrush(body))g.FillRectangle(brush,rect);}
     else if(r.Fill)using(var brush=new SolidBrush(graphicFill))g.FillRectangle(brush,rect);
    }
    else using(var pen=new Pen(isBody?ink:graphicBorder,Math.Max(1,Px(r.StrokeWidth))))g.DrawRectangle(pen,rect.X,rect.Y,rect.Width,rect.Height);
   }
   if(unit.Circles!=null)foreach(var c in unit.Circles){
    var a=Pt(c.X-c.Radius,c.Y+c.Radius);var rect=new RectangleF(a.X,a.Y,Px(c.Radius*2),Px(c.Radius*2));
    if(fillPass){if(c.Fill)using(var brush=new SolidBrush(graphicFill))g.FillEllipse(brush,rect);}
    else using(var pen=new Pen(graphicBorder,Math.Max(1,Px(c.StrokeWidth))))g.DrawEllipse(pen,rect);
   }
   if(unit.Ellipses!=null)foreach(var el in unit.Ellipses){
    var a=Pt(el.X-el.RadiusX,el.Y+el.RadiusY);var rect=new RectangleF(a.X,a.Y,Px(el.RadiusX*2),Px(el.RadiusY*2));
    if(fillPass){if(el.Fill)using(var brush=new SolidBrush(graphicFill))g.FillEllipse(brush,rect);}
    else using(var pen=new Pen(graphicBorder,Math.Max(1,Px(el.StrokeWidth))))g.DrawEllipse(pen,rect);
   }
  }
  void PaintSymbolLines(Graphics g,PreviewPolyline[] lines,Color graphicBorder,Color graphicFill){
   if(lines==null)return;
   foreach(var line in lines){
    if(line.Points==null||line.Points.Length<2)continue;
    var points=new PointF[line.Points.Length];
    for(int i=0;i<points.Length;i++)points[i]=Pt(line.Points[i][0],line.Points[i][1]);
    if(line.Fill&&points.Length>=3)using(var brush=new SolidBrush(graphicFill))g.FillPolygon(brush,points);
    using(var pen=new Pen(graphicBorder,Math.Max(1,Px(line.StrokeWidth))))g.DrawLines(pen,points);
   }
  }
  void PaintFootprint(Graphics g){
   EnsureFit();g.Clear(Color.FromArgb(5,6,7));
   var fp=data.Footprint;if(fp==null)return;
   var lines=new List<PreviewPolyline>();
   if(fp.Regions!=null)lines.AddRange(fp.Regions);
   if(fp.Tracks!=null)lines.AddRange(fp.Tracks);
   if(fp.Arcs!=null)lines.AddRange(fp.Arcs);
   lines.Sort((a,b)=>LayerRank(a.Layer).CompareTo(LayerRank(b.Layer)));
   foreach(var line in lines){
    if(line.Points==null||line.Points.Length<2)continue;
    var points=new PointF[line.Points.Length];
    for(int i=0;i<points.Length;i++)points[i]=Pt(line.Points[i][0],line.Points[i][1]);
    bool region=fp.Regions!=null&&Array.IndexOf(fp.Regions,line)>=0;
    if(region&&points.Length>=3){
     using(var brush=new SolidBrush(Color.FromArgb(90,LayerColor(line.Layer))))g.FillPolygon(brush,points);
    }else{
     using(var pen=new Pen(LayerColor(line.Layer),Math.Max(1,Px(line.Width>0?line.Width:line.StrokeWidth)))){pen.LineJoin=LineJoin.Round;pen.StartCap=LineCap.Round;pen.EndCap=LineCap.Round;g.DrawLines(pen,points);}
    }
   }
   if(fp.Circles!=null)foreach(var c in fp.Circles){
    var a=Pt(c.X-c.Radius,c.Y+c.Radius);var rect=new RectangleF(a.X,a.Y,Px(c.Radius*2),Px(c.Radius*2));
    using(var pen=new Pen(LayerColor(c.Layer),Math.Max(1,Px(c.Width))))g.DrawEllipse(pen,rect);
   }
   if(fp.Rectangles!=null)foreach(var r in fp.Rectangles){
    var a=Pt(r.X,r.Y+r.Height);var rect=new RectangleF(a.X,a.Y,Px(r.Width),Px(r.Height));
    using(var pen=new Pen(LayerColor(r.Layer),Math.Max(1,Px(r.StrokeWidth))))g.DrawRectangle(pen,rect.X,rect.Y,rect.Width,rect.Height);
   }
   if(fp.Pads!=null)foreach(var pad in fp.Pads)PaintPad(g,pad);
   if(fp.Holes!=null)foreach(var hole in fp.Holes){
    var c=Pt(hole.X,hole.Y);float r=Math.Max(1.5F,Px(hole.Diameter/2));
    using(var brush=new SolidBrush(Color.FromArgb(5,6,7)))g.FillEllipse(brush,c.X-r,c.Y-r,r*2,r*2);
    using(var pen=new Pen(Color.FromArgb(200,200,200)))g.DrawEllipse(pen,c.X-r,c.Y-r,r*2,r*2);
   }
   if(fp.Texts!=null)foreach(var text in fp.Texts){
    if(!text.Visible)continue;
    DrawWorldText(g,text.Text,text.X,text.Y,text.FontSize>0?text.FontSize:1.0,text.Rotation,LayerColor(text.Layer),StringAlignment.Center,StringAlignment.Center);
   }
  }
  void PaintPad(Graphics g,PreviewPad pad){
   Color fill=pad.Layer==2?Color.FromArgb(46,125,255):pad.Layer==11||pad.Layer==12||pad.HoleDiameter>0&&pad.Layer!=1&&pad.Layer!=2?Color.FromArgb(217,180,59):Color.FromArgb(255,32,32);
   var center=Pt(pad.X,pad.Y);
   var state=g.Save();g.TranslateTransform(center.X,center.Y);g.RotateTransform((float)-pad.Rotation);
   float w=Math.Max(2,Px(pad.Width)),h=Math.Max(2,Px(pad.Height));
   using(var brush=new SolidBrush(fill))
   using(var pen=new Pen(fill)){
    if(pad.Points!=null&&pad.Points.Length>=3){
     g.Restore(state);state=g.Save();
     var points=new PointF[pad.Points.Length];
     for(int i=0;i<points.Length;i++)points[i]=Pt(pad.Points[i][0],pad.Points[i][1]);
     g.FillPolygon(brush,points);g.DrawPolygon(pen,points);
    }else if(pad.Shape=="ELLIPSE"||pad.Shape=="CIRCLE"){
     g.FillEllipse(brush,-w/2,-h/2,w,h);g.DrawEllipse(pen,-w/2,-h/2,w,h);
    }else if(pad.Shape=="OVAL"||pad.Shape=="ROUNDRECT"){
     // EasyEDA OVAL 是胶囊形（stadium，r=min(w,h)/2），不是椭圆；
     // 画成椭圆两头收尖（C660942）。与 preview.js/Workbench 一致。
     float r=pad.Shape=="OVAL"?Math.Min(w,h)/2:Math.Min(w,h)*0.25F;
     using(var path=new GraphicsPath()){
      float x=-w/2,y=-h/2,d=r*2;
      path.AddArc(x,y,d,d,180,90);path.AddArc(x+w-d,y,d,d,270,90);
      path.AddArc(x+w-d,y+h-d,d,d,0,90);path.AddArc(x,y+h-d,d,d,90,90);
      path.CloseFigure();
      g.FillPath(brush,path);g.DrawPath(pen,path);
     }
    }else{
     g.FillRectangle(brush,-w/2,-h/2,w,h);g.DrawRectangle(pen,-w/2,-h/2,w,h);
    }
   }
   g.Restore(state);
   if(pad.HoleDiameter>0){
    var holeState=g.Save();g.TranslateTransform(center.X,center.Y);
    float d=Math.Max(2,Px(pad.HoleDiameter));
    if(pad.HoleLength>pad.HoleDiameter){
     g.RotateTransform((float)-pad.SlotAngle);
     float length=Px(pad.HoleLength);
     using(var pen=new Pen(Color.FromArgb(5,6,7),d)){pen.StartCap=LineCap.Round;pen.EndCap=LineCap.Round;g.DrawLine(pen,-length/2,0,length/2,0);}
     using(var pen=new Pen(Color.FromArgb(220,220,220))){g.DrawArc(pen,-length/2-d/2,-d/2,d,d,90,180);g.DrawArc(pen,length/2-d/2,-d/2,d,d,-90,180);g.DrawLine(pen,-length/2,-d/2,length/2,-d/2);g.DrawLine(pen,-length/2,d/2,length/2,d/2);}
    }else{
     using(var brush=new SolidBrush(Color.FromArgb(5,6,7)))g.FillEllipse(brush,-d/2,-d/2,d,d);
     using(var pen=new Pen(Color.FromArgb(220,220,220)))g.DrawEllipse(pen,-d/2,-d/2,d,d);
    }
    g.Restore(holeState);
   }
   if(!string.IsNullOrEmpty(pad.Number)&&Px(Math.Min(pad.Width,pad.Height))>11)
    DrawWorldText(g,pad.Number,pad.X,pad.Y,Math.Min(pad.Width,pad.Height)*0.55,0,Color.White,StringAlignment.Center,StringAlignment.Center);
  }
  // Workbench-style 3D: perspective camera, PCB substrate with ENIG-gold
  // pads and silkscreen outline under the model, three-point lighting
  // (ambient + key diffuse + specular highlight), soft contact shadow.
  // Data comes from the converter preview geometry (lceda.cn source).
  void Paint3d(Graphics g){
   using(var bg=new LinearGradientBrush(ClientRectangle,Color.FromArgb(250,250,248),Color.FromArgb(226,228,224),90F))
    g.FillRectangle(bg,ClientRectangle);
   var model=data.Model3d;
   if(model==null||model.Vertices==null||model.Faces==null||model.Vertices.Length==0||model.Faces.Length==0){
    TextRenderer.DrawText(g,"该元件暂无 3D 模型",Font,ClientRectangle,Color.FromArgb(120,120,120),TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
    return;
   }
   double sizeX=model.Size!=null&&model.Size.Length>0?model.Size[0]:2;
   double sizeY=model.Size!=null&&model.Size.Length>1?model.Size[1]:2;
   double sizeZ=model.Size!=null&&model.Size.Length>2?model.Size[2]:1;
   double radius=Math.Max(0.1,Math.Sqrt(sizeX*sizeX+sizeY*sizeY+sizeZ*sizeZ)/2);
   double boardX=sizeX*1.9+1.2,boardY=sizeY*1.9+1.2;
   double fit=Math.Min(Width,Height-30)/2.0/Math.Max(radius,Math.Max(boardX,boardY)/2)*0.94*zoom3d;
   double cosYaw=Math.Cos(yaw),sinYaw=Math.Sin(yaw),cosPitch=Math.Cos(pitch),sinPitch=Math.Sin(pitch);
   double camera=radius*7+6;
   Func<double,double,double,PointF> project=(x,y,z)=>{
    double x1=x*cosYaw-y*sinYaw,y1=x*sinYaw+y*cosYaw;
    double y2=y1*cosPitch-z*sinPitch,z2=y1*sinPitch+z*cosPitch;
    double persp=camera/Math.Max(1,camera+y2);
    return new PointF((float)(Width/2.0+x1*fit*persp),(float)((Height-16)/2.0-z2*fit*persp));
   };
   Func<double,double,double,double[]> rotate=(x,y,z)=>{
    double x1=x*cosYaw-y*sinYaw,y1=x*sinYaw+y*cosYaw;
    return new[]{x1,y1*cosPitch-z*sinPitch,y1*sinPitch+z*cosPitch};
   };
   double baseZ=-sizeZ/2;
   // Contact shadow on the board plane.
   var shadow=new[]{
    project(-sizeX*0.62,sizeY*0.62,baseZ+0.01),project(sizeX*0.62,sizeY*0.62,baseZ+0.01),
    project(sizeX*0.62,-sizeY*0.62,baseZ+0.01),project(-sizeX*0.62,-sizeY*0.62,baseZ+0.01)};
   // PCB substrate: top face, side walls, gold pads, silkscreen outline.
   double thickness=0.16*Math.Max(1,radius/3);
   var top=new[]{
    project(-boardX/2,boardY/2,baseZ),project(boardX/2,boardY/2,baseZ),
    project(boardX/2,-boardY/2,baseZ),project(-boardX/2,-boardY/2,baseZ)};
   var bottom=new[]{
    project(-boardX/2,boardY/2,baseZ-thickness),project(boardX/2,boardY/2,baseZ-thickness),
    project(boardX/2,-boardY/2,baseZ-thickness),project(-boardX/2,-boardY/2,baseZ-thickness)};
   using(var side=new SolidBrush(Color.FromArgb(18,64,40)))
   using(var edge=new Pen(Color.FromArgb(12,44,28))){
    for(int i=0;i<4;i++){
     int j=(i+1)%4;
     var wall=new[]{top[i],top[j],bottom[j],bottom[i]};
     g.FillPolygon(side,wall);g.DrawPolygon(edge,wall);
    }
   }
   using(var board=new LinearGradientBrush(new Rectangle(0,0,Math.Max(1,Width),Math.Max(1,Height)),Color.FromArgb(24,92,56),Color.FromArgb(16,70,42),45F))
    g.FillPolygon(board,top);
   using(var shadowBrush=new SolidBrush(Color.FromArgb(70,0,0,0)))g.FillPolygon(shadowBrush,shadow);
   // Gold pads from the footprint, projected onto the board.
   if(data.Footprint!=null&&data.Footprint.Pads!=null){
    using(var gold=new SolidBrush(Color.FromArgb(212,175,55)))
    using(var goldEdge=new Pen(Color.FromArgb(160,128,32))){
     foreach(var pad in data.Footprint.Pads){
      double hw=pad.Width/2,hh=pad.Height/2;
      double rad=pad.Rotation*Math.PI/180,cos=Math.Cos(rad),sin=Math.Sin(rad);
      var corners=new PointF[4];
      double[,] local={{-hw,hh},{hw,hh},{hw,-hh},{-hw,-hh}};
      for(int i=0;i<4;i++){
       double lx=local[i,0],ly=local[i,1];
       corners[i]=project(pad.X+lx*cos-ly*sin,pad.Y+lx*sin+ly*cos,baseZ+0.005);
      }
      g.FillPolygon(gold,corners);g.DrawPolygon(goldEdge,corners);
     }
    }
    // Silkscreen courtyard outline.
    double silkX=sizeX/2+0.35,silkY=sizeY/2+0.35;
    var silk=new[]{
     project(-silkX,silkY,baseZ+0.005),project(silkX,silkY,baseZ+0.005),
     project(silkX,-silkY,baseZ+0.005),project(-silkX,-silkY,baseZ+0.005)};
    using(var pen=new Pen(Color.FromArgb(235,235,230),1.4F))g.DrawPolygon(pen,silk);
    var pin1=project(-silkX,silkY,baseZ+0.005);
    using(var brush=new SolidBrush(Color.FromArgb(235,235,230)))g.FillEllipse(brush,pin1.X-3,pin1.Y-3,6,6);
   }
   var screen=new PointF[model.Vertices.Length];var depth=new double[model.Vertices.Length];
   var rotated=new double[model.Vertices.Length][];
   for(int i=0;i<model.Vertices.Length;i++){
    var v=model.Vertices[i];double x=v.Length>0?v[0]:0,y=v.Length>1?v[1]:0,z=v.Length>2?v[2]:0;
    rotated[i]=rotate(x,y,z);depth[i]=rotated[i][1];
    screen[i]=project(x,y,z);
   }
   var order=new int[model.Faces.Length];
   for(int i=0;i<order.Length;i++)order[i]=i;
   Array.Sort(order,(a,b)=>FaceDepth(model.Faces[b],depth).CompareTo(FaceDepth(model.Faces[a],depth)));
   bool edges=model.Faces.Length<=6000;
   foreach(int index in order){
    var face=model.Faces[index];
    if(face==null||face.Length<3)continue;
    int a=face[0],b=face[1],c=face[2];
    if(a<0||b<0||c<0||a>=screen.Length||b>=screen.Length||c>=screen.Length)continue;
    var points=new[]{screen[a],screen[b],screen[c]};
    Color baseColor=Color.FromArgb(52,54,58);
    int material=face.Length>3?face[3]:-1;
    if(material>=0&&model.Materials!=null&&material<model.Materials.Length&&model.Materials[material]!=null&&model.Materials[material].Length>=3){
     var rgb=model.Materials[material];
     baseColor=Color.FromArgb(Clamp255(rgb[0]),Clamp255(rgb[1]),Clamp255(rgb[2]));
    }
    double diffuse,specular;
    FaceLighting(rotated[a],rotated[b],rotated[c],out diffuse,out specular);
    var fill=Color.FromArgb(
     Clamp255(baseColor.R/255.0*diffuse+specular),
     Clamp255(baseColor.G/255.0*diffuse+specular),
     Clamp255(baseColor.B/255.0*diffuse+specular));
    using(var brush=new SolidBrush(fill))g.FillPolygon(brush,points);
    if(edges)using(var pen=new Pen(Color.FromArgb(36,0,0,0)))g.DrawPolygon(pen,points);
   }
  }
  static void FaceLighting(double[] a,double[] b,double[] c,out double diffuse,out double specular){
   double ux=b[0]-a[0],uy=b[1]-a[1],uz=b[2]-a[2];
   double vx=c[0]-a[0],vy=c[1]-a[1],vz=c[2]-a[2];
   double nx=uy*vz-uz*vy,ny=uz*vx-ux*vz,nz=ux*vy-uy*vx;
   double length=Math.Sqrt(nx*nx+ny*ny+nz*nz);
   if(length<1e-12){diffuse=0.75;specular=0;return;}
   nx/=length;ny/=length;nz/=length;
   if(ny>0){nx=-nx;ny=-ny;nz=-nz;} // normal toward viewer
   // Key light upper-left-front, fill from right, ambient floor.
   double key=Math.Max(0,nx*-0.45+ny*-0.55+nz*0.72);
   double fillLight=Math.Max(0,nx*0.6+ny*-0.3+nz*0.25);
   diffuse=0.32+0.62*key+0.18*fillLight;
   // Blinn specular against the key light.
   double hx=-0.45,hy=-1.55,hz=0.72;
   double hl=Math.Sqrt(hx*hx+hy*hy+hz*hz);hx/=hl;hy/=hl;hz/=hl;
   double ndh=Math.Max(0,nx*hx+ny*hy+nz*hz);
   specular=0.28*Math.Pow(ndh,42);
  }
  static int Clamp255(double value){return Math.Max(0,Math.Min(255,(int)Math.Round(value*255)));}
  static double FaceDepth(int[] face,double[] depth){
   if(face==null||face.Length<3)return 0;double sum=0;int count=0;
   for(int i=0;i<3;i++)if(face[i]>=0&&face[i]<depth.Length){sum+=depth[face[i]];count++;}
   return count==0?0:sum/count;
  }

 }
}
