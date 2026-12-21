using System;

namespace LibrarySearch {
 /* 器件状态（writing-block.md 第三节「左侧：搜索结果」）。
    在线是否可下载来自搜索结果自带的 HasLibrary；
    本地状态由宿主层提供（下载缓存 / 本地库索引 / 校验失败需重新获取）。 */
 public enum PartStatus {
  // 已下载：在线可下载，且已在本机下载缓存里。
  Downloaded,
  // 本地库已存在：已在本机元件库索引里，可直接放置。
  InLocalLibrary,
  // 可下载：在线有符号与封装，本机还没有。
  Downloadable,
  // 未下载：在线也没有符号与封装。
  NotDownloaded,
  // 存在更新或冲突：本地记录校验失败，需要重新获取。
  UpdateOrConflict
 }

 /* 宿主层能提供的本地状态；None 表示本机没有这条记录。 */
 public enum PartLocalState { None, Downloaded, InLocalLibrary, UpdateOrConflict }

 public static class PartStatusText {
  public static PartStatus Resolve(PartLocalState local,bool hasLibrary){
   switch(local){
    case PartLocalState.UpdateOrConflict:return PartStatus.UpdateOrConflict;
    case PartLocalState.InLocalLibrary:return PartStatus.InLocalLibrary;
    case PartLocalState.Downloaded:return PartStatus.Downloaded;
   }
   return hasLibrary?PartStatus.Downloadable:PartStatus.NotDownloaded;
  }

  public static string Label(PartStatus status){
   switch(status){
    case PartStatus.Downloaded:return "已下载";
    case PartStatus.InLocalLibrary:return "本地库已存在";
    case PartStatus.Downloadable:return "可下载";
    case PartStatus.NotDownloaded:return "未下载";
    case PartStatus.UpdateOrConflict:return "存在更新或冲突";
   }
   return "";
  }
 }

 /* 资源与操作区（writing-block.md 第四节）用到的单项资源本地状态。
    Unknown 表示本机无从判断（例如数据手册从不下载、在线版本比对没有数据源）。 */
 public enum PartResourceLocalState { Unknown, None, Cached, InLibrary }
 public sealed class PartResourceLocal {
  public PartResourceLocalState State=PartResourceLocalState.Unknown;
  public bool? Update;   // null：本机没有在线版本比对来源
  public bool? Error;    // null：无从判断
  public string Folder;  // 本地文件所在目录，没有则为 null
 }
 public static class PartResource {
  public const string Symbol="symbol",Footprint="footprint",Model3d="model3d",Datasheet="datasheet";
  public static string Name(string key){
   switch(key){
    case Symbol:return "原理图符号";
    case Footprint:return "PCB 封装";
    case Model3d:return "3D 模型";
    case Datasheet:return "数据手册";
   }
   return key??"";
  }
  public static string LocalLabel(PartResourceLocalState state){
   switch(state){
    case PartResourceLocalState.Cached:return "已下载";
    case PartResourceLocalState.InLibrary:return "本地库";
    case PartResourceLocalState.None:return "否";
   }
   return "—";
  }
  public static string Flag(bool? value){return value.HasValue?(value.Value?"是":"否"):"—";}
 }
}
