using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace LibrarySearch {
 /* Libris Next 宿主 UI 辅助类型：现版 WinForms 面板未移植，但
    Updates.UpdatePage 与 PreviewPane.GdiPreviewPane（GDI 回退）
    仍引用 PanelButton / DragSplitter，故从现版源码抽最小完整
    实现到本文件，命名空间与类型名照现版（LibrarySearch）。
    来源：PanelButtonKind/PanelButtonGlyph/PanelButton 原样取自
    现版 LibraryPanel.cs；AtomicDrag/DrawCache(Brush/Pen)/
    SmoothText/DragSnapshotOverlay/DragSplitter 取自现版
    InlineSearch.cs。DragSplitter 只保留宿主实际接线的行为：
    delta 增量拖动、16ms 帧合并、双击复位、键盘步进/Esc 取消、
    ClampPercent 双钳制、三点抓手、local.44 快照覆盖层整块交换
    （含双截验证与第 3 帧中间态验证）、覆盖层不可用时
    local.40 LockWindowUpdate 原子帧回退。现版面板专属呈现
    （ResultScrollBar/corner 旧位擦除、筛选行盾牌、WebView2
    抓屏覆盖、帧耗时日志、InlineModelResults 拖动通知）在
    Next 宿主无接线对象，未移植；帧末重绘简化为受影响根子树
    全量 Invalidate + 逆序 Update（跳过 WebView2 子树），
    GDI 回退树很小，最终像素与现版一致。 */
 /* local.40 方案 B 帧级原子呈现（Sato 定默认启用、无开关；
    方案 A 实测帧成本约 55-65ms、p95 68-202ms 压不进
    16ms，B 为主修法）：拖动帧内 LockWindowUpdate 冻结受影响根
    的屏幕呈现，Apply 移位 + 全树 Invalidate 在锁内完成，
    解锁后才同步 Update。锁定期内子窗口移位不呈现、
    旧像素不 blit 成双份，DWM 只看到解锁后的终态（帧
    超时也只是新旧整帧交替，不再半成品双份）。锁内绝不
    Update/直画：锁定窗口 Update 会验证掉失效区、直画被
    裁剪，故呈现动作全部排队到解锁后按原帧序执行。
    装上即原子呈现；呈现帧率仍受帧成本限（约 15fps 量级），
    目标是只呈现完整帧、重影消失。LockWindowUpdate
    全局只锁一个窗口：深度计数防嵌套重锁，TryLock 失败
    （他人持锁/句柄未建）退回非原子帧，不阻塞拖动。 */
 internal static class AtomicDrag {
  internal static readonly bool Enabled=true; /* Sato 定默认启用 */
  [System.Runtime.InteropServices.DllImport("user32.dll")]
  static extern bool LockWindowUpdate(IntPtr hWndLock);
  /* 可注入锁实现（Local40Tests 用假实现验配对/异常解锁，
     不依赖真实窗口站）；生产恒为 LockWindowUpdate。 */
  internal static Func<IntPtr,bool> LockImpl=LockWindowUpdate;
  static int lockDepth;
  internal static bool IsLocked {get{return lockDepth>0;}}
  /* 是否上锁（纯函数，Local40Tests 覆盖）：开关开 + 拖动中
     + 根句柄已建，三者缺一走 local.39 原帧序。 */
  internal static bool ShouldLock(bool enabled,bool dragging,bool handleCreated){
   return enabled&&dragging&&handleCreated;
  }
  internal static bool TryLock(Control root){
   if(root==null||root.IsDisposed||!root.IsHandleCreated)return false;
   if(lockDepth>0){lockDepth++;return true;} /* 已锁：只计数，不重锁 */
   bool ok;
   try{ok=LockImpl(root.Handle);}catch(Exception){ok=false;}
   if(!ok)return false;
   lockDepth=1;return true;
  }
  internal static void Unlock(){
   if(lockDepth<=0)return; /* 无锁解锁是 no-op，防异常路径重复解锁 */
   lockDepth--;
   if(lockDepth==0){
    try{LockImpl(IntPtr.Zero);}catch(Exception){}
   }
  }
 }
 /* local.39 自绘资源缓存（只留 Brush/Pen：Next 宿主无现版
    列表/详情的字体缓存消费方）。按颜色缓存不 Dispose；
    仅 UI 线程调用，与既有自绘同线程口径。 */
 internal static class DrawCache {
  static readonly Dictionary<Color,SolidBrush> Brushes=new Dictionary<Color,SolidBrush>();
  static readonly Dictionary<Color,Pen> Pens=new Dictionary<Color,Pen>();
  public static SolidBrush Brush(Color color){
   SolidBrush brush;
   if(!Brushes.TryGetValue(color,out brush)){brush=new SolidBrush(color);Brushes[color]=brush;}
   return brush;
  }
  public static Pen Pen(Color color){
   Pen pen;
   if(!Pens.TryGetValue(color,out pen)){pen=new Pen(color);Pens[color]=pen;}
   return pen;
  }
 }
 /* local.39 文字平滑：自绘文字原走 TextRenderer.DrawText
    （GDI ClearType），双缓冲内存位图上 ClearType 被关/退化，
    Sato 实机见详情大字标题与列表型号字锯齿。改 GDI+
    DrawString + AntiAliasGridFit 灰度平滑（位图上可靠），
    字体家族/字号/颜色口径不变。TextFormatFlags 子集映射
    到 StringFormat（对齐/垂直/省略号/单行/前缀），
    GenericTypographic 去内边距与原 rect 偏移口径对齐；
    度量同走 MeasureString，列宽/徽标宽与绘制同源。 */
 internal static class SmoothText {
  static readonly Dictionary<TextFormatFlags,StringFormat> Formats=
   new Dictionary<TextFormatFlags,StringFormat>();
  static Bitmap measureBitmap;
  static Graphics measureGraphics;
  internal static StringAlignment AlignmentOf(TextFormatFlags flags){
   if((flags&TextFormatFlags.Right)!=0)return StringAlignment.Far;
   if((flags&TextFormatFlags.HorizontalCenter)!=0)return StringAlignment.Center;
   return StringAlignment.Near;
  }
  internal static StringAlignment LineAlignmentOf(TextFormatFlags flags){
   if((flags&TextFormatFlags.Bottom)!=0)return StringAlignment.Far;
   if((flags&TextFormatFlags.VerticalCenter)!=0)return StringAlignment.Center;
   return StringAlignment.Near;
  }
  internal static StringTrimming TrimmingOf(TextFormatFlags flags){
   return (flags&TextFormatFlags.EndEllipsis)!=0
    ?StringTrimming.EllipsisCharacter:StringTrimming.None;
  }
  static StringFormat FormatFor(TextFormatFlags flags){
   StringFormat format;
   if(Formats.TryGetValue(flags,out format))return format;
   format=(StringFormat)StringFormat.GenericTypographic.Clone();
   format.Alignment=AlignmentOf(flags);
   format.LineAlignment=LineAlignmentOf(flags);
   format.Trimming=TrimmingOf(flags);
   if((flags&TextFormatFlags.SingleLine)!=0)format.FormatFlags|=StringFormatFlags.NoWrap;
   if((flags&TextFormatFlags.WordBreak)!=0)format.FormatFlags&=~StringFormatFlags.NoWrap;
   format.HotkeyPrefix=(flags&TextFormatFlags.NoPrefix)!=0
    ?System.Drawing.Text.HotkeyPrefix.None:System.Drawing.Text.HotkeyPrefix.Show;
   Formats[flags]=format;
   return format;
  }
  /* local.45：放得下的文本不走 EllipsisCharacter 裁剪。
     GDI+ DrawString 在 GenericTypographic+NoWrap+
     EllipsisCharacter 下对临界宽文本会整段裁掉（只剩
     省略号或空白）；颜色行「选择…」是外观页唯一带
     省略号的 Command 按钮（恢复默认/自定义/完成均无），
     与整排空白吻合。判据：同源度量宽<=bounds 宽则
     Trimming=None 直画，放不下仍走省略号。 */
  internal static bool FitsWithoutTrimming(string text,Font font,int width){
   return MeasureWidth(text,font)<=width;
  }
  public static void Draw(Graphics graphics,string text,Font font,
   Rectangle bounds,Color color,TextFormatFlags flags){
   if(graphics==null||string.IsNullOrEmpty(text)||font==null)return;
   if(bounds.Width<=0||bounds.Height<=0)return;
   graphics.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
   StringFormat format=FormatFor(flags);
   if((flags&TextFormatFlags.EndEllipsis)!=0
    &&FitsWithoutTrimming(text,font,bounds.Width))
    format=FormatFor(flags&~TextFormatFlags.EndEllipsis);
   graphics.DrawString(text,font,DrawCache.Brush(color),
    new RectangleF(bounds.X,bounds.Y,bounds.Width,bounds.Height),format);
  }
  /* 与 Draw 同源度量（列宽/徽标宽）：typographic 格式测宽。
     local.45 Draw 放得下判据每帧逐格调用，度量结果按
     文本+字体缓存（上限 512 条清仓），拖动帧不逐格
     MeasureString。 */
  static readonly Dictionary<string,int> WidthCache=
   new Dictionary<string,int>();
  public static int MeasureWidth(string text,Font font){
   if(string.IsNullOrEmpty(text)||font==null)return 0;
   string key=font.FontFamily.Name+"|"+font.Size+"|"
    +(int)font.Style+"|"+text;
   int cached;
   if(WidthCache.TryGetValue(key,out cached))return cached;
   if(measureGraphics==null){
    measureBitmap=new Bitmap(1,1);
    measureGraphics=Graphics.FromImage(measureBitmap);
   }
   measureGraphics.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
   int width=(int)Math.Ceiling(measureGraphics.MeasureString(
    text,font,PointF.Empty,StringFormat.GenericTypographic).Width);
   if(WidthCache.Count>=512)WidthCache.Clear();
   WidthCache[key]=width;
   return width;
  }
 }
 /* local.44 拖动快照覆盖层：整图交换上屏，鼠标透明
    （HTTRANSPARENT，拖动捕获仍在分隔条上），不抢焦点。 */
 internal sealed class DragSnapshotOverlay : Control {
  public Bitmap Image;
   /* 底边锚定（现版抓屏覆盖用；宿主快照覆盖不置位，
      保留字段与绘制口径）。 */
   public bool AlignBottom;
  public DragSnapshotOverlay(){
   SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint
    |ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
   TabStop=false;Margin=Padding.Empty;
   AccessibleName="拖动预览";
  }
  protected override void OnPaint(PaintEventArgs e){
   e.Graphics.Clear(PanelTheme.Background);
   if(Image!=null)e.Graphics.DrawImageUnscaled(Image,0,
    AlignBottom?Height-Image.Height:0);
   }
  protected override void WndProc(ref Message message){
   if(message.Msg==0x0084){message.Result=(IntPtr)(-1);return;}
   base.WndProc(ref message);
  }
 }
 internal enum PanelButtonKind { Command, Primary, Filter, Navigation, Tool, Overlay, Link }
 /* 链接块指引图标：数据手册=文档，立创商城=外链箭头。 */
 internal enum PanelButtonGlyph { None, Datasheet, Shop }
 internal sealed class PanelButton : Control {
  PanelButtonKind kind;
  PanelButtonGlyph glyph;
  bool active,hover,pressed,busy;
  int busyAngle;
  readonly System.Windows.Forms.Timer busyTimer=new System.Windows.Forms.Timer{Interval=80};
  /* 获取中（local.18）：按钮原地转加载动画，不跳全屏获取页。 */
  [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
  public bool Busy {get{return busy;}set{if(busy==value)return;busy=value;if(busy)busyTimer.Start();else busyTimer.Stop();Invalidate();}}
  [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
  public PanelButtonGlyph Glyph {get{return glyph;}set{glyph=value;Invalidate();}}
  [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
  public PanelButtonKind Kind {get{return kind;}set{kind=value;Invalidate();}}
  [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
  public bool Active {get{return active;}set{active=value;Invalidate();}}
  public PanelButton(){busyTimer.Tick+=delegate{busyAngle=(busyAngle+30)%360;Invalidate();};SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw|ControlStyles.Selectable|ControlStyles.StandardClick,true);SetStyle(ControlStyles.StandardDoubleClick,false);TabStop=true;AccessibleRole=AccessibleRole.PushButton;Cursor=Cursors.Default;}
  internal static System.Drawing.Drawing2D.GraphicsPath RoundedPath(RectangleF bounds,float radius){
   var path=new System.Drawing.Drawing2D.GraphicsPath();
   float d=Math.Max(0,Math.Min(radius*2,Math.Min(bounds.Width,bounds.Height)));
   if(d<=0){path.AddRectangle(bounds);return path;}
   path.AddArc(bounds.Left,bounds.Top,d,d,180,90);
   path.AddArc(bounds.Right-d,bounds.Top,d,d,270,90);
   path.AddArc(bounds.Right-d,bounds.Bottom-d,d,d,0,90);
   path.AddArc(bounds.Left,bounds.Bottom-d,d,d,90,90);
   path.CloseFigure();return path;
  }
  protected override void OnPaint(PaintEventArgs e){
   bool nav=kind==PanelButtonKind.Navigation;
   /* 主按钮 = 强调色淡香槟黄底深字（深浅一致）；
      Overlay 是产品图上的半透明深灰箭头/计数。 */
   Color background=nav?PanelTheme.Background:PanelTheme.Surface;
   if(kind==PanelButtonKind.Primary)background=!Enabled?PanelTheme.Hover:pressed?PanelTheme.PrimaryPressed:hover?PanelTheme.PrimaryHover:PanelTheme.Primary;
   else if(kind==PanelButtonKind.Overlay)background=Color.FromArgb(hover||pressed?215:165,28,28,30);
   else if(kind==PanelButtonKind.Link)background=!Enabled?PanelTheme.Surface:hover||pressed?PanelTheme.LinkHover:PanelTheme.LinkBack;
   else if(active&&!nav)background=PanelTheme.Selection;
   else if(pressed)background=PanelTheme.Input;
   else if(hover&&Enabled)background=PanelTheme.Hover;
   else if(kind==PanelButtonKind.Command)background=PanelTheme.Header;
   e.Graphics.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
   var rect=new RectangleF(0.5F,0.5F,Math.Max(0,Width-1),Math.Max(0,Height-1));
   using(var path=RoundedPath(rect,4F))
   using(var brush=new SolidBrush(background))e.Graphics.FillPath(brush,path);
   if(Width<12||Height<6)return;
   if(kind==PanelButtonKind.Command||kind==PanelButtonKind.Primary||kind==PanelButtonKind.Overlay||kind==PanelButtonKind.Link){
    using(var path=RoundedPath(rect,4F))
    using(var pen=new Pen(kind==PanelButtonKind.Overlay?Color.FromArgb(90,255,255,255):kind==PanelButtonKind.Primary?background:kind==PanelButtonKind.Link&&(hover||pressed)&&Enabled?PanelTheme.Focus:PanelTheme.Border))e.Graphics.DrawPath(pen,path);
   }
   Color foreground=!Enabled?PanelTheme.Faint:kind==PanelButtonKind.Primary?PanelTheme.OnPrimary:kind==PanelButtonKind.Overlay?Color.FromArgb(242,242,240):kind==PanelButtonKind.Link?PanelTheme.Focus:nav?(active?PanelTheme.Ink:PanelTheme.Muted):active?PanelTheme.Ink:kind==PanelButtonKind.Filter||kind==PanelButtonKind.Tool?PanelTheme.Muted:PanelTheme.Ink;
   /* local.45：文字区少内缩（-4,-1），64×26 的颜色行
      pick 文字区 56×24，「选择…」放得下不触发裁剪。 */
   var bounds=Rectangle.Inflate(ClientRectangle,-4,-1);
   if(busy){
    /* 旋转弧 + 获取中…，按钮保持强调色底。 */
    int d=Math.Min(16,Math.Max(10,Height-14));
    var arc=new Rectangle(Math.Max(6,Width/2-52),Math.Max(0,(Height-d)/2),d,d);
    using(var pen=new Pen(foreground,2F)){pen.StartCap=System.Drawing.Drawing2D.LineCap.Round;pen.EndCap=System.Drawing.Drawing2D.LineCap.Round;e.Graphics.DrawArc(pen,arc,busyAngle,270);}
    bounds.X+=12;bounds.Width=Math.Max(0,bounds.Width-12);
    SmoothText.Draw(e.Graphics,"获取中…",Font,bounds,foreground,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix);
    return;
   }
   if(glyph!=PanelButtonGlyph.None&&Width>56){
    DrawGlyph(e.Graphics,glyph,new Rectangle(12,(Height-16)/2,16,16),foreground);
    bounds.X+=14;bounds.Width=Math.Max(0,bounds.Width-14);
   }
   /* 页签选中粗体 + 强调下划线（只压文字宽），未选中 Muted。 */
   Font drawFont=Font;
   if(nav&&active)drawFont=new Font(Font.FontFamily,Font.Size,FontStyle.Bold);
   try{SmoothText.Draw(e.Graphics,Text,drawFont,bounds,foreground,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);}
   finally{if(drawFont!=Font)drawFont.Dispose();}
   if(active&&nav){
    int textWidth=Math.Min(Width-12,TextRenderer.MeasureText(Text,Font).Width+8);
    using(var brush=new SolidBrush(PanelTheme.Focus))e.Graphics.FillRectangle(brush,Math.Max(0,(Width-textWidth)/2),Math.Max(0,Height-2),textWidth,2);
   }
   if(Focused&&ShowFocusCues){
    using(var path=RoundedPath(new RectangleF(2.5F,2.5F,Math.Max(0,Width-5),Math.Max(0,Height-5)),4F))
    using(var pen=new Pen(PanelTheme.Focus)){pen.DashStyle=System.Drawing.Drawing2D.DashStyle.Dot;e.Graphics.DrawPath(pen,path);}
   }
  }
  /* 指引图标（1.5px 线性）：文档=矩形+折角+两行字；
     外链=方框+右上箭头。颜色跟随按钮前景（强调色）。 */
  static void DrawGlyph(Graphics graphics,PanelButtonGlyph glyph,Rectangle box,Color ink){
   using(var pen=new Pen(ink,1.5F)){
    pen.StartCap=System.Drawing.Drawing2D.LineCap.Round;pen.EndCap=System.Drawing.Drawing2D.LineCap.Round;
    if(glyph==PanelButtonGlyph.Datasheet){
     int x=box.X+3,y=box.Y+1,w=box.Width-6,h=box.Height-2;
     graphics.DrawLines(pen,new[]{new Point(x,y),new Point(x+w-4,y),new Point(x+w,y+4),new Point(x+w,y+h),new Point(x,y+h),new Point(x,y)});
     graphics.DrawLines(pen,new[]{new Point(x+w-4,y),new Point(x+w-4,y+4),new Point(x+w,y+4)});
     graphics.DrawLine(pen,x+2,y+8,x+w-2,y+8);
     graphics.DrawLine(pen,x+2,y+11,x+w-4,y+11);
    }else{
     int x=box.X+1,y=box.Y+4,w=box.Width-5,h=box.Height-5;
     graphics.DrawLines(pen,new[]{new Point(x+w,y),new Point(x,y),new Point(x,y+h),new Point(x+w,y+h),new Point(x+w,y+4)});
     graphics.DrawLine(pen,box.X+7,box.Y+9,box.Right-1,box.Y+1);
     graphics.DrawLines(pen,new[]{new Point(box.Right-6,box.Y+1),new Point(box.Right-1,box.Y+1),new Point(box.Right-1,box.Y+6)});
    }
   }
  }
  protected override void OnMouseEnter(EventArgs e){hover=true;Invalidate();base.OnMouseEnter(e);}
  protected override void OnMouseLeave(EventArgs e){hover=false;pressed=false;Invalidate();base.OnMouseLeave(e);}
  protected override void OnMouseDown(MouseEventArgs e){if(e.Button==MouseButtons.Left&&Enabled){Focus();pressed=true;Invalidate();}base.OnMouseDown(e);}
  protected override void OnMouseUp(MouseEventArgs e){pressed=false;Invalidate();base.OnMouseUp(e);}
  protected override void OnGotFocus(EventArgs e){base.OnGotFocus(e);Invalidate();}
  protected override void OnLostFocus(EventArgs e){pressed=false;base.OnLostFocus(e);Invalidate();}
  protected override void OnEnabledChanged(EventArgs e){base.OnEnabledChanged(e);Invalidate();}
  protected override void OnTextChanged(EventArgs e){base.OnTextChanged(e);Invalidate();}
  protected override bool IsInputKey(Keys keyData){Keys key=keyData&Keys.KeyCode;return key==Keys.Space||key==Keys.Enter||key==Keys.Left||key==Keys.Right||base.IsInputKey(keyData);}
  protected override void OnKeyDown(KeyEventArgs e){
   if(Enabled&&(e.KeyCode==Keys.Space||e.KeyCode==Keys.Enter)){pressed=true;Invalidate();e.Handled=true;if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;pressed=false;OnClick(EventArgs.Empty);}}
   base.OnKeyDown(e);
  }
  protected override void OnKeyUp(KeyEventArgs e){if(e.KeyCode==Keys.Space&&pressed){pressed=false;Invalidate();if(Enabled)OnClick(EventArgs.Empty);e.Handled=true;}base.OnKeyUp(e);}
  protected override void OnClick(EventArgs e){if(Enabled&&!busy)base.OnClick(e);}
  protected override void Dispose(bool disposing){if(disposing)busyTimer.Dispose();base.Dispose(disposing);}
 }
 /* 通用分隔条（现版 InlineSearch.DragSplitter 的宿主子集）：
    命中区 8px 凹槽 + 中央三点抓手，Live 实时布局。delta
    增量拖动保留抓取偏移；pointer capture 保证拖出控件仍
    跟手，capture 丢失时提交 pending。双击复位、键盘步进
    （方向键 1%、Shift 5%）、Esc 取消恢复。百分比口径由
    宿主换算（PercentFromScreenPoint），像素下限与百分比
    上下限双钳制走 ClampPercent。松手才 Committed 持久化。
    拖动帧合并：MouseMove 时间戳节流（距上帧 >=16ms 同步
    flush，定时器补尾帧）；覆盖层在场时真实控件在覆盖层
    下布局/失效，帧末 DrawToBitmap 整块交换上屏；无覆盖
    层时 LockWindowUpdate 包住 Apply+失效、解锁后排队
    Update。松手/Esc/丢捕获同步 flush 终值。 */
 internal sealed class DragSplitter : Control {
  public bool Vertical=true;
  /* local.34 大抓手（20px 高分隔置 true）：点径 3/7、
     圆径 13/19；8px 分隔保持小抓手（点径 3/4.5、圆径<=7）。 */
  public bool LargeGrip;
  public float DefaultPercent=42F;
  public float KeyboardSign=-1F;
  public Func<float> CurrentPercent;
  public Func<Point,float> PercentFromScreenPoint;
  public Action<float> ApplyPercent;
  public Action<float> Committed;
  /* 受影响根（宿主指定）：flush 后只对这一棵子树原子上屏，
     不全树 Update。未指定时退到 Form 下的顶层控件。 */
  public Func<Control> RepaintRoot;
  /* local.44 快照覆盖区（宿主指定）：拖动期真实控件在
     覆盖层下实时布局+绘制，每帧 DrawToBitmap 整块交换，
     屏幕上只有完整帧；松手撤覆盖层露真实控件。含
     WebView2 的根截图为空白，宿主不应指定（GDI 回退
     预览分隔指定 grid）。未指定/验证不过走旧呈现。 */
  public Func<Control> OverlayRoot;
  DragSnapshotOverlay overlay;
  Bitmap overlayBitmap;
  int overlayFrames;double overlayCaptureMs;double overlayVerifyDiff=-1;
  Rectangle overlayRect;
  /* 任一分隔拖动中（帧呈现路径据此区分拖动帧/终帧）。 */
  internal static bool AnyDragging;
  bool hover,dragging;
  float startPercent,pendingPercent,startRawPercent,lastAppliedPercent=float.NaN;
  /* 帧节流时钟（local.35）：MouseMove 同步 flush 的时间戳口径，
     不靠 WM_TIMER 推进帧（见类注释）。 */
  internal const int FrameIntervalMs=16;
  static readonly System.Diagnostics.Stopwatch FrameClock=System.Diagnostics.Stopwatch.StartNew();
  long lastFlushMs=-FrameIntervalMs;
  readonly System.Windows.Forms.Timer frameTimer=new System.Windows.Forms.Timer{Interval=16};
  public DragSplitter(){
   SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw|ControlStyles.Selectable,true);
   /* Dock=Fill 必须在构造里设：TableLayoutPanel 格子里的控件
      默认 Dock=None 且 0 尺寸，分隔条看不见也拖不了（local.14）。 */
   Dock=DockStyle.Fill;Anchor=AnchorStyles.Top|AnchorStyles.Bottom|AnchorStyles.Left|AnchorStyles.Right;
   MinimumSize=new Size(8,8);
   TabStop=true;AccessibleRole=AccessibleRole.Separator;Margin=Padding.Empty;
   frameTimer.Tick+=delegate{frameTimer.Stop();if(dragging)UiGuard.Run("drag frame timer",delegate{FlushPending(false);});};
  }
  protected override void Dispose(bool disposing){
   if(disposing){EndOverlay();frameTimer.Dispose();}
   base.Dispose(disposing);
  }
  /* percent 为后侧（或宿主定义侧）占弹性池的百分比：
     先钳百分比范围，再按像素下限钳（池子太小放不下双下限时
     只用百分比范围，避免钳出反转区间）。 */
  internal static float ClampPercent(float percent,int poolPx,int minBeforePx,int minAfterPx,float minPercent,float maxPercent){
   if(float.IsNaN(percent)||float.IsInfinity(percent))percent=minPercent;
   percent=Math.Min(maxPercent,Math.Max(minPercent,percent));
   if(poolPx>0&&poolPx>=minBeforePx+minAfterPx){
    float low=100F*minAfterPx/poolPx;
    float high=100F*(poolPx-minBeforePx)/poolPx;
    if(low<=high)percent=Math.Min(high,Math.Max(low,percent));
   }
   return percent;
  }
  /* delta 增量（纯函数）：抓取点不在中心时偏移被起点原始值吸收。 */
  internal static float DeltaPercent(float startPercent,float startRawPercent,float currentRawPercent){
   return startPercent+(currentRawPercent-startRawPercent);
  }
  /* Apply 未变守卫（纯函数，Local34Tests 覆盖）：帧内 pending 与
     上次已应用值相同就不重复 Apply/重绘；终值 flush 传 force。 */
  internal static bool ShouldFlush(float pending,float lastApplied,bool force){
   return force||pending!=lastApplied;
  }
  /* 帧到期（纯函数，Local35Tests 覆盖）：距上帧 flush 满一个
     帧间隔就在当前 MouseMove 同步落地；未满只存 pending 等
     定时器补尾帧。时钟回绕/异常（now<last）按到期处理，
     宁可多 flush 一帧也不饿死拖动。 */
  internal static bool ShouldFlushNow(long nowMs,long lastFlushMs,int intervalMs){
   return nowMs<lastFlushMs||nowMs-lastFlushMs>=intervalMs;
  }
  float Current(){return CurrentPercent!=null?CurrentPercent():DefaultPercent;}
  /* 抓手三点几何（纯函数，Local17/32/34Tests 覆盖）：常态 3px
     弱色间距 7，悬停/拖动间距拉到 11 并转强调色；小抓手 hot
     点径 4.5（8px 分隔内淡色圆环可见，local.32），大抓手 hot
     点径 7（local.20，20px 预览条放得下）。命中区仍是整个分隔条。 */
  internal static RectangleF[] GripDots(bool vertical,int width,int height,bool hot){
   return GripDots(vertical,width,height,hot,false);
  }
  internal static RectangleF[] GripDots(bool vertical,int width,int height,bool hot,bool largeGrip){
   float diameter=hot?(largeGrip?7F:4.5F):3F,spacing=hot?11F:7F;
   var dots=new RectangleF[3];
   /* 方向按分隔：竖分隔竖排、横分隔横排（local.20 澄清）。 */
   for(int i=-1;i<=1;i++)
    dots[i+1]=vertical
     ?new RectangleF(width/2F-diameter/2F,height/2F+i*spacing-diameter/2F,diameter,diameter)
     :new RectangleF(width/2F+i*spacing-diameter/2F,height/2F-diameter/2F,diameter,diameter);
   return dots;
  }
  /* 中间淡色圆（纯函数，Local27/32/34Tests 覆盖）：直径 =
     点径 + pad*2（pad 常态 5 / hot 6），再钳到短边-1 以内画
     正圆居中，四周留内边距不裁边成压扁段。小抓手 8px 分隔内
     圆径<=7；大抓手 20px 预览条内圆径 13/19（local.20）。 */
  internal static RectangleF GripCircle(bool vertical,int width,int height,bool hot){
   return GripCircle(vertical,width,height,hot,false);
  }
  internal static RectangleF GripCircle(bool vertical,int width,int height,bool hot,bool largeGrip){
   var mid=GripDots(vertical,width,height,hot,largeGrip)[1];
   float pad=hot?6F:5F;
   float diameter=Math.Min(mid.Width+pad*2,Math.Min(width,height)-1F);
   if(diameter<0)diameter=0;
   return new RectangleF(width/2F-diameter/2F,height/2F-diameter/2F,diameter,diameter);
  }
  protected override void OnPaint(PaintEventArgs e){
   try{
    e.Graphics.FillRectangle(DrawCache.Brush(BackColor),ClientRectangle);
    bool hot=dragging||hover; /* 焦点不算 hot：拖完分隔条仍持焦，强调必须立即消失（local.18）。 */
    e.Graphics.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
    /* 中间淡色正圆（GripCircle 钳制），悬停/拖动转淡强调色；
       三点同步变大强调。 */
    var gripDots=GripDots(Vertical,Width,Height,hot,LargeGrip);
    var circle=GripCircle(Vertical,Width,Height,hot,LargeGrip);
    e.Graphics.FillEllipse(DrawCache.Brush(hot?Color.FromArgb(64,PanelTheme.Focus):PanelTheme.Hover),circle);
    var gripBrush=DrawCache.Brush(hot?PanelTheme.Focus:PanelTheme.Muted);
    foreach(var dot in gripDots)e.Graphics.FillEllipse(gripBrush,dot);
    if(Focused&&ShowFocusCues)using(var pen=new Pen(PanelTheme.Focus)){pen.DashStyle=System.Drawing.Drawing2D.DashStyle.Dot;e.Graphics.DrawRectangle(pen,0,0,Math.Max(0,Width-1),Math.Max(0,Height-1));}
   }catch(Exception error){DrawGuard.LogOnce("DragSplitter.Paint",error);}
  }
  protected override void OnMouseEnter(EventArgs e){hover=true;Cursor=Vertical?Cursors.SizeWE:Cursors.SizeNS;Invalidate();base.OnMouseEnter(e);}
  protected override void OnMouseLeave(EventArgs e){hover=false;Invalidate();base.OnMouseLeave(e);}
  protected override void OnMouseDown(MouseEventArgs e){
   base.OnMouseDown(e);
   if(e.Button!=MouseButtons.Left||!Enabled)return;
   Focus();dragging=true;AnyDragging=true;
   BeginOverlay(); /* local.44 先截静止帧验证再动布局 */
   startPercent=pendingPercent=lastAppliedPercent=Current();
   startRawPercent=PercentFromScreenPoint!=null?PercentFromScreenPoint(PointToScreen(e.Location)):startPercent;
   /* 首个 MouseMove 立即 flush（不等一帧），hot 抓手同步上屏。 */
   lastFlushMs=FrameClock.ElapsedMilliseconds-FrameIntervalMs;
   Capture=true;Invalidate();Update();
  }
  protected override void OnMouseMove(MouseEventArgs e){
   base.OnMouseMove(e);
   if(!dragging||PercentFromScreenPoint==null)return;
   /* 帧合并 + 时间戳节流（local.35）：只存最新 pending；距上帧
      满 16ms 就在本次 MouseMove 同步 flush 落地（WM_TIMER 在
      连续移动时被饿死、只靠它会跳帧拖影），未满帧只启动
      定时器补最后一帧。MouseMove 再密也至多一帧一布局。 */
   float raw=PercentFromScreenPoint(PointToScreen(e.Location));
   pendingPercent=DeltaPercent(startPercent,startRawPercent,raw);
   if(ShouldFlushNow(FrameClock.ElapsedMilliseconds,lastFlushMs,FrameIntervalMs))
    FlushPending(false);
   else if(!frameTimer.Enabled)frameTimer.Start();
  }
  /* 一帧落地：Apply 布局→受影响根失效/呈现→覆盖层整块
     交换。未变守卫挡掉同值重复帧；force 用于终值/Esc/
     键盘/双击。16ms 时间戳节流不变，实时布局不丢，
     不用 WS_EX_COMPOSITED。 */
  void FlushPending(bool force){
   // Drag apply/repaint runs from mouse handlers and the frame timer;
   // contain any throw here so it cannot escape into AD's dialog.
   UiGuard.Run("drag flush",delegate{FlushPendingCore(force);});
  }
  void FlushPendingCore(bool force){
   frameTimer.Stop();
   lastFlushMs=FrameClock.ElapsedMilliseconds;
   if(ApplyPercent==null||!ShouldFlush(pendingPercent,lastAppliedPercent,force))return;
   lastAppliedPercent=pendingPercent;
   /* local.44 覆盖层在场：真实控件在覆盖层下布局+失效，
      逐控件 Update 是纯浪费且逐块上屏正是涂抹来源；呈现
      动作排队后丢弃，帧末截图整块交换。无覆盖层时
      local.40：LockWindowUpdate 冻结受影响根，Apply+失效
      在锁内完成，解锁后按原序执行排队 Update；锁失败
      退回同步帧序。try/finally 保证异常也解锁。 */
   bool overlayActive=AnyDragging&&overlay!=null&&!overlay.IsDisposed;
   Control lockRoot=null;
   if(AtomicDrag.Enabled&&AnyDragging&&!overlayActive){
    lockRoot=AffectedRoot();
    if(!AtomicDrag.ShouldLock(true,true,lockRoot!=null&&lockRoot.IsHandleCreated))
     lockRoot=null;
   }
   var deferred=overlayActive||lockRoot!=null?new List<Action>():null;
   bool locked=false;
   try{
    locked=lockRoot!=null&&AtomicDrag.TryLock(lockRoot);
    if(!locked&&!overlayActive)deferred=null; /* 锁失败：同步呈现 */
    ApplyPercent(pendingPercent);
    RepaintFrame(deferred);
   }finally{
    if(locked)AtomicDrag.Unlock();
    if(deferred!=null&&!overlayActive)foreach(var present in deferred){
     try{present();}catch(Exception error){DrawGuard.LogOnce("AtomicDrag.Present",error);}
    }
   }
   /* local.44：真实控件已布局，截图整块交换覆盖层。 */
   RefreshOverlay();
  }
  /* 受影响根原子上屏（宿主简化版）：递归收集可见子树
     （跳过 WebView2 子树，Chromium 自行合成），全量
     Invalidate 后逆前序逐控件 Update（后代先于祖先，
     父背景被子窗口裁剪只填露边），抓手自身最后。
     deferred 非空时 Update 排队（锁定期/覆盖期，见
     FlushPendingCore）。 */
  void RepaintFrame(){RepaintFrame(null);}
  void RepaintFrame(List<Action> deferred){
   var root=AffectedRoot();
   if(root==null||root.IsDisposed)return;
   var controls=new List<Control>();
   CollectRepaint(root,controls);
   if(controls.Remove(this))controls.Add(this); /* 抓手最后呈现 */
   for(int i=0;i<controls.Count;i++)
    if(!controls[i].IsDisposed)controls[i].Invalidate(false);
   Action update=delegate{
    for(int i=controls.Count-1;i>=0;i--){
     var control=controls[i];
     if(!control.IsDisposed&&control.IsHandleCreated)control.Update();
    }
   };
   if(deferred!=null)deferred.Add(update);else update();
  }
  static void CollectRepaint(Control control,List<Control> into){
   if(control==null||control.IsDisposed||!control.Visible)return;
   if(IsWebViewTypeName(control.GetType().FullName))return;
   into.Add(control);
   foreach(Control child in control.Controls)CollectRepaint(child,into);
  }
  Control OverlayAreaRoot(){
   if(OverlayRoot==null)return null;
   try{
    var root=OverlayRoot();
    return root!=null&&!root.IsDisposed&&root.Visible
     &&root.Width>0&&root.Height>0?root:null;
   }catch(Exception){return null;}
  }
  Bitmap CaptureOverlay(Control root){
   var bitmap=new Bitmap(root.Width,root.Height,
    System.Drawing.Imaging.PixelFormat.Format32bppArgb);
   root.DrawToBitmap(bitmap,new Rectangle(0,0,root.Width,root.Height));
   return bitmap;
  }
  /* 截图正确性比对：拖动开始静止状态截两帧比对——第一帧
     未先 Update、第二帧全树 Update 后截，采样差异超阈值
     说明截图依赖先画，本次拖动禁用覆盖层回退旧呈现；
     拖动第 3 帧加中间态同法验证（见 RefreshOverlay，
     只验一次不拖帧成本）。阈值留 1% 不再收紧：
     光标闪烁/悬停等小面积合法变化不误禁用覆盖层。
     差异记 UserLog，实机可回看。 */
  internal static bool OverlayCaptureAcceptable(double diff){
   return diff<=0.01;
  }
  internal static double BitmapDiffRatio(Bitmap a,Bitmap b){
   if(a==null||b==null||a.Width!=b.Width||a.Height!=b.Height)return 1;
   int sampled=0,different=0;
   for(int y=0;y<a.Height;y+=4)for(int x=0;x<a.Width;x+=4){
    sampled++;
    var pa=a.GetPixel(x,y);var pb=b.GetPixel(x,y);
    if(Math.Abs(pa.R-pb.R)>8||Math.Abs(pa.G-pb.G)>8
     ||Math.Abs(pa.B-pb.B)>8)different++;
   }
   return sampled>0?(double)different/sampled:1;
  }
  void BeginOverlay(){
   EndOverlay();
   overlayFrames=0;overlayCaptureMs=0;overlayVerifyDiff=-1;
   var root=OverlayAreaRoot();
   if(root==null)return;
   try{
    var host=TopmostRoot();
    if(host==null||host==root)return;
    var watch=System.Diagnostics.Stopwatch.StartNew();
    var first=CaptureOverlay(root);
    root.Invalidate(true);root.Update();
    var second=CaptureOverlay(root);
    overlayCaptureMs+=watch.Elapsed.TotalMilliseconds;
    overlayVerifyDiff=BitmapDiffRatio(first,second);
    first.Dispose();
    if(!OverlayCaptureAcceptable(overlayVerifyDiff)){
     second.Dispose();
     UserLog.Write("Drag overlay disabled: capture depends on prior paint, diff="
      +overlayVerifyDiff.ToString("0.000"));
     return; /* 回退旧呈现（锁+排队 Update） */
    }
    overlayCaptureMs=0; /* 验证双截不计入帧均值 */
    overlayBitmap=second;
    overlay=new DragSnapshotOverlay{Image=overlayBitmap};
    /* 覆盖层 bounds 拖动开始定死受影响区、帧内不改
       （外部三问）：每帧跟 root 改 bounds 会让 DWM 在
       Apply 后合成新几何而覆盖层旧 bounds 露半成品；
       截图 rect 与 bounds 同一矩形（root 客户区经屏幕
       换算到 host），不靠 BorderStyle=None 相等。 */
    overlayRect=host.RectangleToClient(
     root.RectangleToScreen(root.ClientRectangle));
    overlay.Bounds=overlayRect;
    host.Controls.Add(overlay);
    overlay.BringToFront();
    overlay.Invalidate();overlay.Update();
   }catch(Exception error){
    DrawGuard.LogOnce("DragOverlay.Begin",error);
    EndOverlay(); /* 截图失败回退旧呈现，不阻塞拖动 */
   }
  }
  void RefreshOverlay(){
   if(overlay==null||overlay.IsDisposed)return;
   var root=OverlayAreaRoot();
   if(root==null){EndOverlay();return;}
   try{
    var host=overlay.Parent;
    if(host==null){EndOverlay();return;}
    var current=host.RectangleToClient(
     root.RectangleToScreen(root.ClientRectangle));
    if(current!=overlayRect){EndOverlay();return;}
    /* 帧内只换图不改 bounds；先 Update 上屏再 Dispose
       旧图（顺序保留）。 */
    var watch=System.Diagnostics.Stopwatch.StartNew();
    var next=CaptureOverlay(root);
    overlayCaptureMs+=watch.Elapsed.TotalMilliseconds;
    overlayFrames++;
    /* local.48 中间态验证（只第 3 帧一次）：布局已
       变的拖动帧同法双截比对，截图依赖先画则本帧
       换用 Update 后截的图、随后撤覆盖层回退旧
       呈现，不带病拖完整段。 */
    bool midVerifyFailed=false;
    if(overlayFrames==3){
     root.Invalidate(true);root.Update();
     var verify=CaptureOverlay(root);
     double midDiff=BitmapDiffRatio(next,verify);
     UserLog.Write("Drag overlay mid_diff="
      +midDiff.ToString("0.000"));
     if(OverlayCaptureAcceptable(midDiff))verify.Dispose();
     else{next.Dispose();next=verify;midVerifyFailed=true;}
    }
    var previous=overlayBitmap;
    overlayBitmap=next;overlay.Image=next;
    overlay.Invalidate();overlay.Update();
    if(previous!=null)previous.Dispose();
    if(midVerifyFailed){
     UserLog.Write("Drag overlay disabled mid-drag: "
      +"capture depends on prior paint");
     EndOverlay();
    }
   }catch(Exception error){
    DrawGuard.LogOnce("DragOverlay.Refresh",error);
    EndOverlay();
   }
  }
  void EndOverlay(){
   int frames=overlayFrames;overlayFrames=0;
   var lastBitmap=overlayBitmap;
   if(overlay!=null&&frames>0)
    UserLog.Write("Drag overlay frames="+frames
     +" capture_avg_ms="+(overlayCaptureMs/Math.Max(1,frames)).ToString("0.0")
     +" verify_diff="+overlayVerifyDiff.ToString("0.000"));
   /* 松手画面比对：撤覆盖层后真实控件 Update，再
      CopyFromScreen 与最后一帧快照比对，差值记日志。 */
   bool compare=overlay!=null&&frames>0&&lastBitmap!=null;
   if(overlay!=null){
    try{
     if(overlay.Parent!=null)overlay.Parent.Controls.Remove(overlay);
     overlay.Dispose();
    }catch(Exception){}
    overlay=null;
   }
   if(compare){
    try{
     var root=OverlayAreaRoot();
     if(root!=null&&root.Width==lastBitmap.Width&&root.Height==lastBitmap.Height){
      root.Update();
      using(var screen=new Bitmap(root.Width,root.Height))
      using(var graphics=Graphics.FromImage(screen)){
       graphics.CopyFromScreen(root.PointToScreen(Point.Empty),
        Point.Empty,new Size(root.Width,root.Height));
       UserLog.Write("Drag overlay release_diff="
        +BitmapDiffRatio(lastBitmap,screen).ToString("0.000"));
      }
     }
    }catch(Exception error){DrawGuard.LogOnce("DragOverlay.ReleaseCompare",error);}
   }
   if(overlayBitmap!=null){overlayBitmap.Dispose();overlayBitmap=null;}
  }
  Control AffectedRoot(){
   Control root=null;
   if(RepaintRoot!=null){try{root=RepaintRoot();}catch(Exception){root=null;}}
   return root!=null&&!root.IsDisposed?root:TopmostRoot();
  }
  Control TopmostRoot(){
   Control root=this;
   while(root.Parent!=null&&!(root.Parent is Form))root=root.Parent;
   return root;
  }
  /* WebView2 识别（纯函数）：晚绑定无编译期引用，按类型全名认；
     WebPreviewPane/PreviewPane 容器本身不排除，只排除真正的
     Microsoft.Web.WebView2.WinForms.WebView2 子树。 */
  internal static bool IsWebViewTypeName(string fullName){
   return fullName!=null&&fullName.IndexOf("WebView2",StringComparison.Ordinal)>=0;
  }
  void CommitDrag(){
   if(!dragging)return;
   dragging=false;
   /* 外部审核：EndOverlay 必须 finally 兜底，RepaintFrame
      抛错也不能残留覆盖层冻住画面。终帧同步上屏保留：
      FlushPending 终值截图交换后，RepaintFrame 全量画
      真实控件，再撤覆盖层。 */
   try{
    try{FlushPending(true);} /* 同步 flush 终值，不等下一帧 */
    finally{AnyDragging=false;} /* Apply 抛错也不能把全局拖动标志留住 */
    Invalidate();
    if(Committed!=null)Committed(pendingPercent);
    RepaintFrame(); /* 终帧全量画真实控件，再撤覆盖层 */
   }finally{EndOverlay();}
  }
  protected override void OnMouseUp(MouseEventArgs e){
   base.OnMouseUp(e);
   if(e.Button!=MouseButtons.Left)return;
   bool wasDragging=dragging;
   hover=ClientRectangle.Contains(e.Location);
   /* 终值以松手点为准，不用上一帧 Move 的 pending。 */
   if(dragging&&PercentFromScreenPoint!=null)
    pendingPercent=DeltaPercent(startPercent,startRawPercent,PercentFromScreenPoint(PointToScreen(e.Location)));
   CommitDrag();
   if(wasDragging)Capture=false;
   Invalidate();if(IsHandleCreated)Update();
  }
  /* capture 被系统/宿主夺走（Alt-Tab、弹窗）时提交 pending，
     不丢用户已拖到的位置，也不留半截状态。 */
  protected override void OnMouseCaptureChanged(EventArgs e){
   base.OnMouseCaptureChanged(e);
   if(dragging&&!Capture)CommitDrag();
  }
  protected override void OnDoubleClick(EventArgs e){
   base.OnDoubleClick(e);
   if(!Enabled)return;
   pendingPercent=DefaultPercent;
   FlushPending(true);
   if(Committed!=null)Committed(pendingPercent);
  }
  protected override bool IsInputKey(Keys keyData){
   Keys key=keyData&Keys.KeyCode;
   return key==Keys.Left||key==Keys.Right||key==Keys.Up||key==Keys.Down||key==Keys.Escape||base.IsInputKey(keyData);
  }
  protected override void OnKeyDown(KeyEventArgs e){
   if(e.KeyCode==Keys.Escape&&dragging){
    dragging=false;pendingPercent=startPercent;
    try{
     try{FlushPending(true);} /* 同步恢复起点，不等下一帧 */
     finally{AnyDragging=false;}
     Invalidate();
     Capture=false;
     RepaintFrame();
    }finally{EndOverlay();}
    e.Handled=true;e.SuppressKeyPress=true;base.OnKeyDown(e);return;
   }
   float direction=0F;
   if(Vertical&&(e.KeyCode==Keys.Left||e.KeyCode==Keys.Right))direction=e.KeyCode==Keys.Right?1F:-1F;
   if(!Vertical&&(e.KeyCode==Keys.Up||e.KeyCode==Keys.Down))direction=e.KeyCode==Keys.Down?1F:-1F;
   if(direction!=0F&&Enabled){
    float step=(e.Shift?5F:1F)*direction*KeyboardSign;
    pendingPercent=Current()+step;
    /* 键盘步进同样走宿主钳制：宿主在 ApplyPercent 里钳制并回写。 */
    FlushPending(true);
    if(Committed!=null)Committed(Current());
    e.Handled=true;e.SuppressKeyPress=true;
   }
   base.OnKeyDown(e);
  }
  protected override void OnGotFocus(EventArgs e){base.OnGotFocus(e);Invalidate();}
  protected override void OnLostFocus(EventArgs e){base.OnLostFocus(e);Invalidate();}
 }
}
