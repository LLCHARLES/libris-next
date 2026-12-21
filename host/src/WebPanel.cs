using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LibrarySearch {
 /* Libris Next 全界面容器：一个 WebView2 承载搜索/列表/详情/设置/
    预览（web/ 前端），C# 只留 AD 面板宿主 + 桥 + 后端编排。
    WebView2 仍按现版 WebPreviewPane 的晚绑定反射方式加载：无编译期
    WebView2 引用，同一份源码可编 netfx48（AD18–21）与 net6/8/10
    （AD24–26）；程序集优先 AD System 目录，其次插件自带
    online/bin/webview2（net462/netcore 分 flavor）。
    前端静态文件由安装包放在运行目录 web/ 下，经虚拟主机
    https://libris.local/index.html 加载；用户数据目录与现版相同
    （%LOCALAPPDATA%\Libris\WebView2）。初始化失败只在面板内提示并
    记日志，不弹 AD 崩溃框；双击提示可重试。 */
 internal sealed class WebPanel : UserControl {
  const string HostName="libris.local";
  const string Origin="https://"+HostName+"/";
  readonly BackendService service;
  readonly Bridge bridge;
  readonly Label placeholder=new Label();
  readonly System.Windows.Forms.Timer timeout=
   new System.Windows.Forms.Timer{Interval=30000};
  Control webView;
  object core;
  MethodInfo postWebMessage;
  bool started,failed,disposed;

  [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
  static extern IntPtr LoadLibraryW(string path);

  internal WebPanel(BackendService backend){
   service=backend;
   BackColor=PanelTheme.Background;ForeColor=PanelTheme.Ink;
   AccessibleName="Libris";
   placeholder.Dock=DockStyle.Fill;
   placeholder.TextAlign=ContentAlignment.MiddleCenter;
   placeholder.BackColor=PanelTheme.Background;
   placeholder.ForeColor=PanelTheme.Muted;
   placeholder.Text="正在加载 Libris…";
   placeholder.DoubleClick+=delegate{
    if(!failed)return;
    failed=false;started=false;placeholder.Text="正在重新加载 Libris…";
    EnsureStarted();
   };
   Controls.Add(placeholder);
   timeout.Tick+=delegate{timeout.Stop();Fail("界面初始化超时",null);};
   service.UiInvoke=InvokeOnUi;
   service.FolderPicker=PickFolder;
   service.SaveFilePicker=PickSaveFile;
   bridge=new Bridge(service,Reply);
  }

  object InvokeOnUi(Func<object> action){
   if(disposed||IsDisposed)throw new InvalidOperationException("面板已关闭。");
   if(!InvokeRequired)return action();
   return Invoke(action);
  }
  string PickFolder(string description,string initial){
   using(var dialog=new FolderBrowserDialog{
    Description=description,SelectedPath=initial,ShowNewFolderButton=true}){
    return dialog.ShowDialog(this)==DialogResult.OK?dialog.SelectedPath:null;
   }
  }
  string PickSaveFile(string title,string fileName){
   using(var dialog=new SaveFileDialog{
    Title=title,Filter="ZIP 文件 (*.zip)|*.zip",FileName=fileName}){
    return dialog.ShowDialog(this)==DialogResult.OK?dialog.FileName:null;
   }
  }
  void Reply(string json){
   Post(delegate{
    if(core==null||postWebMessage==null)return;
    try{postWebMessage.Invoke(core,new object[]{json});}
    catch(Exception error){UserLog.Write("Bridge PostWebMessageAsJson",error);}
   });
  }

  protected override void OnHandleCreated(EventArgs e){
   base.OnHandleCreated(e);EnsureStarted();
  }
  protected override void OnVisibleChanged(EventArgs e){
   base.OnVisibleChanged(e);
   if(Visible&&webView!=null&&webView.Visible){
    try{webView.Focus();}catch{}
   }
  }
  void EnsureStarted(){
   if(started||failed||disposed||!IsHandleCreated)return;
   started=true;
   try{Start();}
   catch(Exception error){Fail("界面初始化失败",error);}
  }
  void Start(){
   string webDirectory=ResolveWebDirectory();
   if(webDirectory==null)
    throw new IOException("未找到界面文件 web/index.html，请重新运行安装程序。");
   string assemblyDirectory=ResolveAssemblyDirectory(webDirectory);
   if(assemblyDirectory==null)throw new IOException("未找到 WebView2 程序集。");
   PreloadLoader(assemblyDirectory,webDirectory);
   var coreAssembly=Assembly.LoadFrom(
    Path.Combine(assemblyDirectory,"Microsoft.Web.WebView2.Core.dll"));
   var winFormsAssembly=Assembly.LoadFrom(
    Path.Combine(assemblyDirectory,"Microsoft.Web.WebView2.WinForms.dll"));
   UserLog.Write("WebView2 panel assemblies: "+assemblyDirectory+
    " core="+coreAssembly.GetName().Version);
   Type environmentType=coreAssembly.GetType(
    "Microsoft.Web.WebView2.Core.CoreWebView2Environment",true);
   Type webViewType=winFormsAssembly.GetType(
    "Microsoft.Web.WebView2.WinForms.WebView2",true);
   if(webView!=null){Controls.Remove(webView);webView.Dispose();}
   webView=(Control)Activator.CreateInstance(webViewType);
   webView.Dock=DockStyle.Fill;webView.Visible=false;webView.AccessibleName="Libris";
   ApplyDefaultBackground();
   Controls.Add(webView);
   string userData=Path.Combine(ReleaseInfo.ProfileRoot,"WebView2");
   Directory.CreateDirectory(userData);
   MethodInfo create=null;
   foreach(var method in environmentType.GetMethods(
    BindingFlags.Public|BindingFlags.Static))
    if(method.Name=="CreateAsync"&&method.GetParameters().Length==3)create=method;
   if(create==null)throw new MissingMethodException("CoreWebView2Environment.CreateAsync");
   timeout.Start();
   var createTask=(Task)create.Invoke(null,new object[]{null,userData,null});
   createTask.ContinueWith(delegate(Task task){
    if(task.IsFaulted){
     PostFail("界面环境创建失败（可能缺少 WebView2 Runtime）",task.Exception);return;
    }
    Post(delegate{
     try{
      object environment=task.GetType().GetProperty("Result").GetValue(task,null);
      var ensure=webViewType.GetMethod("EnsureCoreWebView2Async",new[]{environmentType});
      if(ensure==null)throw new MissingMethodException("WebView2.EnsureCoreWebView2Async");
      var ensureTask=(Task)ensure.Invoke(webView,new[]{environment});
      ensureTask.ContinueWith(delegate(Task inner){
       if(inner.IsFaulted){
        PostFail("界面初始化失败（可能缺少 WebView2 Runtime）",inner.Exception);return;
       }
       Post(delegate{
        try{AttachCore(webDirectory);}
        catch(Exception error){Fail("界面初始化失败",error);}
       });
      },TaskScheduler.Default);
     }catch(Exception error){Fail("界面初始化失败",error);}
    });
   },TaskScheduler.Default);
  }
  void ApplyDefaultBackground(){
   if(webView==null)return;
   try{
    webView.BackColor=PanelTheme.Background;
    var property=webView.GetType().GetProperty("DefaultBackgroundColor");
    if(property!=null&&property.CanWrite)
     property.SetValue(webView,PanelTheme.Background,null);
   }catch(Exception error){
    DrawGuard.LogOnce("WebView2.DefaultBackgroundColor",error);}
  }
  void AttachCore(string webDirectory){
   if(failed||disposed)return;
   core=webView.GetType().GetProperty("CoreWebView2").GetValue(webView,null);
   if(core==null)throw new InvalidOperationException("CoreWebView2 为空。");
   Type coreType=core.GetType();
   postWebMessage=coreType.GetMethod("PostWebMessageAsJson",new[]{typeof(string)});
   if(postWebMessage==null)throw new MissingMethodException("PostWebMessageAsJson");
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
   AddHandler(core,"PermissionRequested","OnPermissionRequested");
   var mapping=coreType.GetMethod("SetVirtualHostNameToFolderMapping");
   if(mapping==null)throw new MissingMethodException("SetVirtualHostNameToFolderMapping");
   Type accessKind=mapping.GetParameters()[2].ParameterType;
   object access;
   try{access=Enum.Parse(accessKind,"DenyCors");}
   catch{access=Enum.Parse(accessKind,"Deny");}
   mapping.Invoke(core,new object[]{HostName,webDirectory,access});
   webView.GetType().GetProperty("Source").SetValue(
    webView,new Uri(Origin+"index.html"),null);
  }
  static void SetSetting(object settings,string name,bool value){
   if(settings==null)return;
   var property=settings.GetType().GetProperty(name);
   if(property!=null&&property.CanWrite)property.SetValue(settings,value,null);
  }
  void AddHandler(object target,string eventName,string methodName){
   var eventInfo=target.GetType().GetEvent(eventName);
   if(eventInfo==null)return;
   Type argsType=eventInfo.EventHandlerType.GetGenericArguments()[0];
   var method=typeof(WebPanel).GetMethod(methodName,
    BindingFlags.NonPublic|BindingFlags.Instance).MakeGenericMethod(argsType);
   eventInfo.AddEventHandler(target,
    Delegate.CreateDelegate(eventInfo.EventHandlerType,this,method));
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
   try{bridge.Handle(json);}
   catch(Exception error){UserLog.Write("Bridge handle",error);}
  }
  void OnNavigationStarting<T>(object sender,T e){
   string uri=Get(e,"Uri") as string;
   if(uri==null||!uri.StartsWith(Origin,StringComparison.OrdinalIgnoreCase)){
    Set(e,"Cancel",true);
    UserLog.Write("WebView2 panel blocked navigation: "+uri);
   }
  }
  void OnNewWindowRequested<T>(object sender,T e){
   /* 数据手册/商城等外链在系统浏览器打开，不在面板内开新窗口。 */
   Set(e,"Handled",true);
   string uri=Get(e,"Uri") as string;
   if(!string.IsNullOrEmpty(uri)){
    try{service.OpenExternal(uri);}
    catch(Exception error){UserLog.Write("Open external window",error);}
   }
  }
  void OnPermissionRequested<T>(object sender,T e){
   /* 只放行本站剪贴板读写（复制型号/C 编号），其余保持默认拒绝。 */
   try{
    string uri=Get(e,"Uri") as string;
    object kind=Get(e,"PermissionKind");
    if(uri!=null&&uri.StartsWith(Origin,StringComparison.OrdinalIgnoreCase)&&
       kind!=null&&kind.ToString().IndexOf("Clipboard",StringComparison.OrdinalIgnoreCase)>=0){
     var stateProperty=e.GetType().GetProperty("State");
     if(stateProperty!=null)
      Set(e,"State",Enum.Parse(stateProperty.PropertyType,"Allow"));
    }
   }catch(Exception error){UserLog.Write("WebView2 permission",error);}
  }
  void OnNavigationCompleted<T>(object sender,T e){
   object success=Get(e,"IsSuccess");
   if(success is bool&&!(bool)success){
    PostFail("界面页面加载失败",new IOException("WebErrorStatus="+Get(e,"WebErrorStatus")));
    return;
   }
   Post(delegate{
    if(failed||disposed)return;
    timeout.Stop();
    placeholder.Visible=false;webView.Visible=true;
    try{webView.Focus();}catch{}
    UserLog.Write("WebView2 panel ready");
   });
  }
  void OnProcessFailed<T>(object sender,T e){
   PostFail("界面进程异常退出",
    new IOException("ProcessFailedKind="+Get(e,"ProcessFailedKind")));
  }
  void Post(Action action){
   if(disposed||IsDisposed||!IsHandleCreated)return;
   try{BeginInvoke(new Action(delegate{
    if(!disposed&&!IsDisposed){
     try{action();}
     catch(Exception error){UserLog.Write("WebPanel post",error);}
    }
   }));}catch(InvalidOperationException){}
  }
  void PostFail(string message,Exception error){
   Post(delegate{Fail(message,error);});
  }
  void Fail(string message,Exception error){
   if(failed||disposed)return;
   failed=true;timeout.Stop();
   Exception root=error;
   var aggregate=error as AggregateException;
   if(aggregate!=null&&aggregate.InnerException!=null)root=aggregate.InnerException;
   if(root!=null)UserLog.Write("WebView2 panel: "+message,root);
   else UserLog.Write("WebView2 panel: "+message);
   placeholder.Text=message+"。\r\n请确认已安装 WebView2 Runtime，或重新运行安装程序。\r\n双击此处重试。";
   placeholder.Visible=true;
   if(webView!=null)webView.Visible=false;
  }
  string ResolveWebDirectory(){
   var candidates=new List<string>{
    Path.Combine(service.DistributionRoot,"web"),
    Path.Combine(service.DistributionRoot,"ui")};
   string assembly=null;
   try{assembly=Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);}
   catch{}
   foreach(string root in new[]{assembly,AppDomain.CurrentDomain.BaseDirectory}){
    if(string.IsNullOrEmpty(root))continue;
    candidates.Add(Path.Combine(root,"web"));
    candidates.Add(Path.Combine(root,"..","web"));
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
   return !string.IsNullOrEmpty(directory)&&
    File.Exists(Path.Combine(directory,"Microsoft.Web.WebView2.Core.dll"))&&
    File.Exists(Path.Combine(directory,"Microsoft.Web.WebView2.WinForms.dll"));
  }
  string ResolveAssemblyDirectory(string webDirectory){
   string flavor=Environment.Version.Major==4?"net462":"netcore";
   var candidates=new List<string>();
   candidates.Add(AppDomain.CurrentDomain.BaseDirectory);
   try{candidates.Add(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location));}
   catch{}
   string hint=WebPreviewPane.AssemblyDirectoryHint;
   if(!string.IsNullOrWhiteSpace(hint)){
    candidates.Add(Path.Combine(hint,flavor));
    candidates.Add(hint);
   }
   string bundled=Path.Combine(service.DistributionRoot,"online","bin","webview2");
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
  static void PreloadLoader(string assemblyDirectory,string webDirectory){
   var candidates=new List<string>{
    Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"WebView2Loader.dll"),
    Path.Combine(assemblyDirectory,"WebView2Loader.dll"),
    Path.Combine(assemblyDirectory,"..","WebView2Loader.dll")};
   string hint=WebPreviewPane.AssemblyDirectoryHint;
   if(!string.IsNullOrWhiteSpace(hint))
    candidates.Insert(2,Path.Combine(hint,"WebView2Loader.dll"));
   foreach(string candidate in candidates){
    try{
     string full=Path.GetFullPath(candidate);
     if(!File.Exists(full))continue;
     if(LoadLibraryW(full)==IntPtr.Zero)
      UserLog.Write("WebView2Loader preload failed: "+full+
       " error="+Marshal.GetLastWin32Error());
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
