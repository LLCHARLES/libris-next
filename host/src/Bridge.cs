using System;
using System.Collections.Generic;
using System.Threading;
using LibrarySearch.Serialization;

namespace LibrarySearch {
 /* JS↔C# 桥。协议与每个 type 的 result 形状见 host/BRIDGE.md。
    Web 经 window.chrome.webview.postMessage 发 {id,type,payload}，
    宿主 PostWebMessageAsJson 回 {id,ok,result|error}。
    异常一律记日志 + 回 ok:false，绝不冒泡到 AD 消息循环弹崩溃框
    （现版 UiGuard 同口径）。耗时操作在后台线程执行，回复经 reply
    回调切回面板线程发送。 */
 internal sealed class Bridge {
  readonly BackendService service;
  readonly Action<string> reply;
  static readonly JavaScriptSerializer Json=
   new JavaScriptSerializer{MaxJsonLength=64*1024*1024,RecursionLimit=128};

  internal Bridge(BackendService backend,Action<string> replyAction){
   service=backend;reply=replyAction;
  }

  internal void Handle(string json){
   long id=0;string type=null;
   Dictionary<string,object> payload=null;
   try{
    var root=Json.DeserializeObject(json) as Dictionary<string,object>;
    if(root==null)throw new ArgumentException("桥消息格式无效。");
    object raw;
    if(root.TryGetValue("id",out raw)&&raw!=null)id=Convert.ToInt64(raw);
    if(root.TryGetValue("type",out raw))type=raw as string;
    if(root.TryGetValue("payload",out raw))payload=raw as Dictionary<string,object>;
    if(string.IsNullOrEmpty(type))throw new ArgumentException("桥消息缺少 type。");
   }catch(Exception error){
    UserLog.Write("Bridge parse",error);
    Send(id,false,null,error.Message);
    return;
   }
   if(payload==null)payload=new Dictionary<string,object>();
   long capturedId=id;string capturedType=type;
   var capturedPayload=payload;
   ThreadPool.QueueUserWorkItem(delegate{
    try{
     object result=Dispatch(capturedType,capturedPayload);
     Send(capturedId,true,result,null);
    }catch(Exception error){
     UserLog.Write("Bridge "+capturedType,error);
     Send(capturedId,false,null,RootMessage(error));
    }
   });
  }
  static string RootMessage(Exception error){
   while(error.InnerException!=null&&
         (error is System.Reflection.TargetInvocationException||
          error is AggregateException))
    error=error.InnerException;
   return error.Message;
  }
  void Send(long id,bool ok,object result,string error){
   try{
    var envelope=new Dictionary<string,object>{{"id",id},{"ok",ok}};
    if(ok)envelope["result"]=result;else envelope["error"]=error??"未知错误";
    reply(Json.Serialize(envelope));
   }catch(Exception failure){UserLog.Write("Bridge reply",failure);}
  }

  static string Text(Dictionary<string,object> payload,string key){
   object value;
   return payload.TryGetValue(key,out value)&&value!=null
    ?Convert.ToString(value):null;
  }
  static int Int(Dictionary<string,object> payload,string key,int fallback){
   object value;int parsed;
   return payload.TryGetValue(key,out value)&&value!=null&&
    int.TryParse(Convert.ToString(value),out parsed)?parsed:fallback;
  }
  static bool Flag(Dictionary<string,object> payload,string key){
   object value;
   return payload.TryGetValue(key,out value)&&value is bool&&(bool)value;
  }
  static string[] Texts(Dictionary<string,object> payload,string key){
   object value;
   if(!payload.TryGetValue(key,out value)||value==null)return null;
   var array=value as object[];
   if(array==null)return new[]{Convert.ToString(value)};
   var result=new List<string>();
   foreach(object entry in array)
    if(entry!=null)result.Add(Convert.ToString(entry));
   return result.ToArray();
  }
  static ModelSearchOptions Options(Dictionary<string,object> payload){
   object raw;
   var filters=payload.TryGetValue("filters",out raw)
    ?raw as Dictionary<string,object>:null;
   if(filters==null)return null;
   var options=new ModelSearchOptions{
    CatalogId=Int(filters,"catalogId",0),
    BrandId=Int(filters,"brandId",0),
    Standard=Text(filters,"standard")??Text(filters,"package"),
    InStockOnly=Flag(filters,"inStockOnly")||Flag(filters,"inStock")};
   return options.Any?options:null;
  }
  static string FilterText(Dictionary<string,object> payload,string key){
   object raw;
   var filters=payload.TryGetValue("filters",out raw)
    ?raw as Dictionary<string,object>:null;
   return filters==null?null:Text(filters,key);
  }

  object Dispatch(string type,Dictionary<string,object> payload){
   switch(type){
    case "ping":
     return new Dictionary<string,object>{
      {"Pong",true},{"Version",ReleaseInfo.Version},
      {"DisplayVersion",ReleaseInfo.DisplayVersion},
      {"HostTarget",ReleaseInfo.HostTarget},{"AdMajor",ReleaseInfo.AdMajor}};
    case "search":
     return service.Search(Text(payload,"query"),Int(payload,"page",1),
      Int(payload,"pageSize",0),Options(payload),
      FilterText(payload,"source")??"online",FilterText(payload,"kind")??"all",
      FilterText(payload,"sort"),FilterText(payload,"category"),
      FilterText(payload,"brand"));
    case "detail":
     return service.Detail(Text(payload,"code"));
    case "preview":
     return service.Preview(Text(payload,"code"));
    case "place":
     return service.Place(Text(payload,"code"),Text(payload,"kind")??"symbol",
      payload.ContainsKey("designator")?Text(payload,"designator"):null);
    case "download":
     return service.Download(Text(payload,"code"),
      Flag(payload,"refresh"),Flag(payload,"include3d"));
    case "settings.get":
     return service.GetSettings();
    case "settings.set":{
     object raw;
     if(!payload.TryGetValue("settings",out raw)||raw==null)
      throw new ArgumentException("settings.set 缺少 settings。");
     var next=Json.Deserialize<UserSettings>(Json.Serialize(raw));
     Dictionary<string,object> update=null;
     if(payload.TryGetValue("updateState",out raw))
      update=raw as Dictionary<string,object>;
     return service.SetSettings(next,update);
    }
    case "history.get":
     return service.History();
    case "history.clear":
     return service.ClearHistory();
    case "openExternal":
     return service.OpenExternal(Text(payload,"url"));
    case "log":{
     string level=Text(payload,"level")??"info";
     string message=Text(payload,"message")??"";
     UserLog.Write("Web ["+level+"] "+message);
     return new Dictionary<string,object>{{"Logged",true}};
    }
    /* 以下为全功能扩展 type（现版设置页/右键菜单动作），形状见 BRIDGE.md。 */
    case "library.open":
     return service.OpenLibrary(Text(payload,"code"),Text(payload,"kind")??"symbol");
    case "library.delete":
     return service.DeleteDownloaded(Texts(payload,"codes"));
    case "library.repair":
     return service.RepairDownloaded();
    case "library.detect":
     return service.DetectEdits(Text(payload,"scope")??"global");
    case "library.adopt":
     return service.AdoptEdits(Text(payload,"scope")??"global");
    case "local.scan":
     return service.ScanLocal(Texts(payload,"roots"),Flag(payload,"force"));
    case "dialog.folder":
     return service.PickFolderDialog(Text(payload,"description"),
                                     Text(payload,"initialPath"));
    case "diagnostics.export":
     return service.ExportDiagnostics(Text(payload,"path"));
    case "update.check":
     return service.CheckUpdate();
    default:
     throw new NotSupportedException("未实现的桥消息类型: "+type);
   }
  }
 }
}
