using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace LibrarySearch {
 /* 深灰/浅灰主题（local.13 石墨定版）：背景 #1E1E20、淡香槟黄
    强调 #E6D29B 做标记线（选中条/页签下划线/焦点/分隔悬停）
    与主按钮底色；浅灰背景 #F4F4F1、强调深一档 #B08D4F 保对比。
    背景色与强调色独立自定义（多预设保留），其余语义色全部派生。 */
 public sealed class UiTheme {
  public string Background {get;set;}
  public string Accent {get;set;}
  public string Preset {get;set;}

  public const string DefaultAccent="#E6D29B";
  public const string DefaultBackground="#1E1E20";
  public const string LightBackground="#F4F4F1",LightAccent="#B08D4F";
  public UiTheme(){Background=DefaultBackground;Accent=DefaultAccent;Preset="深灰";}

  static readonly Regex HexPattern=new Regex("^#[0-9a-fA-F]{6}$",RegexOptions.Compiled);

  public static readonly Dictionary<string,string[]> Presets=new Dictionary<string,string[]>(StringComparer.OrdinalIgnoreCase){
   {"深灰",new[]{DefaultBackground,DefaultAccent}},
   {"浅灰",new[]{LightBackground,LightAccent}}
  };

  /* local.10 及以前的预设名：旧配置读到时映射到深灰/浅灰，不崩、不保留蓝/青强调色。 */
  static readonly Dictionary<string,string> LegacyPresets=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase){
   {"Graphite","深灰"},{"Midnight","深灰"},{"Warm Dark","深灰"},{"OLED Black","深灰"},{"Light","浅灰"}
  };

  public static string[] PresetNames(){return new[]{"深灰","浅灰"};}

  public static string CanonicalPreset(string name){
   if(string.IsNullOrWhiteSpace(name))return null;
   string mapped;
   if(Presets.ContainsKey(name.Trim()))return name.Trim();
   if(LegacyPresets.TryGetValue(name.Trim(),out mapped))return mapped;
   return null;
  }

  public static UiTheme FromPreset(string name){
   string canonical=CanonicalPreset(name);string[] pair;
   if(canonical!=null&&Presets.TryGetValue(canonical,out pair))return new UiTheme{Background=pair[0],Accent=pair[1],Preset=canonical};
   return new UiTheme();
  }

  /* 校验并规范化：非法颜色回落默认预设，不抛异常，避免旧配置把面板打不开。 */
  public static UiTheme Effective(UiTheme source){
   if(source==null)return new UiTheme();
   /* 旧预设名直接换成新预设的整套颜色：旧的蓝/青/橙强调色不再带进来。 */
   string canonical=CanonicalPreset(source.Preset);
   if(canonical!=null&&!Presets.ContainsKey(source.Preset.Trim()))return FromPreset(canonical);
   string background=Normalize(source.Background),accent=Normalize(source.Accent);
   if(background==null)background=Presets["深灰"][0];
   if(accent==null)accent=Presets["深灰"][1];
   /* 旧默认整对迁移到 local.13 石墨定版：深灰旧对（local.11 白强调
      #1C1C1E+#F2F2F0、local.12 淡黄 #1C1C1E+#F5E0A8）与浅灰旧对
      （#F5F5F4+#1C1C1E）；只改过任一色的自定义组合不动。 */
   if(background=="#1C1C1E"&&(accent=="#F2F2F0"||accent=="#F5E0A8")){background=DefaultBackground;accent=DefaultAccent;}
   else if(background=="#F5F5F4"&&accent=="#1C1C1E"){background=LightBackground;accent=LightAccent;}
   string preset=canonical??MatchPreset(background,accent);
   return new UiTheme{Background=background,Accent=accent,Preset=preset};
  }

  static string MatchPreset(string background,string accent){
   foreach(var entry in Presets)
    if(string.Equals(entry.Value[0],background,StringComparison.OrdinalIgnoreCase)&&
       string.Equals(entry.Value[1],accent,StringComparison.OrdinalIgnoreCase))return entry.Key;
   return "自定义";
  }

  static string Normalize(string value){
   if(string.IsNullOrWhiteSpace(value))return null;
   string trimmed=value.Trim();
   if(!HexPattern.IsMatch(trimmed))return null;
   return trimmed.ToUpperInvariant();
  }
 }

 /* 一套派生出来的语义色。宿主层 PanelTheme 持有当前实例。 */
 public sealed class ThemePalette {
  public Color Background,Surface,SurfaceSecondary,SurfaceHover,Header,Border,RowLine,Card;
  public Color PrimaryBackground,PrimaryHover,PrimaryPressed,PrimaryForeground;
  public Color TextPrimary,TextSecondary,TextTertiary;
  public Color Accent,AccentHover,AccentSelected,OnAccent;
  public Color Error,Warning;
  public Color ScrollThumb,ScrollThumbHover;
  public Color LinkBackground,LinkHover;

  static readonly Color White=Color.FromArgb(255,255,255),Black=Color.FromArgb(0,0,0);

  static bool TryParse(string hex,out Color color){
   color=Color.Empty;
   if(string.IsNullOrWhiteSpace(hex))return false;
   string text=hex.Trim();
   if(text.Length==7&&text[0]=='#')text=text.Substring(1);
   if(text.Length!=6)return false;
   int value;
   if(!int.TryParse(text,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out value))return false;
   color=Color.FromArgb((value>>16)&255,(value>>8)&255,value&255);
   return true;
  }

  static Color Mix(Color a,Color b,double t){
   return Color.FromArgb(
    (int)Math.Round(a.R+(b.R-a.R)*t),
    (int)Math.Round(a.G+(b.G-a.G)*t),
    (int)Math.Round(a.B+(b.B-a.B)*t));
  }

  static double ChannelLuminance(int v){
   double s=v/255.0;
   return s<=0.03928?s/12.92:Math.Pow((s+0.055)/1.055,2.4);
  }

  public static double RelativeLuminance(Color c){
   return 0.2126*ChannelLuminance(c.R)+0.7152*ChannelLuminance(c.G)+0.0722*ChannelLuminance(c.B);
  }

  public static double ContrastRatio(Color a,Color b){
   double la=RelativeLuminance(a),lb=RelativeLuminance(b);
   return (Math.Max(la,lb)+0.05)/(Math.Min(la,lb)+0.05);
  }

  /* 石墨派生（local.13 定版数值）：深灰 背景 #1E1E20 / 面板 #242426 /
     抬升 #2A2A2C / 悬停 #2F2F31 / 边框 #333335 / 行线 #2A2A2C /
     主文字 #ECECE8 / 次 #A3A3A0 / 弱 #737370 / 选中底 #2C2C2E；
     浅灰 背景 #F4F4F1 / 面板 #FAFAF8 / 抬升白 / 悬停 #EFEFEC /
     边框 #DDDCD6 / 行线 #E7E6E0 / 主文字 #262624 / 选中底 #EFE9D8。
     明度分层：面板比背景亮一档、抬升再亮一档，边框极细低对比，
     行线弱于边框。主按钮 = 强调色（淡香槟黄底深字，深浅一致），
     悬停向白混 0.10、按下向黑混 0.12。 */
  public static ThemePalette Derive(string backgroundHex,string accentHex){
   Color background,accent;
   if(!TryParse(backgroundHex,out background))TryParse(UiTheme.Presets["深灰"][0],out background);
   if(!TryParse(accentHex,out accent))TryParse(UiTheme.Presets["深灰"][1],out accent);
   bool dark=RelativeLuminance(background)<0.35;
   Color pole=dark?White:Black;
   var palette=new ThemePalette();
   palette.Background=background;
   palette.Surface=dark?Mix(background,pole,0.027):Mix(background,White,0.55);
   palette.SurfaceSecondary=dark?Mix(background,pole,0.053):White;
   palette.SurfaceHover=dark?Mix(background,pole,0.076):Mix(background,pole,0.02);
   palette.Header=dark?Mix(background,pole,0.04):Mix(background,pole,0.015);
   palette.Border=dark?Mix(background,pole,0.093):Mix(background,pole,0.09);
   palette.RowLine=dark?Mix(background,pole,0.053):Mix(background,pole,0.055);
   /* 设置页分组卡片（效果图 .group）：比页面背景亮一层，
      深 #262628 / 浅纯白，与行线边框一起分层。 */
   palette.Card=dark?Mix(background,White,0.04):White;
   palette.TextPrimary=dark?Mix(background,White,0.916):Mix(background,Black,0.89);
   palette.TextSecondary=Mix(palette.TextPrimary,background,dark?0.354:0.29);
   palette.TextTertiary=Mix(palette.TextPrimary,background,dark?0.587:0.534);
   palette.Accent=accent;
   palette.AccentHover=Mix(accent,background,0.15);
   /* 选中底只是微妙明度变化（深 #2C2C2E 中性、浅 #EFE9D8 暖 tint），
      识别靠左侧 2px 强调线，不整行亮黄。 */
   palette.AccentSelected=dark?Mix(background,pole,0.062):Mix(background,accent,0.14);
   palette.OnAccent=ContrastRatio(accent,Black)>=ContrastRatio(accent,White)?Color.FromArgb(30,30,32):Color.FromArgb(236,236,232);
   /* 主按钮 = 强调色（local.14）：淡香槟黄底 + OnAccent 深字，
      深浅一致；悬停向白混 0.10、按下向黑混 0.12。 */
   palette.PrimaryBackground=accent;
   palette.PrimaryForeground=palette.OnAccent;
   palette.PrimaryHover=Mix(accent,White,0.10);
   palette.PrimaryPressed=Mix(accent,Black,0.12);
   palette.Error=dark?Color.FromArgb(217,138,126):Color.FromArgb(176,58,46);
   /* 警告色改橙棕，与淡黄强调色拉开，避免警告与选中/主按钮混淆。 */
   palette.Warning=dark?Color.FromArgb(224,138,76):Color.FromArgb(179,92,20);
   /* 默认预设精确色值（公式通道舍入差 1-4，定版数值优先）；
      自定义背景仍走上面的明度公式。 */
   if(background==Color.FromArgb(30,30,32)){
    palette.Surface=Color.FromArgb(36,36,38);palette.SurfaceSecondary=Color.FromArgb(42,42,44);
    palette.SurfaceHover=Color.FromArgb(47,47,49);palette.Border=Color.FromArgb(51,51,53);
    palette.RowLine=Color.FromArgb(42,42,44);palette.Card=Color.FromArgb(38,38,40);
    palette.TextPrimary=Color.FromArgb(236,236,232);
    palette.TextSecondary=Color.FromArgb(163,163,160);palette.TextTertiary=Color.FromArgb(115,115,112);
    palette.AccentSelected=Color.FromArgb(44,44,46);
   }else if(background==Color.FromArgb(244,244,241)){
    palette.Surface=Color.FromArgb(250,250,248);palette.SurfaceSecondary=White;
    palette.SurfaceHover=Color.FromArgb(239,239,236);palette.Border=Color.FromArgb(221,220,214);
    palette.RowLine=Color.FromArgb(231,230,224);palette.TextPrimary=Color.FromArgb(38,38,36);
    palette.TextSecondary=Color.FromArgb(98,98,94);palette.TextTertiary=Color.FromArgb(148,148,143);
   }
   /* 链接块淡底：强调色向背景混淡（数据手册/立创商城两块），
      文字与图标走强调色本身。 */
   palette.LinkBackground=Mix(accent,background,dark?0.84:0.88);
   palette.LinkHover=Mix(accent,background,dark?0.74:0.80);
   palette.ScrollThumb=Mix(background,pole,dark?0.24:0.26);
   palette.ScrollThumbHover=Mix(background,pole,dark?0.36:0.38);
   return palette;
  }

  public static ThemePalette Derive(UiTheme theme){return Derive(theme==null?null:theme.Background,theme==null?null:theme.Accent);}
 }

 /* 宿主层主题入口。原先是编译期常量，现在改为可运行时切换：
    OwnerDraw 控件在绘制时读属性，切换后自动跟着变；
    构造期就把颜色存进控件的，用 Retexture 按「旧色 → 新色」映射回去。 */
 internal static class PanelTheme {
  static ThemePalette current=ThemePalette.Derive(UiTheme.FromPreset("深灰"));

  public static ThemePalette Current {get{return current;}}
  public static Color Surface {get{return current.Surface;}}
  public static Color Input {get{return current.SurfaceSecondary;}}
  public static Color Header {get{return current.Header;}}
  public static Color Border {get{return current.Border;}}
  public static Color Background {get{return current.Background;}}
  public static Color Ink {get{return current.TextPrimary;}}
  public static Color Muted {get{return current.TextSecondary;}}
  public static Color Faint {get{return current.TextTertiary;}}
  public static Color OnAccent {get{return current.OnAccent;}}
  public static bool IsDark {get{return ThemePalette.RelativeLuminance(current.Background)<0.35;}}
  public static Color Selection {get{return current.AccentSelected;}}
  public static Color Hover {get{return current.SurfaceHover;}}
  public static Color Focus {get{return current.Accent;}}
  public static Color AccentHover {get{return current.AccentHover;}}
  public static Color Error {get{return current.Error;}}
  public static Color Warning {get{return current.Warning;}}
  public static Color ScrollThumb {get{return current.ScrollThumb;}}
  public static Color ScrollThumbHover {get{return current.ScrollThumbHover;}}
  public static Color LinkBack {get{return current.LinkBackground;}}
  public static Color LinkHover {get{return current.LinkHover;}}
  public static Color RowLine {get{return current.RowLine;}}
  public static Color Card {get{return current.Card;}}
  public static Color Primary {get{return current.PrimaryBackground;}}
  public static Color PrimaryHover {get{return current.PrimaryHover;}}
  public static Color PrimaryPressed {get{return current.PrimaryPressed;}}
  public static Color OnPrimary {get{return current.PrimaryForeground;}}

  public static void Apply(ThemePalette palette){current=palette??ThemePalette.Derive(UiTheme.FromPreset("深灰"));}

  /* 白块根因：原生控件（ListView/TextBox/ComboBox/RichTextBox/NumericUpDown/
     CheckBox/LinkLabel 等）默认是系统白底/蓝字，不写 BackColor 就不跟主题；
     只映射「旧调色板色」的旧 Retexture 碰不到这些系统色，切换主题也漏。
     StyleTree 因此做三件事：旧色映射到新色、系统默认色按控件类型落到主题色、
     原生滚动条/下拉走 Windows 深色主题。Tag="keep-color" 的控件
     （颜色样块、符号外观预览）保留自身颜色。 */
  public const string KeepColorTag="keep-color";
  [DllImport("uxtheme.dll",CharSet=CharSet.Unicode)]
  static extern int SetWindowTheme(IntPtr window,string subAppName,string subIdList);

  public static void Retexture(Control root,ThemePalette before){StyleTree(root,before);}

  public static void StyleTree(Control root){StyleTree(root,current);}

  public static void StyleTree(Control root,ThemePalette before){
   if(root==null)return;
   var back=new Dictionary<Color,Color>();
   var fore=new Dictionary<Color,Color>();
   if(before!=null){
    back[before.Background]=current.Background;back[before.Surface]=current.Surface;
    back[before.SurfaceSecondary]=current.SurfaceSecondary;back[before.SurfaceHover]=current.SurfaceHover;
    back[before.Header]=current.Header;back[before.Border]=current.Border;
    back[before.RowLine]=current.RowLine;back[before.Card]=current.Card;back[before.PrimaryBackground]=current.PrimaryBackground;
    back[before.AccentSelected]=current.AccentSelected;back[before.Accent]=current.Accent;
    back[before.LinkBackground]=current.LinkBackground;back[before.LinkHover]=current.LinkHover; /* local.20 Designator 框黑根因：LinkBack 未映射 */
    fore[before.TextPrimary]=current.TextPrimary;fore[before.TextSecondary]=current.TextSecondary;
    fore[before.TextTertiary]=current.TextTertiary;
    fore[before.Accent]=current.Accent;fore[before.Error]=current.Error;fore[before.Warning]=current.Warning;
   }
   StyleControl(root,back,fore,current.Surface);
  }

  static bool IsSystemDefault(Color color){
   return color.IsEmpty||color==Color.Transparent||
    color==SystemColors.Window||color==SystemColors.Control||color==SystemColors.ControlLight||
    color==SystemColors.ControlLightLight||color==SystemColors.ButtonFace||color==SystemColors.Info;
  }
  static bool IsSystemText(Color color){
   return color.IsEmpty||color==SystemColors.WindowText||color==SystemColors.ControlText||
    color==SystemColors.GrayText||color==SystemColors.HotTrack||color==SystemColors.HighlightText;
  }
  static bool IsInputLike(Control control){
   return control is TextBoxBase||control is ComboBox||control is ListView||control is TreeView||
    control is NumericUpDown||control is ListBox||control is CheckedListBox;
  }

  static void StyleControl(Control control,Dictionary<Color,Color> back,Dictionary<Color,Color> fore,Color parentBack){
   if(control==null||control.IsDisposed)return;
   bool keep=string.Equals(control.Tag as string,KeepColorTag,StringComparison.Ordinal);
   Color mapped;
   if(!keep){
    /* local.45：同色不赋值。构建后 StyleTree 整树跑，
       每控件无条件赋 Back/Fore 会逐个 Invalidate，
       外观分区约180控件首绘前先攒一轮失效。 */
    if(back.TryGetValue(control.BackColor,out mapped)){
     if(control.BackColor!=mapped)control.BackColor=mapped;
    }else if(IsSystemDefault(control.BackColor)){
     Color next=IsInputLike(control)?current.SurfaceSecondary:parentBack;
     if(control.BackColor!=next)control.BackColor=next;
    }
    if(fore.TryGetValue(control.ForeColor,out mapped)){
     if(control.ForeColor!=mapped)control.ForeColor=mapped;
    }else if(IsSystemText(control.ForeColor)
     &&control.ForeColor!=current.TextPrimary)
     control.ForeColor=current.TextPrimary;
    var link=control as LinkLabel;
    if(link!=null){
     link.LinkColor=current.TextPrimary;link.ActiveLinkColor=current.TextPrimary;
     link.VisitedLinkColor=current.TextSecondary;link.DisabledLinkColor=current.TextTertiary;
     link.LinkBehavior=LinkBehavior.AlwaysUnderline;
    }
    var combo=control as ComboBox;
    if(combo!=null){
     combo.FlatStyle=FlatStyle.Flat;combo.BackColor=current.SurfaceSecondary;combo.ForeColor=current.TextPrimary;
     StyleComboItems(combo);
    }
    var button=control as Button;
    if(button!=null){
     button.FlatStyle=FlatStyle.Flat;button.UseVisualStyleBackColor=false;
     button.BackColor=current.Header;button.ForeColor=current.TextPrimary;
     button.FlatAppearance.BorderColor=current.Border;
     button.FlatAppearance.MouseOverBackColor=current.SurfaceHover;
     button.FlatAppearance.MouseDownBackColor=current.SurfaceSecondary;
    }
    var check=control as CheckBox;
    if(check!=null){check.FlatStyle=FlatStyle.Flat;check.UseVisualStyleBackColor=false;check.BackColor=parentBack;check.ForeColor=current.TextPrimary;check.FlatAppearance.BorderColor=current.Border;check.FlatAppearance.CheckedBackColor=current.AccentSelected;check.FlatAppearance.MouseOverBackColor=current.SurfaceHover;check.FlatAppearance.MouseDownBackColor=current.SurfaceSecondary;}
    var radio=control as RadioButton;
    if(radio!=null){radio.FlatStyle=FlatStyle.Flat;radio.UseVisualStyleBackColor=false;radio.BackColor=parentBack;radio.ForeColor=current.TextPrimary;radio.FlatAppearance.BorderColor=current.Border;radio.FlatAppearance.CheckedBackColor=current.AccentSelected;}
    var progress=control as ProgressBar;
    if(progress!=null){progress.BackColor=current.SurfaceSecondary;progress.ForeColor=current.Accent;}
    var tab=control as TabControl;
    if(tab!=null){tab.BackColor=current.Surface;tab.ForeColor=current.TextPrimary;}
    ApplyNativeTheme(control);
   }
   Color ownBack=keep?parentBack:control.BackColor;
   if(IsSystemDefault(ownBack))ownBack=parentBack;
   foreach(Control child in control.Controls)StyleControl(child,back,fore,ownBack);
  }

  /* ComboBox 下拉列表是原生白底：改 OwnerDrawFixed 后按主题画每一行。
     只挂一次（Tag 标记），条目文字走 ToString，与筛选 Facet 的显示一致。 */
  static readonly HashSet<Control> comboHooked=new HashSet<Control>();
  static readonly HashSet<Control> nativeHooked=new HashSet<Control>();
  static void StyleComboItems(ComboBox combo){
   if(!comboHooked.Add(combo))return;
   combo.Disposed+=(sender,args)=>comboHooked.Remove(combo);
   combo.DrawMode=DrawMode.OwnerDrawFixed;
   combo.ItemHeight=Math.Max(20,combo.Font.Height+6);
   combo.DrawItem+=(sender,args)=>{
    var owner=(ComboBox)sender;
    bool selected=(args.State&DrawItemState.Selected)!=0;
    Color fill=selected?PanelTheme.Selection:PanelTheme.Input;
    using(var brush=new SolidBrush(fill))args.Graphics.FillRectangle(brush,args.Bounds);
    if(args.Index<0||args.Index>=owner.Items.Count)return;
    string text=Convert.ToString(owner.Items[args.Index]);
    var bounds=new Rectangle(args.Bounds.X+6,args.Bounds.Y,Math.Max(0,args.Bounds.Width-12),args.Bounds.Height);
    TextRenderer.DrawText(args.Graphics,text,owner.Font,bounds,
     selected?PanelTheme.Ink:PanelTheme.Muted,
     TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
   };
  }

  /* 原生滚动条与下拉箭头：Windows 深色主题下不再是白条；浅灰主题恢复系统样式。
     句柄未建时挂 HandleCreated（只挂一次），失败静默（旧系统无此主题名）。 */
  static void ApplyNativeTheme(Control control){
   var scrollPanel=control as Panel;
   if(!(control is ListView||control is TextBoxBase||control is ComboBox||control is TreeView||control is NumericUpDown||(scrollPanel!=null&&scrollPanel.AutoScroll)))return;
   if(control.IsHandleCreated){SetNativeTheme(control);return;}
   if(!nativeHooked.Add(control))return;
   control.Disposed+=(sender,args)=>nativeHooked.Remove(control);
   control.HandleCreated+=(sender,args)=>SetNativeTheme((Control)sender);
  }
  static void SetNativeTheme(Control control){
   try{
    string name=!IsDark?"Explorer":control is ComboBox?"DarkMode_CFD":"DarkMode_Explorer";
    SetWindowTheme(control.Handle,name,null);
   }catch(Exception){}
  }

  static void Walk(Control control,Action<Control> visit){
   visit(control);
   foreach(Control child in control.Controls)Walk(child,visit);
  }
 }

 /* OwnerDraw 处理的统一兜底：WinForms 在表头/条目尚未建好或已释放时
    仍可能回调绘制，args.Header/Item/SubItem 可为 null；一格抛错会在
    AD 里连环弹窗。每个绘制点判空 + try/catch，异常只记一次日志
    （带上哪个为 null），不打扰用户。 */
 // Panel UI exception containment: an exception escaping a panel event
 // into AD's message loop pops AD's error dialog. UiGuard logs the full
 // stack and reports on the status bar, then contains the failure (no
 // rethrow, no AD crash dialog). Root cause of the index -1 dialog was
 // proven 2026-12-17 (ListView.HitTest, see ListHit below); the DIAG
 // trail and rethrowing diagnostic build are retired.
 internal static class UiGuard {
  internal static Action<string> StatusHandler;
  internal static bool Run(string site,Action action){
   try{action();return true;}
   catch(Exception error){Report(site,error);return false;}
  }
  internal static void Report(string site,Exception error){
   try{UserLog.Write("UI exception contained site="+site,error);}catch{}
   var handler=StatusHandler;
   if(handler!=null)try{handler("操作未完成："+error.Message+"（已记录日志）");}catch{}
  }
 }
 // Safe ListView hit test. WinForms ListView.HitTest (and GetItemAt,
 // which forwards to it) can throw ArgumentOutOfRangeException with
 // index -1 from inside the framework when the native LVM_HITTEST
 // reports no item (e.g. pointer over the empty area below the last
 // row of a short result list): proven by Sato's 2026-12-17 log,
 // WM_MOUSEMOVE on the 5-row result list after selecting row 1.
 // A no-hit must read as "no item", never as a crash. Only that exact
 // framework exception is treated as no-hit; anything else propagates
 // to UiGuard. Pre-checks cover the states where hit testing is
 // meaningless (disposed, no handle, empty, outside the client area),
 // so hover/click behaviour is otherwise identical to HitTest.Item.
 internal static class ListHit {
  internal static ListViewItem ItemAt(ListView list,Point point){
   if(list==null||list.IsDisposed||!list.IsHandleCreated)return null;
   if(list.Items.Count==0)return null;
   if(!list.ClientRectangle.Contains(point))return null;
   var item=Safe(delegate{return list.HitTest(point).Item;});
   if(item==null||item.Index<0||item.Index>=list.Items.Count)return null;
   return item;
  }
  internal static ListViewItem Safe(Func<ListViewItem> hit){
   try{return hit();}
   catch(ArgumentOutOfRangeException){return null;}
  }
 }
 internal static class DrawGuard {
  static readonly HashSet<string> logged=new HashSet<string>();
  public static void LogOnce(string site,Exception error){
   lock(logged){if(!logged.Add(site))return;}
   UserLog.Write("Draw guard "+site,error);
  }
  public static string Nulls(params object[] values){
   var names=new List<string>();
   for(int i=0;i<values.Length;i+=2)
    if(values[i+1]==null)names.Add(Convert.ToString(values[i]));
   return names.Count==0?"none-null":string.Join(",",names.ToArray());
  }
 }

 /* 筛选行下拉框：FlatStyle.Flat 的原生边框在深色下是一圈白边，
    下拉按钮区也是系统色。接管 WM_PAINT 后补画一圈主题发丝边，
    并重画按钮区（主题底 + 箭头），深浅主题一致、无白圈。
    条目绘制仍走 PanelTheme.StyleComboItems 的 OwnerDraw。 */
 internal sealed class ThemedComboBox : ComboBox {
  const int WmPaint=0x000F,WmNcPaint=0x0085,WmEraseBkgnd=0x0014;
  public ThemedComboBox(){
   FlatStyle=FlatStyle.Flat;
   BackColor=PanelTheme.Input;ForeColor=PanelTheme.Ink;
  }
  protected override void WndProc(ref Message message){
   /* local.42：擦除恒用主题 Input 色。原生 ComboBox 默认
      擦除走系统窗口色（白），拖动重绘时擦除先呈现、主题
      绘制后到，深色下整排筛选框闪白底黑字。接管
      WM_ERASEBKGND 后擦除即主题色，深浅两主题都对。 */
   if(message.Msg==WmEraseBkgnd&&IsHandleCreated&&Width>0&&Height>0){
    try{
     using(var graphics=Graphics.FromHdc(message.WParam))
     using(var fill=new SolidBrush(PanelTheme.Input))
      graphics.FillRectangle(fill,0,0,Width,Height);
     message.Result=(IntPtr)1;
     return;
    }catch(Exception error){DrawGuard.LogOnce("ThemedComboBox.Erase",error);}
   }
   /* local.47：非客户区边框不走系统默认绘制（浅色白边），
      拖动旧呈现路径里系统 NC 绘制先于主题重绘上屏、整排
      筛选下拉闪白边。接管 WM_NCPAINT 只画主题边框，
      客户区绘制仍走 base+下方按钮/边框补画。 */
   if(message.Msg!=WmNcPaint)base.WndProc(ref message);
   if(message.Msg!=WmPaint&&message.Msg!=WmNcPaint)return;
   if(!IsHandleCreated||Width<8||Height<8)return;
   try{
    using(var graphics=Graphics.FromHwnd(Handle)){
     int button=Math.Min(20,Math.Max(14,Height-2));
     var buttonRect=new Rectangle(Math.Max(0,Width-button-1),1,button,Math.Max(0,Height-2));
     using(var fill=new SolidBrush(PanelTheme.Input))graphics.FillRectangle(fill,buttonRect);
     using(var pen=new Pen(PanelTheme.Border))graphics.DrawLine(pen,buttonRect.Left,1,buttonRect.Left,Height-2);
     int cx=buttonRect.Left+buttonRect.Width/2,cy=Height/2;
     using(var pen=new Pen(Enabled?PanelTheme.Muted:PanelTheme.Faint,1.5F)){
      graphics.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
      graphics.DrawLine(pen,cx-4,cy-2,cx,cy+2);
      graphics.DrawLine(pen,cx,cy+2,cx+4,cy-2);
     }
     using(var pen=new Pen(Focused?PanelTheme.Focus:PanelTheme.Border))
      graphics.DrawRectangle(pen,0,0,Width-1,Height-1);
    }
   }catch(Exception error){DrawGuard.LogOnce("ThemedComboBox.Paint",error);}
  }
  protected override void OnGotFocus(EventArgs e){base.OnGotFocus(e);Invalidate();}
  protected override void OnLostFocus(EventArgs e){base.OnLostFocus(e);Invalidate();}
  protected override void OnDropDownClosed(EventArgs e){base.OnDropDownClosed(e);Invalidate();}
 }
}
