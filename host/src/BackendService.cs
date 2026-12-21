using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using LibrarySearch.Serialization;

namespace LibrarySearch {
 /* Libris Next 后端编排层：把现版 LibraryPanel / InlineSearch 里与
    WinForms 控件无关的业务流程（搜索、详情、预览、获取、放置准备、
    采纳修改、设置、历史、本地库、诊断、更新检查）原样搬到桥后面。
    业务规则本体仍在原样移植的 LibraryStore / UnifiedLibrary /
    ModelSearch / PreviewPane / PartStatus 等文件里，这里只做编排与
    DTO 组装，不改规则。所有方法在后台线程调用；需要 AD UI 线程的
    动作（放置上下文、关库文档、刷新、放置命令、文件对话框）经
    UiInvoke 回到面板线程，与现版 Post/BeginInvoke 口径一致。 */
 internal sealed class BackendService {
  readonly string distribution;
  readonly string converter;
  UserSettings settings;
  LibraryStore store;
  LibraryRecord[] downloaded=new LibraryRecord[0];
  LibraryRecord[] local=new LibraryRecord[0];
  LocalLibraryCatalog localCatalog;
  string loadWarning="";
  readonly ManualResetEventSlim loaded=new ManualResetEventSlim(false);
  readonly object gate=new object();
  bool busy;
  readonly HostLibraryRefresh hostLibraryRefresh=new HostLibraryRefresh();
  readonly Dictionary<string,ModelCandidate> candidateCache=
   new Dictionary<string,ModelCandidate>(StringComparer.OrdinalIgnoreCase);
  readonly UpdateState updateState=UpdateState.Load();

  /* 由 Plugin.cs 注入（冻结宿主 ABI 不变）：放置上下文与放置/打开命令。 */
  internal Func<string,string> PlacementContext;
  internal event Action<LibraryRecord> PlaceRequested;
  internal event Action<LibraryRecord> OpenRequested;
  /* 由 WebPanel 注入：把动作同步切回 AD UI 线程执行并返回结果。 */
  internal Func<Func<object>,object> UiInvoke;
  /* 由 WebPanel 注入：原生文件夹/保存文件对话框，取消返回 null。 */
  internal Func<string,string,string> FolderPicker;
  internal Func<string,string,string> SaveFilePicker;

  internal BackendService(string distributionRoot){
   /* 运行目录解析：宿主传 <System>\Libris\<ReleaseInfo.RuntimeFolder>
      （0.2.0-pcb5）；父目录名为 Libris 时仍按 RuntimeFolder 校正一遍
      作为兜底，缺文件直接报错，不静默降级。 */
   if(!string.IsNullOrWhiteSpace(distributionRoot)){
    var parent=Directory.GetParent(Path.GetFullPath(distributionRoot));
    if(parent!=null&&parent.Name.Equals("Libris",StringComparison.OrdinalIgnoreCase)){
     string current=Path.Combine(parent.FullName,ReleaseInfo.RuntimeFolder);
     if(!File.Exists(Path.Combine(current,"Release.psd1"))||
        !File.Exists(Path.Combine(current,"online","bin","easyeda2altium.exe")))
      throw new IOException("运行文件不完整，请重新运行安装程序。");
     distributionRoot=current;
    }
   }
   distribution=distributionRoot;
   converter=Path.Combine(distribution,"online","bin","easyeda2altium.exe");
   WebPreviewPane.UiDirectoryHint=Path.Combine(distribution,"web");
   WebPreviewPane.AssemblyDirectoryHint=Path.Combine(distribution,"online","bin","webview2");
   UnifiedLibrary.Configure(converter);
   settings=UserSettings.Load();
   UnifiedLibrary.AutoAdoptEnabled=settings.AutoAdoptEdits;
   UnifiedLibrary.DesignatorOverrides=settings.Designators;
   store=new LibraryStore(settings.LibraryRoot);
   ThreadPool.QueueUserWorkItem(delegate{ReloadLibraries();});
  }

  internal string DistributionRoot{get{return distribution;}}
  internal string LibraryRoot{get{return store.Root;}}

  object OnUi(Func<object> action){
   var invoke=UiInvoke;
   if(invoke==null)return action();
   return invoke(action);
  }
  void WaitLoaded(){
   if(!loaded.Wait(TimeSpan.FromMinutes(3)))
    throw new IOException("元件目录加载超时，请重新打开面板或导出反馈。");
  }
  IDisposable EnterBusy(string action){
   lock(gate){
    if(busy)throw new InvalidOperationException("正在处理上一项操作（"+action+"），请稍候。");
    busy=true;
   }
   return new BusyScope(this);
  }
  sealed class BusyScope:IDisposable{
   readonly BackendService owner;
   internal BusyScope(BackendService value){owner=value;}
   public void Dispose(){lock(owner.gate)owner.busy=false;}
  }

  /* 现版 ReloadLibraries：已下载记录 + 下载总库 Ensure（自动采纳在
     Ensure 内）+ 本地库索引；总库在 AD 中打开且有未保存修改时跳过
     Ensure 并给出警告，不覆盖用户未保存的修改。 */
  void ReloadLibraries(){
   var current=store;string indexPath=settings.LocalIndex;
   bool unsavedTotal=false;
   try{
    unsavedTotal=((string[])OnUi(delegate{
     return hostLibraryRefresh.CloseLibraryDocuments(
      null,CurrentProjectPath(),Path.Combine(store.Root,"Unified"),false);
    })).Length>0;
   }catch(Exception error){UserLog.Write("Unsaved library check before reload",error);}
   var rows=new LibraryRecord[0];
   var indexed=new LocalIndexBuild{Records=new LibraryRecord[0]};
   string warning="";
   try{rows=current.LoadDownloaded();}
   catch(Exception error){UserLog.Write("Load downloaded",error);warning="无法读取元件目录，请检查目录权限。";}
   if(unsavedTotal){
    UserLog.Write("Load unified download library skipped: unsaved Libris total open");
    warning="Libris.SchLib/PcbLib 有未保存修改，总库未更新；保存或关闭后重新打开面板。";
   }else try{UnifiedLibrary.Ensure(current,CancellationToken.None,null);}
   catch(Exception error){
    UserLog.Write("Load unified download library",error);
    warning="下载总库未更新，请到设置中执行“采纳总库修改”或“修复已下载总库”，或导出反馈。";
   }
   try{indexed=AutomaticLocalIndex.Open(indexPath,converter);}
   catch(Exception error){UserLog.Write("Load local index",error);warning="本地库信息无法读取，请在设置中重新扫描。";}
   lock(gate){
    downloaded=rows;local=indexed.Records;localCatalog=indexed.Catalog;
    loadWarning=warning;InvalidateStateIndex();
   }
   loaded.Set();
  }
  void ReloadAndWait(){
   loaded.Reset();
   ThreadPool.QueueUserWorkItem(delegate{ReloadLibraries();});
   WaitLoaded();
  }

  string CurrentProjectPath(){
   if(PlacementContext==null)return null;
   foreach(string kind in new[]{"Symbol","Footprint"}){
    try{return HostLibraryRefresh.ProjectPath(PlacementContext(kind),kind);}catch{}
   }
   return null;
  }
  /* 现版 BlockedByUnsavedLibrary：总库在 AD 中打开且未保存时暂停
     重写类操作，返回未保存文件名；已保存的库文档会被关闭。 */
  string[] UnsavedLibraryDocuments(string context,string project){
   try{
    return (string[])OnUi(delegate{
     return hostLibraryRefresh.CloseLibraryDocuments(
      context,project??CurrentProjectPath(),Path.Combine(store.Root,"Unified"));
    });
   }catch(Exception error){
    UserLog.Write("Unsaved library check",error);return new string[0];
   }
  }
  void ThrowIfUnsavedLibrary(string action,string context=null,string project=null){
   var unsaved=UnsavedLibraryDocuments(context,project);
   if(unsaved==null||unsaved.Length==0)return;
   string names=string.Join("、",unsaved.Select(Path.GetFileName).Distinct().ToArray());
   UserLog.Write("Blocked "+action+": unsaved library documents "+string.Join(";",unsaved));
   throw new IOException(action+"已暂停："+names+
    " 在 AD 中打开且有未保存修改。请先保存或关闭这些 Libris.SchLib / Libris.PcbLib 库文件，再重试。否则 AD 保存旧版会覆盖插件刚重建的总库，器件会消失。");
  }

  /* ---- 本地状态索引（现版 LibraryPanel.EnsureLocalStateIndex 原样） ---- */
  LibraryRecord[] stateDownloaded,stateLocal;
  HashSet<string> stateDownloadedCodes,stateLocalCodes,stateConflictCodes;
  Dictionary<string,PartResourceLocal[]> stateResources=
   new Dictionary<string,PartResourceLocal[]>(StringComparer.OrdinalIgnoreCase);
  void InvalidateStateIndex(){stateDownloaded=null;stateLocal=null;}
  void EnsureLocalStateIndex(){
   if(ReferenceEquals(stateDownloaded,downloaded)&&ReferenceEquals(stateLocal,local))return;
   stateDownloaded=downloaded;stateLocal=local;
   var cached=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   var conflict=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   foreach(var row in downloaded){
    if(row==null||string.IsNullOrEmpty(row.Code))continue;
    cached.Add(row.Code);
    if(!string.IsNullOrWhiteSpace(row.ValidationError))conflict.Add(row.Code);
   }
   var indexed=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   foreach(var row in local)
    if(row!=null&&!string.IsNullOrEmpty(row.Code))indexed.Add(row.Code);
   stateDownloadedCodes=cached;stateLocalCodes=indexed;stateConflictCodes=conflict;
   var resources=new Dictionary<string,PartResourceLocal[]>(StringComparer.OrdinalIgnoreCase);
   Action<LibraryRecord,bool> accumulate=delegate(LibraryRecord row,bool fromCache){
    if(row==null||string.IsNullOrEmpty(row.Code))return;
    PartResourceLocal[] slots;
    if(!resources.TryGetValue(row.Code,out slots)){
     slots=new PartResourceLocal[4];
     for(int index=0;index<slots.Length;index++)
      slots[index]=new PartResourceLocal{State=PartResourceLocalState.None,Error=false};
     resources[row.Code]=slots;
    }
    var slot=slots[row.Kind=="Footprint"?1:0];
    if(slot.State!=PartResourceLocalState.Cached)
     slot.State=fromCache?PartResourceLocalState.Cached:PartResourceLocalState.InLibrary;
    if(!string.IsNullOrWhiteSpace(row.ValidationError))slot.Error=true;
    var package=row.Package;
    if(package!=null&&package.Model3dStatus=="embedded"&&
       slots[2].State!=PartResourceLocalState.Cached)
     slots[2].State=fromCache?PartResourceLocalState.Cached:PartResourceLocalState.InLibrary;
    if(string.IsNullOrEmpty(slot.Folder)&&!string.IsNullOrEmpty(row.FilePath)){
     try{slot.Folder=Path.GetDirectoryName(row.FilePath);}catch(Exception){slot.Folder=null;}
    }
   };
   foreach(var row in downloaded)accumulate(row,true);
   foreach(var row in local)accumulate(row,false);
   stateResources=resources;
  }
  PartLocalState LocalStateOf(string code){
   if(string.IsNullOrEmpty(code))return PartLocalState.None;
   EnsureLocalStateIndex();
   if(stateConflictCodes.Contains(code))return PartLocalState.UpdateOrConflict;
   if(stateLocalCodes.Contains(code))return PartLocalState.InLocalLibrary;
   if(stateDownloadedCodes.Contains(code))return PartLocalState.Downloaded;
   return PartLocalState.None;
  }
  Dictionary<string,object> ResourceDto(string code,string key){
   EnsureLocalStateIndex();
   PartResourceLocal[] slots;PartResourceLocal value;
   if(string.IsNullOrEmpty(code)||!stateResources.TryGetValue(code,out slots))
    value=new PartResourceLocal{State=PartResourceLocalState.None,Error=false};
   else value=slots[key==PartResource.Footprint?1:key==PartResource.Model3d?2:
                    key==PartResource.Datasheet?3:0];
   return new Dictionary<string,object>{
    {"Key",key},{"Name",PartResource.Name(key)},
    {"State",value.State.ToString()},{"LocalLabel",PartResource.LocalLabel(value.State)},
    {"Update",value.Update},{"Error",value.Error},{"Folder",value.Folder}};
  }
  string DesignatorOverrideOf(string code){
   string value;
   return settings.Designators!=null&&code!=null&&
    settings.Designators.TryGetValue(code,out value)?value:null;
  }

  /* ---- DTO ---- */
  Dictionary<string,object> CandidateDto(ModelCandidate item){
   var status=PartStatusText.Resolve(LocalStateOf(item.Code),item.HasLibrary);
   string overrideValue=DesignatorOverrideOf(item.Code);
   return new Dictionary<string,object>{
    {"Code",item.Code},{"Model",item.Model},{"Manufacturer",item.Manufacturer},
    {"Package",item.Package},{"Description",item.Description},{"Catalog",item.Catalog},
    {"Stock",item.Stock},{"Price",item.Price},{"Highlight",item.Highlight},
    {"ImageUrl",item.ImageUrl},{"Images",item.Images??new string[0]},
    {"DatasheetUrl",item.DatasheetUrl},{"HasLibrary",item.HasLibrary},
    {"ProductId",item.ProductId},{"StockUnit",item.StockUnit},
    {"PackageUnit",item.PackageUnit},{"Designator",item.Designator},
    {"DesignatorOverride",overrideValue},
    {"EffectiveDesignator",!string.IsNullOrEmpty(overrideValue)?overrideValue:item.Designator},
    {"PartClass",item.PartClass},{"ParamDescription",item.ParamDescription},
    {"Specs",(item.Specs??new KeyValuePair<string,string>[0])
      .Select(pair=>new Dictionary<string,object>{{"Key",pair.Key},{"Value",pair.Value}}).ToArray()},
    {"PriceTiers",(item.PriceTiers??new KeyValuePair<int,string>[0])
      .Select(pair=>new Dictionary<string,object>{{"Key",pair.Key},{"Value",pair.Value}}).ToArray()},
    {"PackageNumber",item.PackageNumber},{"SplitRatio",item.SplitRatio},
    {"CatalogId",item.CatalogId},{"BrandId",item.BrandId},
    {"Status",status.ToString()},{"StatusLabel",PartStatusText.Label(status)},
    {"LocalState",LocalStateOf(item.Code).ToString()}};
  }
  Dictionary<string,object> RecordDto(LibraryRecord row){
   return new Dictionary<string,object>{
    {"Code",row.Code},{"Name",row.Name},{"Kind",row.Kind},
    {"KindLabel",row.KindLabel},{"DisplayName",row.DisplayName},
    {"DisplayRelatedName",row.DisplayRelatedName},{"RelatedName",row.RelatedName},
    {"Description",row.Description},{"ShortDescription",row.ShortDescription},
    {"PackageName",row.PackageName},{"FilePath",row.FilePath},
    {"SourcePath",row.SourcePath},{"LibraryRoot",row.LibraryRoot},
    {"ValidationError",row.ValidationError},
    {"Downloaded",row.Package!=null},
    {"Model3dStatus",row.Package==null?null:row.Package.Model3dStatus},
    {"Model3dLabel",row.Package==null?"":row.Package.Model3dLabel},
    {"SymbolName",row.Package==null?null:row.Package.SymbolName},
    {"FootprintName",row.Package==null?null:row.Package.FootprintName},
    {"DesignatorOverride",DesignatorOverrideOf(row.Code)}};
  }
  static Dictionary<string,object> FacetsDto(ModelCandidate[] items){
   /* 现版 InlineSearch.FillFacets：分类/封装/品牌选项由当前页结果派生。 */
   return new Dictionary<string,object>{
    {"Catalogs",items.Where(i=>i.CatalogId>0&&!string.IsNullOrEmpty(i.Catalog))
      .GroupBy(i=>i.CatalogId)
      .Select(g=>new Dictionary<string,object>{
       {"Id",g.Key},{"Label",g.First().Catalog},{"Count",g.Count()}}).ToArray()},
    {"Packages",items.Where(i=>!string.IsNullOrEmpty(i.Package))
      .GroupBy(i=>i.Package)
      .Select(g=>new Dictionary<string,object>{
       {"Value",g.Key},{"Label",g.Key},{"Count",g.Count()}}).ToArray()},
    {"Brands",items.Where(i=>i.BrandId>0&&!string.IsNullOrEmpty(i.Manufacturer))
      .GroupBy(i=>i.BrandId)
      .Select(g=>new Dictionary<string,object>{
       {"Id",g.Key},{"Label",g.First().Manufacturer},{"Count",g.Count()}}).ToArray()}};
  }

  /* ---- 搜索 ---- */
  internal object Search(string query,int page,int pageSize,ModelSearchOptions options,
                         string source,string kind,string sort=null,
                         string categoryLabel=null,string brandLabel=null){
   WaitLoaded();
   if(source=="downloaded"||source=="local"){
    /* 现版 FilterResults：已下载/本地库按关键词+类型筛选，上限 500。 */
    string text=(query??"").Trim();
    int kindFilter=kind=="symbol"?1:kind=="footprint"?2:0;
    LibrarySearchMatch matches;
    if(source=="local"&&localCatalog!=null)
     matches=text.Length==0&&kindFilter==0
      ?new LibrarySearchMatch{Records=local.Take(500).ToArray(),Total=localCatalog.Count}
      :localCatalog.Search(text,kindFilter,CancellationToken.None);
    else
     matches=LibraryRecordSearch.Find(
      source=="downloaded"?downloaded:local,text,kindFilter,false,CancellationToken.None);
    return new Dictionary<string,object>{
     {"Source",source},{"Query",text},{"Page",1},{"PageSize",matches.Records.Length},
     {"Total",matches.Total},{"TotalPages",matches.Total>0?1:0},
     {"HasPreviousPage",false},{"HasNextPage",false},
     {"Items",matches.Records.Select(RecordDto).ToArray()},
     {"Facets",null},{"Warning",loadWarning},{"OfflineFallback",false}};
   }
   /* 前端筛选也可能传分类/品牌名称（facets 标签）：按已缓存候选的
      CatalogId/BrandId 解析，解析不到则忽略该项（与现版下拉未选同义）。 */
   if(options==null)options=new ModelSearchOptions();
   if(options.CatalogId<=0&&!string.IsNullOrEmpty(categoryLabel))
    lock(gate){var hit=candidateCache.Values.FirstOrDefault(
     item=>string.Equals(item.Catalog,categoryLabel,StringComparison.OrdinalIgnoreCase));
     if(hit!=null)options.CatalogId=hit.CatalogId;}
   if(options.BrandId<=0&&!string.IsNullOrEmpty(brandLabel))
    lock(gate){var hit=candidateCache.Values.FirstOrDefault(
     item=>string.Equals(item.Manufacturer,brandLabel,StringComparison.OrdinalIgnoreCase));
     if(hit!=null)options.BrandId=hit.BrandId;}
   if(!options.Any)options=null;
   string validated=ModelSearchClient.ValidateQuery(query);
   if(page<1)page=1;
   if(pageSize<=0)pageSize=ModelSearchClient.PageSizeFor(validated);
   if(page==1)RecordSearchHistory(validated);
   ModelSearchPage found=null;Exception failure=null;
   try{
    found=ModelSearchClient.Search(validated,page,CancellationToken.None,pageSize,options);
   }catch(Exception error){failure=error;}
   bool offlineFallback=false;
   /* 现版 InlineSearch 离线回退：C 编号精确搜失败/无结果且本机已下载
      时，把本机条目并到结果首位，不让已下载器件因断网消失。 */
   if(page==1&&ModelSearchClient.IsCode(validated)){
    var localCandidate=LocalCandidate(validated.Trim().ToUpperInvariant());
    if(localCandidate!=null&&(failure!=null||found==null||
       !found.Items.Any(item=>string.Equals(item.Code,localCandidate.Code,
                                            StringComparison.OrdinalIgnoreCase)))){
     var merged=new List<ModelCandidate>{localCandidate};
     if(found!=null)merged.AddRange(found.Items.Where(item=>
      !string.Equals(item.Code,localCandidate.Code,StringComparison.OrdinalIgnoreCase)));
     found=new ModelSearchPage{Items=merged.Take(pageSize).ToArray(),
      Total=Math.Max(merged.Count,found!=null?found.Total:0),Page=page,PageSize=pageSize};
     offlineFallback=true;failure=null;
    }
   }
   if(failure!=null){UserLog.Write("Model search",failure);throw failure;}
   if(ModelSearchClient.IsCode(validated)){
    string exact=validated.Trim();
    found.Items=found.Items.OrderByDescending(item=>
     string.Equals(item.Code,exact,StringComparison.OrdinalIgnoreCase)).ToArray();
   }
   /* 排序只排本页（现版口径：接口不支持排序）：stock/price/model。 */
   if(sort=="stock")found.Items=found.Items.OrderByDescending(item=>{
    long stock;return long.TryParse(item.Stock,out stock)?stock:-1;}).ToArray();
   else if(sort=="price")found.Items=found.Items.OrderBy(item=>{
    decimal price;return decimal.TryParse(item.Price,out price)?price:decimal.MaxValue;}).ToArray();
   else if(sort=="model")found.Items=found.Items.OrderBy(
    item=>item.Model,StringComparer.OrdinalIgnoreCase).ToArray();
   lock(gate)foreach(var item in found.Items)candidateCache[item.Code]=item;
   return new Dictionary<string,object>{
    {"Source","online"},{"Query",validated},{"Page",found.Page},
    {"PageSize",found.PageSize},{"Total",found.Total},
    {"TotalPages",ModelSearchClient.TotalPages(found.Total,found.PageSize)},
    {"HasPreviousPage",ModelSearchClient.HasPreviousPage(found.Page)},
    {"HasNextPage",ModelSearchClient.HasNextPage(found.Page,found.PageSize,found.Total)},
    {"Items",found.Items.Select(CandidateDto).ToArray()},
    {"Facets",FacetsDto(found.Items)},
    {"Warning",offlineFallback?"在线未找到，已显示本机元件":loadWarning},
    {"OfflineFallback",offlineFallback}};
  }
  ModelCandidate LocalCandidate(string code){
   var pair=downloaded.FirstOrDefault(record=>record.Package!=null&&
    string.Equals(record.Code,code,StringComparison.OrdinalIgnoreCase));
   if(pair==null)return null;
   var package=pair.Package;
   return new ModelCandidate{Code=code,
    Model=!string.IsNullOrEmpty(package.ManufacturerPart)?package.ManufacturerPart:package.SymbolName,
    Package=package.PackageName,Description=package.Description,
    Highlight="本机已下载",HasLibrary=true};
  }
  void RecordSearchHistory(string validated){
   /* 现版 local.34：只记在线源显式提交且校验通过的搜索，上限 20；
      保存失败只记日志，不阻断搜索。 */
   settings.SearchHistory=UserSettings.AddSearchHistory(settings.SearchHistory,validated);
   try{settings.Save();}
   catch(Exception error){UserLog.Write("Save search history",error);}
  }
  internal object History(){
   return new Dictionary<string,object>{
    {"Items",UserSettings.NormalizeSearchHistory(settings.SearchHistory)}};
  }
  internal object ClearHistory(){
   settings.SearchHistory=new string[0];
   try{settings.Save();}
   catch(Exception error){UserLog.Write("Clear search history",error);throw;}
   return History();
  }

  /* ---- 详情 ---- */
  internal object Detail(string code){
   WaitLoaded();
   code=LibraryStore.Normalize(code);
   ModelCandidate item;
   lock(gate)candidateCache.TryGetValue(code,out item);
   if(item==null){
    var page=ModelSearchClient.Search(code,1,CancellationToken.None,
                                      ModelSearchClient.CodePageSize,null);
    item=page.Items.FirstOrDefault(candidate=>
     string.Equals(candidate.Code,code,StringComparison.OrdinalIgnoreCase));
    if(item==null)item=LocalCandidate(code);
    if(item==null)throw new IOException("未找到 "+code+"，请核对立创编号。");
    lock(gate)candidateCache[code]=item;
   }
   /* 替代料懒加载口径：空/失败不打扰主流程，只隐藏页签。 */
   AlternativePart[] alternatives=new AlternativePart[0];
   try{alternatives=AlternativesClient.Fetch(code,CancellationToken.None);}
   catch(Exception error){UserLog.Write("Alternatives "+code,error);}
   var pair=downloaded.Where(row=>string.Equals(row.Code,code,
    StringComparison.OrdinalIgnoreCase)).ToArray();
   var result=CandidateDto(item);
   result["Alternatives"]=alternatives.Select(part=>new Dictionary<string,object>{
    {"Code",part.Code},{"Model",part.Model},{"Brand",part.Brand},
    {"Package",part.Package},{"Description",part.Description},
    {"Catalog",part.Catalog}}).ToArray();
   result["Resources"]=new[]{
    ResourceDto(code,PartResource.Symbol),ResourceDto(code,PartResource.Footprint),
    ResourceDto(code,PartResource.Model3d),ResourceDto(code,PartResource.Datasheet)};
   result["DownloadedRecords"]=pair.Select(RecordDto).ToArray();
   result["ShopUrl"]=!string.IsNullOrEmpty(item.ProductId)?"https://item.szlcsc.com/"+item.ProductId+".html":"";
   return result;
  }

  /* ---- 预览几何（转换器 --preview-geometry 原样转发） ---- */
  internal object Preview(string code){
   code=LibraryStore.Normalize(code);
   var data=PreviewLoader.Load(converter,Path.Combine(store.Root,"SourceCache"),
                               code,CancellationToken.None);
   if(!string.IsNullOrEmpty(data.RawJson))
    return new JavaScriptSerializer{MaxJsonLength=32*1024*1024,RecursionLimit=128}
     .DeserializeObject(data.RawJson);
   return data;
  }

  /* ---- 获取/下载（现版 AcquireComponent 的后台部分） ---- */
  internal object Download(string code,bool refresh,bool include3d){
   WaitLoaded();
   code=LibraryStore.Normalize(code);
   using(EnterBusy("获取元件")){
    ThrowIfUnsavedLibrary("获取元件");
    var fetched=Fetch(code,refresh,include3d);
    return FetchDto(code,fetched);
   }
  }
  FetchResult Fetch(string code,bool refresh,bool include3d){
   var currentStore=store;
   var style=SymbolAppearance.Effective(settings.Appearance);
   bool request3d=include3d||settings.Download3dByDefault;
   var fetched=currentStore.Fetch(code,converter,refresh,CancellationToken.None,
    delegate(string message){UserLog.Write("Fetch "+code+": "+message);},style,request3d);
   lock(gate){
    downloaded=downloaded.Where(record=>record.Code!=code)
     .Concat(fetched.Records).OrderBy(record=>record.Code)
     .ThenBy(record=>record.Kind).ToArray();
    InvalidateStateIndex();
   }
   /* 描述补全（现版 StartDescriptionFetch）：失败只记日志。 */
   try{
    var record=fetched.Records[0];
    if(record.Package!=null&&(refresh||record.Package.DescriptionRefreshRequired||
       record.Package.DescriptionVersion!="product-cn-1")){
     var updated=currentStore.EnrichDescription(record,converter,
                                                CancellationToken.None,refresh);
     if(updated!=null)lock(gate){
      foreach(var row in downloaded)
       if(row.Code==updated.Code&&row.Package!=null&&
          row.Package.RelativeFolder==updated.RelativeFolder){
        row.Description=updated.Description;row.Package=updated;
       }
     }
    }
   }catch(Exception error){UserLog.Write("Description enrichment",error);}
   return fetched;
  }
  Dictionary<string,object> FetchDto(string code,FetchResult fetched){
   var package=fetched.Records[0].Package;
   return new Dictionary<string,object>{
    {"Code",code},{"Reused",fetched.Reused},
    {"Records",fetched.Records.Select(RecordDto).ToArray()},
    {"SymbolName",package==null?null:package.SymbolName},
    {"FootprintName",package==null?null:package.FootprintName},
    {"Model3dStatus",package==null?null:package.Model3dStatus},
    {"Model3dLabel",package==null?"":package.Model3dLabel},
    {"Warning",package==null?"":package.Warning}};
  }

  /* ---- Designator 覆盖（现版 CommitDesignator 口径） ---- */
  internal static string SanitizeDesignator(string value){
   value=(value??"").Trim();
   if(value.Length>16)value=value.Substring(0,16);
   foreach(char c in value)
    if(!(char.IsLetterOrDigit(c)||c=='?'||c=='_'||c=='-'||c=='.'))return null;
   return value;
  }
  void SaveDesignator(string code,string value,string original){
   string clean=SanitizeDesignator(value);
   if(clean==null)
    throw new ArgumentException("Designator 只能含字母、数字、?、_、-、.");
   if(string.Equals(clean,original??"",StringComparison.Ordinal))clean="";
   if(settings.Designators==null)settings.Designators=new Dictionary<string,string>();
   if(string.IsNullOrEmpty(clean))settings.Designators.Remove(code);
   else settings.Designators[code]=clean;
   UnifiedLibrary.DesignatorOverrides=settings.Designators;
   settings.Save();
  }

  /* ---- 放置（现版 RequestPlace + Plugin.PlaceRecord 的编排） ---- */
  internal object Place(string code,string kind,string designator){
   WaitLoaded();
   code=LibraryStore.Normalize(code);
   string recordKind=kind=="footprint"?"Footprint":"Symbol";
   using(EnterBusy("放置元件")){
    if(designator!=null){
     ModelCandidate known;
     lock(gate)candidateCache.TryGetValue(code,out known);
     SaveDesignator(code,designator,known==null?null:known.Designator);
    }
    var record=downloaded.FirstOrDefault(row=>row.Kind==recordKind&&
     string.Equals(row.Code,code,StringComparison.OrdinalIgnoreCase));
    if(record==null||!string.IsNullOrWhiteSpace(record.ValidationError)){
     /* 未下载或校验失败：先获取再放置（现版在线放置口径）。 */
     ThrowIfUnsavedLibrary("获取元件");
     var fetched=Fetch(code,false,false);
     record=fetched.Records.First(row=>row.Kind==recordKind);
    }
    if(!string.IsNullOrWhiteSpace(record.ValidationError))
     throw new IOException("请重新获取此元件："+record.ValidationError);
    return RequestPlace(record);
   }
  }
  object RequestPlace(LibraryRecord record){
   if(PlaceRequested==null)throw new InvalidOperationException("放置通道未就绪。");
   bool preparedHost=UnifiedLibrary.Enabled&&HostLibraryRefresh.Available;
   if(record.Package==null||PlacementContext==null||!preparedHost){
    OnUi(delegate{PlaceRequested(record);return null;});
    return PlaceDto(record,null);
   }
   string context=(string)OnUi(delegate{return PlacementContext(record.Kind);});
   string project=HostLibraryRefresh.ProjectPath(context,record.Kind);
   ThrowIfUnsavedLibrary("放置元件",context,project);
   var files=LibraryStore.CopyToProject(record,project);
   var placed=(LibraryRecord)OnUi(delegate{
    if(!string.Equals(context,PlacementContext(record.Kind),StringComparison.Ordinal))
     throw new InvalidOperationException("当前文档、工程或元件已改变，请重新放置。");
    hostLibraryRefresh.Refresh(files,null,context);
    try{hostLibraryRefresh.CloseLibraryDocuments(
     context,project,Path.Combine(store.Root,"Unified"));}
    catch(Exception error){UserLog.Write("Close library documents after refresh",error);}
    if(!string.Equals(context,PlacementContext(record.Kind),StringComparison.Ordinal))
     throw new InvalidOperationException("当前文档、工程或元件已改变，请重新放置。");
    var target=files.PlacementName!=null?record.ForProjectPart(files.PlacementName)
     :files.ActualName!=null?record.ForActualName(files.ActualName):record;
    PlaceRequested(target);
    return target;
   });
   return PlaceDto(placed,files);
  }
  static Dictionary<string,object> PlaceDto(LibraryRecord record,ProjectFiles files){
   return new Dictionary<string,object>{
    {"Placed",true},{"Code",record.Code},{"Kind",record.Kind},
    {"Name",record.Name},
    {"AutoAdoptedCodes",files==null?new string[0]:
     files.AutoAdoptedCodes??new string[0]},
    {"Message",files!=null&&files.AutoAdoptedCodes!=null&&
     files.AutoAdoptedCodes.Length>0
     ?"已自动采纳 "+string.Join("、",files.AutoAdoptedCodes)+" 的修改，修正版已生效。"
     :"在画布点击位置；按 Esc 结束放置。"}};
  }

  /* ---- 打开库文件（现版 RequestOpenLibrary） ---- */
  internal object OpenLibrary(string code,string kind){
   WaitLoaded();
   code=LibraryStore.Normalize(code);
   string recordKind=kind=="footprint"?"Footprint":"Symbol";
   using(EnterBusy("查看库")){
    var record=downloaded.FirstOrDefault(row=>row.Kind==recordKind&&
     string.Equals(row.Code,code,StringComparison.OrdinalIgnoreCase));
    if(record==null)throw new IOException("本机还没有 "+code+"，请先下载。");
    if(OpenRequested==null)throw new InvalidOperationException("打开库通道未就绪。");
    LibraryRecord target=record;
    if(record.Package!=null&&UnifiedLibrary.Enabled){
     ThrowIfUnsavedLibrary("查看库");
     target=UnifiedLibrary.ViewRecord(record);
    }
    OnUi(delegate{OpenRequested(target);return null;});
    return new Dictionary<string,object>{
     {"Opened",true},{"Code",code},{"Kind",recordKind},{"FilePath",target.FilePath},
     {"Message","查看库文件后，请重新激活目标原理图或 PCB 再放置。"}};
   }
  }

  /* ---- 删除下载缓存 / 修复 / 采纳（现版设置页动作） ---- */
  internal object DeleteDownloaded(string[] codes){
   WaitLoaded();
   if(codes==null||codes.Length==0)throw new ArgumentException("请选择要删除的元件。");
   using(EnterBusy("删除缓存")){
    ThrowIfUnsavedLibrary("删除缓存");
    var removed=store.DeleteDownloadedBatch(codes,CancellationToken.None,
     delegate(string message){UserLog.Write("Delete cache: "+message);});
    var deleted=new HashSet<string>(removed.DeletedCodes,StringComparer.OrdinalIgnoreCase);
    lock(gate){
     downloaded=downloaded.Where(row=>!deleted.Contains(row.Code)).ToArray();
     InvalidateStateIndex();
    }
    return new Dictionary<string,object>{
     {"DeletedCodes",removed.DeletedCodes},{"FailedCodes",removed.FailedCodes},
     {"Errors",removed.Errors},{"ResidualPaths",removed.ResidualPaths},
     {"Versions",removed.Versions},{"Cancelled",removed.Cancelled},
     {"UnifiedError",removed.UnifiedError}};
   }
  }
  internal object RepairDownloaded(){
   WaitLoaded();
   using(EnterBusy("修复总库")){
    ThrowIfUnsavedLibrary("修复总库");
    string backup=UnifiedLibrary.RepairDownloaded(store,CancellationToken.None,null);
    ReloadAndWait();
    return new Dictionary<string,object>{
     {"BackupPath",backup},
     {"Message","原总库已备份到："+backup+"。请重新放置元件；已有 PCB 元件需要在 AD 中更新封装。"}};
   }
  }
  static Dictionary<string,object> ChangeDto(UnifiedLibrary.LibraryChange change){
   return new Dictionary<string,object>{
    {"Code",change.Code},{"SymbolName",change.SymbolName},
    {"FootprintName",change.FootprintName},{"Status",change.Status},
    {"SymbolChanged",change.SymbolChanged},{"FootprintChanged",change.FootprintChanged}};
  }
  internal object DetectEdits(string scope){
   WaitLoaded();
   UnifiedLibrary.LibraryChange[] changes;
   if(scope=="project"){
    string project=CurrentProjectPath();
    if(project==null)
     throw new InvalidOperationException("请先在 AD 中激活目标工程的原理图或 PCB，再采纳工程总库修改。");
    changes=UnifiedLibrary.DetectProjectEdits(store,project,CancellationToken.None,null);
   }else changes=UnifiedLibrary.DetectGlobalEdits(store,CancellationToken.None);
   return new Dictionary<string,object>{
    {"Scope",scope=="project"?"project":"global"},
    {"Changes",changes.Select(ChangeDto).ToArray()},
    {"Modified",changes.Where(c=>c.Status=="modified").Select(ChangeDto).ToArray()},
    {"Missing",changes.Where(c=>c.Status=="only-in-baseline").Select(ChangeDto).ToArray()}};
  }
  internal object AdoptEdits(string scope){
   WaitLoaded();
   using(EnterBusy("采纳修改")){
    ThrowIfUnsavedLibrary(scope=="project"?"采纳工程总库修改":"采纳总库修改");
    string[] adopted;
    if(scope=="project"){
     string project=CurrentProjectPath();
     if(project==null)
      throw new InvalidOperationException("请先在 AD 中激活目标工程的原理图或 PCB，再采纳工程总库修改。");
     adopted=UnifiedLibrary.AdoptProjectEdits(store,project,CancellationToken.None,null);
    }else adopted=UnifiedLibrary.AdoptGlobalEdits(store,CancellationToken.None,null);
    ReloadAndWait();
    return new Dictionary<string,object>{
     {"Scope",scope=="project"?"project":"global"},{"AdoptedCodes",adopted},
     {"Message","已采纳 "+adopted.Length+" 个器件："+string.Join("、",adopted)+
      "。总库已重建，修正版会在后续更新中继续使用。请重新放置元件确认。"}};
   }
  }

  /* ---- 本地库扫描（现版 StartLocalScan） ---- */
  internal object ScanLocal(string[] roots,bool force){
   WaitLoaded();
   if(roots==null||roots.Length==0)roots=settings.LocalLibraryRoots;
   if(roots==null||roots.Length==0){
    string picked=PickFolder("选择本地元件库总目录。自动扫描子目录中的 SchLib、PcbLib 和 IntLib，不需要制作索引。",
                             store.Root);
    if(picked==null)return new Dictionary<string,object>{{"Cancelled",true}};
    roots=new[]{new LibraryStore(picked).Root};
   }
   using(EnterBusy("扫描本地库")){
    var selectedRoots=roots.Select(root=>new LibraryStore(root).Root).Distinct(
     StringComparer.OrdinalIgnoreCase).ToArray();
    var timer=Stopwatch.StartNew();
    var built=AutomaticLocalIndex.Build(selectedRoots,converter,CancellationToken.None,
     delegate(string message){UserLog.Write("Local scan: "+message);},
     settings.LocalIndex,force);
    var replacement=CopySettings(settings);
    replacement.LocalIndex=built.IndexPath;
    replacement.LocalLibraryRoots=selectedRoots;
    replacement.Save();settings=replacement;
    lock(gate){local=built.Records;localCatalog=built.Catalog;InvalidateStateIndex();}
    UserLog.Write("Local index published: files="+built.Data.ScannedFiles+
     " records="+(localCatalog==null?local.Length:localCatalog.Count)+
     " preview="+local.Length+" cache_hits="+built.Data.CacheHits+
     " elapsed_ms="+timer.ElapsedMilliseconds);
    return new Dictionary<string,object>{
     {"Cancelled",false},{"Roots",selectedRoots},{"IndexPath",built.IndexPath},
     {"Records",localCatalog==null?local.Length:localCatalog.Count},
     {"ScannedFiles",built.Data.ScannedFiles},{"CacheHits",built.Data.CacheHits},
     {"Warnings",built.Data.Warnings??new string[0]}};
   }
  }
  string PickFolder(string description,string initial){
   if(FolderPicker==null)
    throw new InvalidOperationException("文件夹对话框未就绪。");
   return (string)OnUi(delegate{return FolderPicker(description,initial);});
  }
  internal object PickFolderDialog(string description,string initial){
   string picked=PickFolder(
    string.IsNullOrWhiteSpace(description)?"选择文件夹":description,
    string.IsNullOrWhiteSpace(initial)?store.Root:initial);
   return new Dictionary<string,object>{
    {"Cancelled",picked==null},{"Path",picked}};
  }

  /* ---- 设置 ---- */
  static UserSettings CopySettings(UserSettings source){
   return new UserSettings{
    Theme=source.Theme,Toolbar=source.Toolbar,Layout=source.Layout,
    UsageNoticeVersion=source.UsageNoticeVersion,LibraryRoot=source.LibraryRoot,
    LocalIndex=source.LocalIndex,LocalLibraryRoots=source.LocalLibraryRoots,
    Appearance=source.Appearance,Download3dByDefault=source.Download3dByDefault,
    AutoAdoptEdits=source.AutoAdoptEdits,Designators=source.Designators,
    SearchHistory=source.SearchHistory};
  }
  internal object GetSettings(){
   return new Dictionary<string,object>{
    {"Settings",settings},
    {"UpdateState",new Dictionary<string,object>{
     {"Automatic",updateState.Automatic},{"IncludeBeta",updateState.IncludeBeta},
     {"LastAttemptUtc",updateState.LastAttemptUtc},
     {"NotifiedVersion",updateState.NotifiedVersion}}},
    {"Version",ReleaseInfo.Version},{"DisplayVersion",ReleaseInfo.DisplayVersion},
    {"HostTarget",ReleaseInfo.HostTarget},{"AdMajor",ReleaseInfo.AdMajor},
    {"ProfileRoot",ReleaseInfo.ProfileRoot},
    {"DefaultLibraryRoot",ReleaseInfo.DefaultLibraryRoot},
    {"DistributionRoot",distribution},{"Warning",loadWarning}};
  }
  internal object SetSettings(UserSettings next,Dictionary<string,object> update){
   if(next==null)throw new ArgumentException("设置内容缺失。");
   if(string.IsNullOrWhiteSpace(next.LibraryRoot)||!Path.IsPathRooted(next.LibraryRoot))
    throw new ArgumentException("请选择完整的库目录路径。");
   next.LibraryRoot=Path.GetFullPath(next.LibraryRoot);
   next.Appearance=SymbolAppearance.Effective(next.Appearance);
   next.Theme=UiTheme.Effective(next.Theme);
   next.Toolbar=ToolbarLayout.Effective(next.Toolbar);
   next.Layout=PanelLayout.Effective(next.Layout);
   if(next.LocalLibraryRoots==null)next.LocalLibraryRoots=new string[0];
   if(next.Designators==null)next.Designators=new Dictionary<string,string>();
   foreach(string key in next.Designators.Keys.ToArray()){
    string clean=SanitizeDesignator(next.Designators[key]);
    if(string.IsNullOrEmpty(clean))next.Designators.Remove(key);
    else next.Designators[key]=clean;
   }
   next.SearchHistory=UserSettings.NormalizeSearchHistory(next.SearchHistory);
   bool rootChanged=!string.Equals(next.LibraryRoot,store.Root,
                                  StringComparison.OrdinalIgnoreCase);
   if(rootChanged){
    /* 现版 ChangeRoot：建目录 + 写探针确认可写，已有下载不搬移。 */
    Directory.CreateDirectory(next.LibraryRoot);
    string probe=Path.Combine(next.LibraryRoot,".libris-"+Guid.NewGuid().ToString("N"));
    using(File.Create(probe)){}
    File.Delete(probe);
   }
   bool rootsChanged=!next.LocalLibraryRoots.SequenceEqual(
    settings.LocalLibraryRoots??new string[0],StringComparer.OrdinalIgnoreCase);
   next.Save();
   settings=next;
   UnifiedLibrary.AutoAdoptEnabled=settings.AutoAdoptEdits;
   UnifiedLibrary.DesignatorOverrides=settings.Designators;
   if(update!=null){
    object value;
    if(update.TryGetValue("Automatic",out value)&&value is bool)
     updateState.Automatic=(bool)value;
    if(update.TryGetValue("IncludeBeta",out value)&&value is bool)
     updateState.IncludeBeta=(bool)value;
    try{updateState.Save();}
    catch(Exception error){UserLog.Write("Save update preferences",error);}
   }
   if(rootChanged){
    store=new LibraryStore(next.LibraryRoot);
    ReloadAndWait();
   }
   var result=(Dictionary<string,object>)GetSettings();
   result["LibraryRootChanged"]=rootChanged;
   result["LocalRootsChanged"]=rootsChanged;
   return result;
  }

  /* ---- 诊断 / 更新 / 外部链接 ---- */
  internal object ExportDiagnostics(string path){
   if(string.IsNullOrWhiteSpace(path)){
    if(SaveFilePicker==null)throw new InvalidOperationException("保存对话框未就绪。");
    path=(string)OnUi(delegate{
     return SaveFilePicker("保存诊断信息",
      "Libris-feedback-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".zip");});
    if(path==null)return new Dictionary<string,object>{{"Cancelled",true}};
   }
   Diagnostics.Export(path,store.Root);
   return new Dictionary<string,object>{{"Cancelled",false},{"Path",path}};
  }
  internal object CheckUpdate(){
   var release=UpdateClient.Check(ReleaseInfo.AdMajor,CancellationToken.None,
                                  updateState.IncludeBeta);
   updateState.LastAttemptUtc=DateTime.UtcNow.ToString("o");
   try{updateState.Save();}catch(Exception error){UserLog.Write("Save update state",error);}
   if(release==null)return new Dictionary<string,object>{
    {"Available",false},{"Version",ReleaseInfo.Version}};
   bool newer=UpdateClient.IsNewer(release,ReleaseInfo.Version,updateState.IncludeBeta);
   return new Dictionary<string,object>{
    {"Available",newer},{"Version",ReleaseInfo.Version},
    {"Release",new Dictionary<string,object>{
     {"Version",release.Version},{"Date",release.Date},{"Channel",release.Channel},
     {"Notes",release.Notes},{"FileName",release.FileName},
     {"DownloadUrl",release.DownloadUri.ToString()},{"Size",release.Size},
     {"SHA256",release.SHA256},{"MinAdMajor",release.MinAdMajor},
     {"MaxAdMajor",release.MaxAdMajor}}}};
  }
  internal object OpenExternal(string url){
   Uri uri;
   if(string.IsNullOrWhiteSpace(url)||
      !Uri.TryCreate(url.Trim(),UriKind.Absolute,out uri)||
      (uri.Scheme!="https"&&uri.Scheme!="http"))
    throw new ArgumentException("只允许打开 http/https 链接。");
   Process.Start(new ProcessStartInfo(uri.ToString()){UseShellExecute=true});
   return new Dictionary<string,object>{{"Opened",true},{"Url",uri.ToString()}};
  }
 }
}
