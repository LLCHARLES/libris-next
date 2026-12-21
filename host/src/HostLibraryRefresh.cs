using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;

namespace LibrarySearch {
 // The SDK adapters already expose PlacementContext and invoke PlaceRequested.
 // Keep their ABI unchanged: prepare files first, then refresh through the same
 // loaded DXP.Utils.RunCommand API used by every adapter, on the AD UI thread.
 internal sealed class HostLibraryRefresh {
  readonly Dictionary<string,string> refreshed=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
  static Assembly Sdk {get{return AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a=>a.GetName().Name=="Altium.Dxp.Classes");}}
  internal static bool Available {get{return Sdk!=null;}}
  internal bool Refresh(ProjectFiles files,Action action=null,string context=null){
   if(files==null||string.IsNullOrEmpty(files.SymbolPath)||string.IsNullOrEmpty(files.FootprintPath)||string.IsNullOrEmpty(files.Revision))throw new IOException("工程总库校验信息不完整，请重新获取元件。");
   string key=Path.GetFullPath(files.SymbolPath)+"|"+Path.GetFullPath(files.FootprintPath),previous;
   bool attached=action==null&&!string.IsNullOrEmpty(context)&&AttachProjectLibraries(files,context);
   if(!attached&&refreshed.TryGetValue(key,out previous)&&previous==files.Revision)return false;
   UserLog.Write("Refresh project libraries begin "+key);
   if(action!=null)action();else Execute();
   refreshed[key]=files.Revision;UserLog.Write("Refresh project libraries returned "+key);return true;
  }
  sealed class NativeObject {
   internal object Value;readonly Type contract;
   internal NativeObject(object value,Type type){Value=value;contract=type;}
   internal NativeObject Call(string name,params object[] arguments){
    if(Value==null)throw new IOException("无法确认 AD 工程库。");
    var method=contract.GetMethod(name);if(method==null)throw new IOException("当前 AD 缺少工程库接口："+name);
    return new NativeObject(method.Invoke(Value,arguments),method.ReturnType);
   }
  }
  static bool AttachProjectLibraries(ProjectFiles files,string context){
   try{
    var globals=Sdk.GetType("DXP.GlobalVars",true);var getter=globals.GetMethod("get_DXPWorkSpace",BindingFlags.Public|BindingFlags.Static);
    if(getter==null)throw new IOException("当前 AD 无法确认目标工程。");
    var parts=context.Split('\n');if(parts.Length!=3)throw new IOException("目标文档信息不完整。");
    var workspace=new NativeObject(getter.Invoke(null,null),getter.ReturnType);var document=workspace.Call("DM_GetDocumentFromPath",parts[0]);var project=document.Call("DM_Project");
    if(!string.Equals((string)project.Call("DM_ProjectFullPath").Value,parts[1],StringComparison.OrdinalIgnoreCase))throw new IOException("目标工程已改变，请重新放置。");
    bool attached=false;
    foreach(string path in new[]{files.SymbolPath,files.FootprintPath}){
     bool found=false;int count=Convert.ToInt32(project.Call("DM_LogicalDocumentCount").Value);
     for(int index=0;index<count;index++){var member=project.Call("DM_LogicalDocuments",index);if(member.Value!=null&&string.Equals((string)member.Call("DM_FullPath").Value,path,StringComparison.OrdinalIgnoreCase)){found=true;break;}}
     if(!found){project.Call("DM_AddSourceDocument",path);attached=true;UserLog.Write("Project library attached before refresh "+Path.GetFileName(path));}
    }
    return attached;
   }catch(TargetInvocationException error){throw new IOException("无法将配套库加入工程，请重新激活目标工程后重试。",error.InnerException??error);}
  }
  // Defensively close open LibrarySearch library documents (project total,
  // Parts, global total) before the plugin rewrites those files on disk.
  // Rewriting a file AD has open makes AD pop "has been modified. Reload?"
  // and jump to the library views; Save write-backs then loop. Every
  // reflection call is optional: missing APIs are logged and skipped, and
  // documents with unsaved changes are never closed. Returns the paths of
  // Libris library documents that are open with unsaved changes: callers
  // must abort before rewriting those files, otherwise AD later saves its
  // older in-memory copy over the rebuilt total and components vanish
  // (only-in-baseline). closeSaved=false only reports unsaved documents
  // without closing saved ones. Must run on AD's UI thread. Never throws.
  internal string[] CloseLibraryDocuments(string context,string projectPath,string globalFolder,bool closeSaved=true){
   var unsaved=new List<string>();
   try{
    if(Sdk==null)return unsaved.ToArray();
    var globals=Sdk.GetType("DXP.GlobalVars",true);var getter=globals.GetMethod("get_DXPWorkSpace",BindingFlags.Public|BindingFlags.Static);
    if(getter==null){UserLog.Write("Close library documents skipped: no DXPWorkSpace");return unsaved.ToArray();}
    object workspace=getter.Invoke(null,null);if(workspace==null)return unsaved.ToArray();
    var targets=new List<string>();
    string projectLibraryRoot=null;
    if(!string.IsNullOrEmpty(projectPath))projectLibraryRoot=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(projectPath)),"Libraries","Libris")+Path.DirectorySeparatorChar;
    var globalFiles=new List<string>();
    if(!string.IsNullOrEmpty(globalFolder)){globalFiles.Add(Path.Combine(globalFolder,"Libris.SchLib"));globalFiles.Add(Path.Combine(globalFolder,"Libris.PcbLib"));}
    // Project members first (project total + Parts live under Libraries\Libris).
    object project=null;
    try{
     string[] parts=(context??"").Split('\n');
     object document=null;
     if(parts.Length==3)document=Invoke(workspace,"DM_GetDocumentFromPath",parts[0]);
     if(document==null&&!string.IsNullOrEmpty(projectPath))document=Invoke(workspace,"DM_GetDocumentFromPath",projectPath);
     if(document!=null)project=Invoke(document,"DM_Project");
    }catch(Exception error){UserLog.Write("Close library documents: project lookup failed",error);}
    if(project!=null){
     int count=0;try{count=Convert.ToInt32(Invoke(project,"DM_LogicalDocumentCount"));}catch(Exception error){UserLog.Write("Close library documents: member count failed",error);}
     for(int index=0;index<count;index++){
      try{
       object member=Invoke(project,"DM_LogicalDocuments",index);if(member==null)continue;
       string path=Invoke(member,"DM_FullPath") as string;if(string.IsNullOrEmpty(path))continue;
       bool ours=(projectLibraryRoot!=null&&Path.GetFullPath(path).StartsWith(projectLibraryRoot,StringComparison.OrdinalIgnoreCase))
        ||globalFiles.Any(f=>string.Equals(Path.GetFullPath(f),Path.GetFullPath(path),StringComparison.OrdinalIgnoreCase));
       if(ours)targets.Add(path);
      }catch(Exception error){UserLog.Write("Close library documents: member scan failed",error);}
     }
    }
    foreach(string file in globalFiles)if(!targets.Any(t=>string.Equals(t,file,StringComparison.OrdinalIgnoreCase)))targets.Add(file);
    // Always include the project total explicitly: after a first close the
    // project member scan can miss it, which made auto-close work only once.
    if(projectLibraryRoot!=null)foreach(string name in new[]{"Unified\\Libris.SchLib","Unified\\Libris.PcbLib"}){
     string file=projectLibraryRoot+name;
     if(!targets.Any(t=>string.Equals(t,file,StringComparison.OrdinalIgnoreCase)))targets.Add(file);
    }
    object client=null;
    try{var clientGetter=globals.GetMethod("get_Client",BindingFlags.Public|BindingFlags.Static);if(clientGetter!=null)client=clientGetter.Invoke(null,null);}catch{}
    foreach(string path in targets){
     try{
      // The workspace IDocument has no Modified/close members; the loaded
      // editor document is IServerDocument via Client.GetDocumentByPath.
      // Passing the IDocument to CloseDocument closed the view once and
      // then no-opped after RefreshInstalledLibraries reloaded it.
      object document=null;
      try{document=Invoke(workspace,"DM_GetDocumentFromPath",path);}catch(Exception error){UserLog.Write("Workspace document lookup failed "+path,error);}
      object serverDocument=GetServerDocument(client,document,path);
      bool loaded=document!=null&&BoolMember(document,"DM_DocumentIsLoaded")==true;
      if(serverDocument==null&&!loaded){
       UserLog.Write("Library document not open in editor; nothing to close "+path+" loaded=False");
       continue;
      }
      // A workspace-loaded document (loaded=True) must be closed/unloaded
      // even when GetDocumentByPath finds no editor document: rewriting it
      // still makes AD jump to the library view. Both close paths run.
      bool? modified=BoolMember(serverDocument,"GetModified","Modified");
      if(modified!=true){bool? docModified=BoolMember(document,"DM_Modified","DM_DocumentModified","DM_IsModified","Modified");if(docModified==true)modified=true;else if(modified==null)modified=docModified;}
      bool? shown=BoolMember(serverDocument,"GetIsShown","IsShown");
      UserLog.Write("Library document state "+path+" modified="+modified+" shown="+shown+" loaded="+loaded+" serverDocument="+(serverDocument!=null));
      if(modified==true){UserLog.Write("Library document has unsaved changes; not closing "+path);unsaved.Add(path);continue;}
      if(!closeSaved)continue;
      if(TryClose(serverDocument,document,workspace,project,client,path))UserLog.Write("Closed library document before rewrite "+path);
      else UserLog.Write("No close API worked for library document "+path);
     }catch(Exception error){UserLog.Write("Close library document failed "+path,error);}
    }
   }catch(Exception error){UserLog.Write("Close library documents failed; continuing placement",error);}
   return unsaved.ToArray();
  }
  static object GetServerDocument(object client,object document,string path){
   // Log evidence: workspace document is SourceDocumentAdapter/IDocument
   // with DM_ServerDocument(); Client is a COM object with no reflected
   // interfaces, so GetDocumentByPath reflection finds nothing.
   if(document!=null){
    try{object doc=Invoke(document,"DM_ServerDocument");if(doc!=null)return doc;}
    catch(Exception error){UserLog.Write("DM_ServerDocument failed "+path,error);}
   }
   if(client!=null)foreach(string name in new[]{"GetDocumentByPath","DM_GetDocumentFromPath","GetDocumentFromPath"}){
    try{object doc=Invoke(client,name,path);if(doc!=null)return doc;}catch{}
    try{object doc=LateBind(client,name,new object[]{path});if(doc!=null)return doc;}catch{}
   }
   return null;
  }
  static object LateBind(object target,string name,object[] arguments){
   // COM late binding for __ComObject hosts (IClient) whose methods are
   // invisible to ordinary reflection.
   return target.GetType().InvokeMember(name,BindingFlags.InvokeMethod|BindingFlags.Public|BindingFlags.Instance,null,target,arguments);
  }
  static bool? BoolMember(object target,params string[] names){
   if(target==null)return null;
   foreach(string name in names){
    try{
     if(HasMethod(target,name,0)){object value=Invoke(target,name);if(value is bool)return (bool)value;}
     foreach(var type in CandidateTypes(target)){
      var property=type.GetProperty(name,BindingFlags.Public|BindingFlags.Instance);
      if(property!=null&&property.PropertyType==typeof(bool))return (bool)property.GetValue(target,null);
     }
    }catch{}
    try{object value=LateBind(target,name,new object[0]);if(value is bool)return (bool)value;}catch{}
    try{object value=target.GetType().InvokeMember(name,BindingFlags.GetProperty|BindingFlags.Public|BindingFlags.Instance,null,target,null);if(value is bool)return (bool)value;}catch{}
   }
   return null;
  }
  static bool IsClosed(object client,object workspace,string path){
   object document=null;
   try{document=Invoke(workspace,"DM_GetDocumentFromPath",path);}catch{}
   object again=GetServerDocument(client,document,path);
   bool serverGone=again==null||BoolMember(again,"GetIsShown","IsShown")==false||BoolMember(again,"GetBeingClosed","BeingClosed")==true;
   bool unloaded=document==null||(BoolMember(document,"DM_DocumentIsLoaded")!=true&&BoolMember(document,"DocumentIsOpen")!=true);
   return serverGone&&unloaded;
  }
  // AD objects are Delphi/COM interfaces: the runtime type often exposes
  // almost nothing, and interface members are explicit implementations.
  // Search the runtime type, every interface it implements, and every
  // interface type in the SDK assembly the object can be cast to.
  static IEnumerable<Type> CandidateTypes(object target){
   // Runtime type + implemented interfaces only. Scanning every SDK
   // interface with IsInstanceOfType on COM objects was heavy and is the
   // prime suspect for the first-placement crash; do not reintroduce it.
   var seen=new HashSet<Type>();var types=new List<Type>();
   if(target==null)return types;
   try{
    var runtime=target.GetType();
    for(var t=runtime;t!=null;t=t.BaseType)if(seen.Add(t))types.Add(t);
    foreach(var t in runtime.GetInterfaces())if(seen.Add(t))types.Add(t);
   }catch{}
   return types;
  }
  static bool ArgumentFits(Type parameter,object argument){
   if(argument==null)return !parameter.IsValueType;
   if(parameter.IsInstanceOfType(argument))return true;
   try{return parameter.IsAssignableFrom(argument.GetType());}catch{return false;}
  }
  static MethodInfo FindMethod(object target,string name,object[] arguments){
   if(target==null)return null;
   foreach(var type in CandidateTypes(target)){
    foreach(var method in type.GetMethods(BindingFlags.Public|BindingFlags.Instance)){
     if(method.Name!=name||method.GetParameters().Length!=arguments.Length)continue;
     var parameters=method.GetParameters();
     bool fits=true;
     for(int i=0;i<arguments.Length;i++)if(!ArgumentFits(parameters[i].ParameterType,arguments[i])){fits=false;break;}
     if(fits)return method;
    }
   }
   return null;
  }
  static object Invoke(object target,string name,params object[] arguments){
   var method=FindMethod(target,name,arguments);
   if(method==null)return null;
   return method.Invoke(target,arguments);
  }
  static bool HasMethod(object target,string name,int argumentCount){
   if(target==null)return false;
   foreach(var type in CandidateTypes(target))
    if(type.GetMethods(BindingFlags.Public|BindingFlags.Instance).Any(m=>m.Name==name&&m.GetParameters().Length==argumentCount))return true;
   return false;
  }
  sealed class CloseAttempt{internal string Route;internal object Host;internal string Name;internal object[] Arguments;}
  static bool TryClose(object serverDocument,object document,object workspace,object project,object client,string path){
   // Both routes, every placement, no cached state. Route "workspace"
   // (IDocument candidates) is what closed the view on the first placement
   // in the old build; route "server" is IClient.CloseDocument. The first
   // placement right after editing+saving the library is the critical one:
   // the SchLib is workspace-loaded (loaded=True) while GetDocumentByPath
   // returns null, so the workspace route must run even then. A candidate
   // that merely does not throw is not enough: verify server document gone
   // AND workspace document unloaded, else try the next candidate.
   var attempts=new List<CloseAttempt>();
   if(serverDocument!=null&&client!=null)attempts.Add(new CloseAttempt{Route="server",Host=client,Name="CloseDocument",Arguments=new object[]{serverDocument}});
   foreach(object host in new[]{workspace,project,client}){
    if(host==null)continue;
    foreach(string name in new[]{"DM_CloseDocument","CloseDocument","DM_UnloadDocument","UnloadDocument","DM_Close","Close"}){
     if(document!=null)attempts.Add(new CloseAttempt{Route="workspace",Host=host,Name=name,Arguments=new object[]{document}});
     attempts.Add(new CloseAttempt{Route="workspace",Host=host,Name=name,Arguments=new object[]{path}});
     if(serverDocument!=null)attempts.Add(new CloseAttempt{Route="server",Host=host,Name=name,Arguments=new object[]{serverDocument}});
    }
   }
   if(document!=null)foreach(string name in new[]{"DM_CloseDocument","CloseDocument","DM_UnloadDocument","UnloadDocument","DM_Close","Close"})
    attempts.Add(new CloseAttempt{Route="workspace",Host=document,Name=name,Arguments=new object[0]});
   if(serverDocument!=null)foreach(string name in new[]{"DM_CloseDocument","CloseDocument","DM_UnloadDocument","UnloadDocument","DM_Close","Close"})
    attempts.Add(new CloseAttempt{Route="server",Host=serverDocument,Name=name,Arguments=new object[0]});
   bool anyRan=false;
   if(serverDocument!=null&&client!=null){
    try{
     LateBind(client,"CloseDocument",new object[]{serverDocument});anyRan=true;
     bool closed=IsClosed(client,workspace,path);
     UserLog.Write("Library document close route=server via IClient.CloseDocument(late-bound) verifiedClosed="+closed+" "+path);
     if(closed)return true;
    }catch(Exception error){UserLog.Write("Library document close attempt route=server CloseDocument(late-bound)",error);}
   }
   foreach(var attempt in attempts){
    var method=FindMethod(attempt.Host,attempt.Name,attempt.Arguments);
    if(method==null)continue;
    try{
     method.Invoke(attempt.Host,attempt.Arguments);anyRan=true;
     bool closed=IsClosed(client,workspace,path);
     UserLog.Write("Library document close route="+attempt.Route+" via "+method.DeclaringType.Name+"."+attempt.Name+" verifiedClosed="+closed+" "+path);
     if(closed)return true;
    }catch(Exception error){UserLog.Write("Library document close attempt route="+attempt.Route+" "+attempt.Name,error);}
   }
   if(anyRan)UserLog.Write("Library document close ran but document still open "+path);
   else UserLog.Write("Library document close: no candidate API ran "+path);
   return false;
  }
  static void Execute(){
   var sdk=Sdk;if(sdk==null)throw new IOException("未找到 AD 库刷新接口。");
   var globals=sdk.GetType("DXP.GlobalVars",true);var getter=globals.GetMethod("get_Client",BindingFlags.Public|BindingFlags.Static);
   if(getter==null)throw new IOException("当前 AD 不支持库刷新接口。");
   try{
    object client=getter.Invoke(null,null);if(client==null)throw new IOException("AD 客户端尚未就绪。");
    var getView=getter.ReturnType.GetMethod("GetCurrentView");if(getView==null)throw new IOException("当前 AD 无法获取放置视图。");
    object view=getView.Invoke(client,null);if(view==null)throw new IOException("请先激活目标原理图或 PCB。");
    var command=sdk.GetType("DXP.Utils",true).GetMethods(BindingFlags.Public|BindingFlags.Static).FirstOrDefault(m=>m.Name=="RunCommand"&&m.GetParameters().Length==3&&m.GetParameters()[0].ParameterType==typeof(string)&&m.GetParameters()[1].ParameterType==typeof(string)&&m.GetParameters()[2].ParameterType.IsInstanceOfType(view));
    if(command==null)throw new IOException("当前 AD 无法执行库刷新命令。");
    command.Invoke(null,new object[]{"IntegratedLibrary:RefreshInstalledLibraries","AllLibraries=True",view});
   }catch(TargetInvocationException error){throw new IOException("AD 刷新总库失败，请关闭打开的总库文档后重试。",error.InnerException??error);}
  }
  internal static string ProjectPath(string context,string kind){
   string[] parts=(context??"").Split('\n');
   if(parts.Length!=3||parts[2]!=(kind=="Symbol"?"SCH":"PCB")||!Path.IsPathRooted(parts[1])||!Path.GetExtension(parts[1]).Equals(".PrjPcb",StringComparison.OrdinalIgnoreCase))throw new IOException("无法确认目标工程，请激活工程中的原理图或 PCB 后重试。");
   return parts[1];
  }
 }
}
