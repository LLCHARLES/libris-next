using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using LibrarySearch.Serialization;

namespace LibrarySearch {
 // WebView2 preview host, late-bound by reflection only: no compile-time
 // WebView2 reference, so the same source builds for netfx48/net6/net8.
 // Managed assemblies are preferred from the AD System directory, then
 // the plugin's own copies (online/bin/webview2). Any failure raises
 // Failed once and the caller falls back to the GDI PreviewPane.
 // Frontend contract (plugin/ui/index.html): host calls
 // window.LibrarySearchPreview.setData(jsonString)/setStatus(text)/clear();
 // the page posts {ready:true} via window.chrome.webview.postMessage.
 internal sealed class WebPreviewPane : UserControl {
  public static string UiDirectoryHint;
  public static string AssemblyDirectoryHint;
  public event Action<string> Failed;
  const string HostName="librarysearch.local";
  const string Origin="https://"+HostName+"/";
  readonly Label placeholder=new Label();
  readonly System.Windows.Forms.Timer timeout=new System.Windows.Forms.Timer{Interval=15000};
  Control webView;
  object core;
  MethodInfo executeScript;
  bool started,pageReady,failed,disposed;
  /* local.48：WebView2 DefaultBackgroundColor 未设时
     默认白，拖预览分隔 resize 时页面重绘前可能露
     白底（Sato 确认闪白色的是筛选行、预览区是旧
     尺寸残留叠加，此为顺手堵的默认白底；页面 body 与
     容器背景本是主题色）。创建时与主题变化时都设为主题
     背景，晚绑定反射设置，旧版程序集无此属性则
     跳过。local.49 拖动期不盖图，此不透明主题底
     +父容器旧位同步擦除共同防露白/残留。 */
  Color themeBackground=PanelTheme.Background;
  void ApplyDefaultBackground(){
   if(webView==null)return;
   try{
    webView.BackColor=themeBackground;
    var property=webView.GetType().GetProperty(
     "DefaultBackgroundColor");
    if(property!=null&&property.CanWrite)
     property.SetValue(webView,themeBackground,null);
   }catch(Exception error){
    DrawGuard.LogOnce("WebView2.DefaultBackgroundColor",error);}
  }
  string pendingScript;string pendingAppearanceScript;string pendingThemeScript;string pendingSplitScript;
  public event Action<float> SplitWidthChanged;
  [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
  static extern IntPtr LoadLibraryW(string path);
  public WebPreviewPane(){
   BackColor=PanelTheme.Background;ForeColor=PanelTheme.Ink;AccessibleName="元件预览";
   placeholder.Dock=DockStyle.Fill;placeholder.TextAlign=ContentAlignment.MiddleCenter;
   placeholder.BackColor=PanelTheme.Background;
   placeholder.ForeColor=PanelTheme.Muted;placeholder.Text="选择元件后显示预览";
   Controls.Add(placeholder);
   timeout.Tick+=delegate{timeout.Stop();Fail("网页预览初始化超时",null);};
  }
  public void SetAppearance(SymbolAppearance appearance){
   if(failed||disposed)return;
   string json;
   try{json=appearance==null?"":new JavaScriptSerializer().Serialize(SymbolAppearance.Effective(appearance));}
   catch(Exception){json="";}
   string script="window.LibrarySearchPreview&&window.LibrarySearchPreview.setAppearance("+Literal(json)+");";
   if(pageReady)Execute(script);else pendingAppearanceScript=script;
   EnsureStarted();
  }
  /* 主题：背景色 + 强调色交给预览层自己派生（preview.js deriveTheme），
     宿主层只传这两个颜色，保证两层配色同源。 */
  public void SetTheme(UiTheme theme){
   if(failed||disposed||theme==null)return;
   /* local.48：主题背景同步给 WebView2
      DefaultBackgroundColor（见 ApplyDefaultBackground）。 */
   try{
    var effective=UiTheme.Effective(theme);
    themeBackground=ColorTranslator.FromHtml(effective.Background);
    ApplyDefaultBackground();
   }catch(Exception){}
   string json;
   try{json=new JavaScriptSerializer().Serialize(new{background=theme.Background,accent=theme.Accent});}
   catch(Exception){return;}
   string script="window.LibrarySearchPreview&&window.LibrarySearchPreview.setTheme("+json+");";
   if(pageReady)Execute(script);else pendingThemeScript=script;
   EnsureStarted();
  }
  /* 中间分隔比例：宿主 PanelLayout 与页面 localStorage 双写，
     页面拖动经 postMessage {split:percent} 回报宿主持久化。 */
  public void SetSplitWidth(float percent){
   if(failed||disposed)return;
   string script="window.LibrarySearchPreview&&window.LibrarySearchPreview.setSplit&&window.LibrarySearchPreview.setSplit("
    +percent.ToString("0.0",System.Globalization.CultureInfo.InvariantCulture)+");";
   if(pageReady)Execute(script);else pendingSplitScript=script;
  }
  public void SetLoading(string code){Queue("setStatus","正在加载 "+code+" 预览…");}
  public void SetError(string message){Queue("setStatus",message);}
  public void Clear(string message){Queue(null,message);}
  public void SetData(PreviewData data){
   string json=data==null?null:data.RawJson;
   if(string.IsNullOrEmpty(json)&&data!=null){
    try{json=new JavaScriptSerializer{MaxJsonLength=64*1024*1024}.Serialize(data);}
    catch(Exception error){Fail("预览数据序列化失败",error);return;}
   }
   Queue("setData",json);
  }
  void Queue(string method,string argument){
   if(failed||disposed)return;
   string script;
   if(method==null)script="window.LibrarySearchPreview&&window.LibrarySearchPreview.clear();"
    +"window.LibrarySearchPreview&&window.LibrarySearchPreview.setStatus("+Literal(argument)+");";
   else script="window.LibrarySearchPreview&&window.LibrarySearchPreview."+method+"("+Literal(argument)+");";
   if(method=="setStatus"&&!pageReady)placeholder.Text=argument;
   if(pageReady)Execute(script);else pendingScript=script;
   EnsureStarted();
  }
  static string Literal(string value){
   return new JavaScriptSerializer{MaxJsonLength=64*1024*1024}.Serialize(value??"");
  }
  void Execute(string script){
   if(core==null||executeScript==null||failed)return;
   try{
    var task=executeScript.Invoke(core,new object[]{script}) as Task;
    if(task!=null)task.ContinueWith(delegate(Task t){
     if(t.IsFaulted)UserLog.Write("WebView2 preview script",t.Exception);
    },TaskScheduler.Default);
   }catch(Exception error){UserLog.Write("WebView2 preview script",error);}
  }
  protected override void OnHandleCreated(EventArgs e){base.OnHandleCreated(e);EnsureStarted();}
  void EnsureStarted(){
   if(started||failed||disposed||!IsHandleCreated)return;
   started=true;
   try{Start();}
   catch(Exception error){Fail("网页预览初始化失败",error);}
  }
  void Start(){
   string uiDirectory=ResolveUiDirectory();
   if(uiDirectory==null)throw new IOException("未找到预览页面 ui/index.html。");
   string assemblyDirectory=ResolveAssemblyDirectory(uiDirectory);
   if(assemblyDirectory==null)throw new IOException("未找到 WebView2 程序集。");
   PreloadLoader(assemblyDirectory,uiDirectory);
   var coreAssembly=Assembly.LoadFrom(Path.Combine(assemblyDirectory,"Microsoft.Web.WebView2.Core.dll"));
   var winFormsAssembly=Assembly.LoadFrom(Path.Combine(assemblyDirectory,"Microsoft.Web.WebView2.WinForms.dll"));
   UserLog.Write("WebView2 preview assemblies: "+assemblyDirectory+" core="+coreAssembly.GetName().Version);
   Type environmentType=coreAssembly.GetType("Microsoft.Web.WebView2.Core.CoreWebView2Environment",true);
   Type webViewType=winFormsAssembly.GetType("Microsoft.Web.WebView2.WinForms.WebView2",true);
   webView=(Control)Activator.CreateInstance(webViewType);
   webView.Dock=DockStyle.Fill;webView.Visible=false;AccessibleName="元件预览";
   ApplyDefaultBackground();
   Controls.Add(webView);
   string userData=Path.Combine(ReleaseInfo.ProfileRoot,"WebView2");
   Directory.CreateDirectory(userData);
   MethodInfo create=null;
   foreach(var method in environmentType.GetMethods(BindingFlags.Public|BindingFlags.Static))
    if(method.Name=="CreateAsync"&&method.GetParameters().Length==3)create=method;
   if(create==null)throw new MissingMethodException("CoreWebView2Environment.CreateAsync");
   timeout.Start();
   var createTask=(Task)create.Invoke(null,new object[]{null,userData,null});
   createTask.ContinueWith(delegate(Task task){
    if(task.IsFaulted){PostFail("网页预览环境创建失败（可能缺少 WebView2 Runtime）",task.Exception);return;}
    Post(delegate{
     try{
      object environment=task.GetType().GetProperty("Result").GetValue(task,null);
      var ensure=webViewType.GetMethod("EnsureCoreWebView2Async",new[]{environmentType});
      if(ensure==null)throw new MissingMethodException("WebView2.EnsureCoreWebView2Async");
      var ensureTask=(Task)ensure.Invoke(webView,new[]{environment});
      ensureTask.ContinueWith(delegate(Task inner){
       if(inner.IsFaulted){PostFail("网页预览初始化失败（可能缺少 WebView2 Runtime）",inner.Exception);return;}
       Post(delegate{try{AttachCore(uiDirectory);}catch(Exception error){Fail("网页预览初始化失败",error);}});
      },TaskScheduler.Default);
     }catch(Exception error){Fail("网页预览初始化失败",error);}
    });
   },TaskScheduler.Default);
  }
  void AttachCore(string uiDirectory){
   if(failed||disposed)return;
   core=webView.GetType().GetProperty("CoreWebView2").GetValue(webView,null);
   if(core==null)throw new InvalidOperationException("CoreWebView2 为空。");
   Type coreType=core.GetType();
   executeScript=coreType.GetMethod("ExecuteScriptAsync",new[]{typeof(string)});
   object settings=coreType.GetProperty("Settings").GetValue(core,null);
   SetSetting(settings,"AreDevToolsEnabled",false);
   SetSetting(settings,"AreDefaultContextMenusEnabled",false);
   SetSetting(settings,"IsStatusBarEnabled",false);
   SetSetting(settings,"AreHostObjectsAllowed",false);
   SetSetting(settings,"AreDefaultScriptDialogsEnabled",false);
   SetSetting(settings,"IsBuiltInErrorPageEnabled",false);
   SetSetting(settings,"IsZoomControlEnabled",false);
   SetSetting(settings,"IsWebMessageEnabled",true);
   AddHandler(core,"WebMessageReceived","OnWebMessage");
   AddHandler(core,"NavigationStarting","OnNavigationStarting");
   AddHandler(core,"NewWindowRequested","OnNewWindowRequested");
   AddHandler(core,"NavigationCompleted","OnNavigationCompleted");
   AddHandler(core,"ProcessFailed","OnProcessFailed");
   var mapping=coreType.GetMethod("SetVirtualHostNameToFolderMapping");
   if(mapping==null)throw new MissingMethodException("SetVirtualHostNameToFolderMapping");
   Type accessKind=mapping.GetParameters()[2].ParameterType;
   object access;
   try{access=Enum.Parse(accessKind,"DenyCors");}catch{access=Enum.Parse(accessKind,"Deny");}
   mapping.Invoke(core,new object[]{HostName,uiDirectory,access});
   webView.GetType().GetProperty("Source").SetValue(webView,new Uri(Origin+"index.html"),null);
  }
  static void SetSetting(object settings,string name,bool value){
   if(settings==null)return;
   var property=settings.GetType().GetProperty(name);
   if(property!=null&&property.CanWrite)property.SetValue(settings,value,null);
  }
  // Event args types only exist in the late-bound assembly, so handlers
  // are generic methods instantiated with the real args type.
  void AddHandler(object target,string eventName,string methodName){
   var eventInfo=target.GetType().GetEvent(eventName);
   if(eventInfo==null)return;
   Type argsType=eventInfo.EventHandlerType.GetGenericArguments()[0];
   var method=typeof(WebPreviewPane).GetMethod(methodName,BindingFlags.NonPublic|BindingFlags.Instance)
    .MakeGenericMethod(argsType);
   eventInfo.AddEventHandler(target,Delegate.CreateDelegate(eventInfo.EventHandlerType,this,method));
  }
  static object Get(object target,string name){
   var property=target.GetType().GetProperty(name);
   return property==null?null:property.GetValue(target,null);
  }
  static void Set(object target,string name,object value){
   var property=target.GetType().GetProperty(name);
   if(property!=null&&property.CanWrite)property.SetValue(target,value,null);
  }
  void OnWebMessage<T>(object sender,T e){
   string source=Get(e,"Source") as string;
   if(source==null||!source.StartsWith(Origin,StringComparison.OrdinalIgnoreCase))return;
   string json=Get(e,"WebMessageAsJson") as string;
   if(json==null)return;
   if(json.Replace(" ","").IndexOf("\"ready\":true",StringComparison.Ordinal)>=0){Post(MarkReady);return;}
   /* {split:percent}：中间分隔拖动回报。 */
   var match=System.Text.RegularExpressions.Regex.Match(json,"\"split\"\\s*:\\s*([0-9]+(?:\\.[0-9]+)?)");
   if(match.Success){
    float percent;
    if(float.TryParse(match.Groups[1].Value,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out percent)){
     percent=Math.Min(PanelLayout.MaxPreviewSplitWidth,Math.Max(PanelLayout.MinPreviewSplitWidth,percent));
     Post(delegate{if(SplitWidthChanged!=null)SplitWidthChanged(percent);});
    }
   }
  }
  void OnNavigationStarting<T>(object sender,T e){
   string uri=Get(e,"Uri") as string;
   if(uri==null||!uri.StartsWith(Origin,StringComparison.OrdinalIgnoreCase)){
    Set(e,"Cancel",true);
    UserLog.Write("WebView2 preview blocked navigation: "+uri);
   }
  }
  void OnNewWindowRequested<T>(object sender,T e){Set(e,"Handled",true);}
  void MarkReady(){
   if(failed||disposed||pageReady)return;
   pageReady=true;timeout.Stop();
   placeholder.Visible=false;webView.Visible=true;
   string theme=pendingThemeScript;pendingThemeScript=null;
   if(theme!=null)Execute(theme);
   string appearance=pendingAppearanceScript;pendingAppearanceScript=null;
   if(appearance!=null)Execute(appearance);
   string split=pendingSplitScript;pendingSplitScript=null;
   if(split!=null)Execute(split);
   string script=pendingScript;pendingScript=null;
   if(script!=null)Execute(script);
   UserLog.Write("WebView2 preview ready");
  }
  void OnNavigationCompleted<T>(object sender,T e){
   object success=Get(e,"IsSuccess");
   if(success is bool&&!(bool)success){
    PostFail("网页预览页面加载失败",new IOException("WebErrorStatus="+Get(e,"WebErrorStatus")));
    return;
   }
   // Belt and braces: if the page never posts {ready:true}, probe the
   // API object directly once navigation completes.
   Post(delegate{
    if(pageReady||failed||core==null||executeScript==null)return;
    try{
     var task=executeScript.Invoke(core,new object[]{"!!(window.LibrarySearchPreview&&window.LibrarySearchPreview.ready)"}) as Task;
     if(task==null)return;
     task.ContinueWith(delegate(Task t){
      if(t.IsFaulted)return;
      object result=t.GetType().GetProperty("Result").GetValue(t,null);
      if("true".Equals(result as string,StringComparison.OrdinalIgnoreCase))Post(MarkReady);
     },TaskScheduler.Default);
    }catch(Exception error){UserLog.Write("WebView2 preview ready probe",error);}
   });
  }
  void OnProcessFailed<T>(object sender,T e){
   PostFail("网页预览进程异常退出",new IOException("ProcessFailedKind="+Get(e,"ProcessFailedKind")));
  }
  void Post(Action action){
   if(disposed||IsDisposed||!IsHandleCreated)return;
   try{BeginInvoke(action);}catch(InvalidOperationException){}
  }
  void PostFail(string message,Exception error){Post(delegate{Fail(message,error);});}
  void Fail(string message,Exception error){
   if(failed||disposed)return;
   failed=true;timeout.Stop();
   Exception root=error;
   var aggregate=error as AggregateException;
   if(aggregate!=null&&aggregate.InnerException!=null)root=aggregate.InnerException;
   if(root!=null)UserLog.Write("WebView2 preview fallback: "+message,root);
   else UserLog.Write("WebView2 preview fallback: "+message);
   var handler=Failed;
   if(handler!=null)handler(message);
  }
  static string AssemblyDirectory(){
   try{return Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);}
   catch{return null;}
  }
  static string ResolveUiDirectory(){
   var candidates=new List<string>();
   if(!string.IsNullOrWhiteSpace(UiDirectoryHint))candidates.Add(UiDirectoryHint);
   string assembly=AssemblyDirectory();string baseDirectory=AppDomain.CurrentDomain.BaseDirectory;
   foreach(string root in new[]{assembly,baseDirectory}){
    if(string.IsNullOrEmpty(root))continue;
    candidates.Add(Path.Combine(root,"ui"));
    candidates.Add(Path.Combine(root,"..","ui"));
    candidates.Add(Path.Combine(root,"..","..","ui"));
    try{
     string beta=Path.Combine(root,"Libris");
     if(Directory.Exists(beta)){
      var folders=new List<string>(Directory.GetDirectories(beta));
      folders.Sort(delegate(string a,string b){
       return Directory.GetLastWriteTimeUtc(b).CompareTo(Directory.GetLastWriteTimeUtc(a));});
      foreach(string folder in folders)candidates.Add(Path.Combine(folder,"ui"));
     }
    }catch{}
   }
   foreach(string candidate in candidates){
    try{
     string full=Path.GetFullPath(candidate);
     if(File.Exists(Path.Combine(full,"index.html")))return full;
    }catch{}
   }
   return null;
  }
  static bool HasPair(string directory){
   return !string.IsNullOrEmpty(directory)
    &&File.Exists(Path.Combine(directory,"Microsoft.Web.WebView2.Core.dll"))
    &&File.Exists(Path.Combine(directory,"Microsoft.Web.WebView2.WinForms.dll"));
  }
  static string ResolveAssemblyDirectory(string uiDirectory){
   string flavor=Environment.Version.Major==4?"net462":"netcore";
   var candidates=new List<string>();
   // AD System directory first, then the core's own directory, then ours.
   candidates.Add(AppDomain.CurrentDomain.BaseDirectory);
   candidates.Add(AssemblyDirectory());
   if(!string.IsNullOrWhiteSpace(AssemblyDirectoryHint)){
    candidates.Add(Path.Combine(AssemblyDirectoryHint,flavor));
    candidates.Add(AssemblyDirectoryHint);
   }
   string bundled=Path.Combine(uiDirectory,"..","online","bin","webview2");
   candidates.Add(Path.Combine(bundled,flavor));
   candidates.Add(bundled);
   foreach(string candidate in candidates){
    try{
     if(string.IsNullOrEmpty(candidate))continue;
     string full=Path.GetFullPath(candidate);
     if(HasPair(full))return full;
    }catch{}
   }
   return null;
  }
  static void PreloadLoader(string assemblyDirectory,string uiDirectory){
   var candidates=new List<string>{
    Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"WebView2Loader.dll"),
    Path.Combine(assemblyDirectory,"WebView2Loader.dll"),
    Path.Combine(assemblyDirectory,"..","WebView2Loader.dll"),
    Path.Combine(uiDirectory,"..","online","bin","webview2","WebView2Loader.dll")};
   if(!string.IsNullOrWhiteSpace(AssemblyDirectoryHint))
    candidates.Insert(2,Path.Combine(AssemblyDirectoryHint,"WebView2Loader.dll"));
   foreach(string candidate in candidates){
    try{
     string full=Path.GetFullPath(candidate);
     if(!File.Exists(full))continue;
     // P/Invoke resolves WebView2Loader.dll by name; preloading by full
     // path binds it even when it is not beside the host executable.
     if(LoadLibraryW(full)==IntPtr.Zero)
      UserLog.Write("WebView2Loader preload failed: "+full+" error="+Marshal.GetLastWin32Error());
     else UserLog.Write("WebView2Loader: "+full);
     return;
    }catch(Exception error){UserLog.Write("WebView2Loader preload",error);return;}
   }
   UserLog.Write("WebView2Loader.dll not found; relying on host search path");
  }
  protected override void Dispose(bool disposing){
   disposed=true;
   if(disposing){timeout.Dispose();if(webView!=null)webView.Dispose();}
   base.Dispose(disposing);
  }
 }
}
