using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LibrarySearch.Serialization;
using System.Windows.Forms;

namespace LibrarySearch {
 public sealed class ModelCandidate {
  public string Code,Model,Manufacturer,Package,Description,Catalog,Stock,Price,Highlight,ImageUrl,DatasheetUrl;
  public bool HasLibrary;
  // 详情字段（pro.lceda.cn 搜索条目实测，2026-12-14）：商品 id/图片组/
  // 阶梯价/库存单位/包装/Designator/JLCPCB 类别/参数规格/中文参数串。
  public string ProductId,StockUnit,PackageUnit,Designator,PartClass,ParamDescription;
  public string[] Images;
  public string[] Alternatives;
  public KeyValuePair<string,string>[] Specs;
  public KeyValuePair<int,string>[] PriceTiers;
  public int PackageNumber,SplitRatio,CatalogId,BrandId;
 }
 // 搜索筛选（pro.lceda.cn 实测参数：catalog=<catalogId>、brand=<brandId>、
 // standard=<封装名>、stock=1 仅有库存；排序参数接口不支持）。
 public sealed class ModelSearchOptions {
  public int CatalogId,BrandId;
  public string Standard;
  public bool InStockOnly;
  public bool Any {get{return CatalogId>0||BrandId>0||!string.IsNullOrEmpty(Standard)||InStockOnly;}}
  public string Signature {get{return CatalogId+"/"+BrandId+"/"+(Standard??"")+"/"+(InStockOnly?"1":"0");}}
 }
 public sealed class ModelSearchPage {
  public ModelCandidate[] Items;
  public int Total,Page;
  public int PageSize=ModelSearchClient.PageSize;
 }
 internal sealed class ModelSearchPageCache {
  sealed class Entry {public ModelSearchPage Page;public DateTime Expires;public long Used;}
  readonly object gate=new object();
  readonly Dictionary<string,Entry> pages=new Dictionary<string,Entry>(StringComparer.OrdinalIgnoreCase);
  readonly Func<DateTime> utcNow;readonly TimeSpan lifetime;readonly int capacity;long sequence;
  internal ModelSearchPageCache():this(()=>DateTime.UtcNow,TimeSpan.FromMinutes(5),64){}
  internal ModelSearchPageCache(Func<DateTime> clock,TimeSpan ttl,int limit){
   if(clock==null||ttl<=TimeSpan.Zero||limit<1)throw new ArgumentException("Invalid search cache policy");
   utcNow=clock;lifetime=ttl;capacity=limit;
  }
  static string Key(string query,int page,int size){return Key(query,page,size,null);}
  static string Key(string query,int page,int size,ModelSearchOptions options){return size+"/"+page+"/"+(options!=null?options.Signature:"")+"/"+query.Trim();}
  static ModelSearchPage Copy(ModelSearchPage page){return new ModelSearchPage{Page=page.Page,PageSize=page.PageSize,Total=page.Total,Items=page.Items.Select(item=>new ModelCandidate{Code=item.Code,Model=item.Model,Manufacturer=item.Manufacturer,Package=item.Package,Description=item.Description,Catalog=item.Catalog,Stock=item.Stock,Price=item.Price,Highlight=item.Highlight,ImageUrl=item.ImageUrl,DatasheetUrl=item.DatasheetUrl,HasLibrary=item.HasLibrary,ProductId=item.ProductId,StockUnit=item.StockUnit,PackageUnit=item.PackageUnit,Designator=item.Designator,PartClass=item.PartClass,ParamDescription=item.ParamDescription,Images=item.Images==null?null:(string[])item.Images.Clone(),Alternatives=item.Alternatives==null?null:(string[])item.Alternatives.Clone(),Specs=item.Specs==null?null:(KeyValuePair<string,string>[])item.Specs.Clone(),PriceTiers=item.PriceTiers==null?null:(KeyValuePair<int,string>[])item.PriceTiers.Clone(),PackageNumber=item.PackageNumber,SplitRatio=item.SplitRatio,CatalogId=item.CatalogId,BrandId=item.BrandId}).ToArray()};}
  internal ModelSearchPage Get(string query,int page,int size){return Get(query,page,size,null);}
  internal ModelSearchPage Get(string query,int page,int size,ModelSearchOptions options){
   lock(gate){Entry entry;string key=Key(query,page,size,options);if(!pages.TryGetValue(key,out entry))return null;
    if(entry.Expires<=utcNow()){pages.Remove(key);return null;}entry.Used=++sequence;return Copy(entry.Page);
   }
  }
  internal void Store(string query,int page,int size,ModelSearchPage result){Store(query,page,size,result,null);}
  internal void Store(string query,int page,int size,ModelSearchPage result,ModelSearchOptions options){
   if(result==null||result.Items==null)throw new IOException("型号搜索结果不完整。");
   var copy=Copy(result);
   lock(gate){var now=utcNow();foreach(var key in pages.Where(pair=>pair.Value.Expires<=now).Select(pair=>pair.Key).ToArray())pages.Remove(key);
    string wanted=Key(query,page,size,options);
    if(!pages.ContainsKey(wanted)&&pages.Count>=capacity)pages.Remove(pages.OrderBy(pair=>pair.Value.Used).First().Key);
    pages[wanted]=new Entry{Page=copy,Expires=now+lifetime,Used=++sequence};
   }
  }
 }
 public static class ModelSearchClient {
  /* 每页 20（local.14 恢复；2026-12-15 复测 STM32：10 条
     3.36–5.01s、20 条 3.83–4.64s，服务端 TTFB 方差盖过条数差，
     20 条不更慢）。首页与第 2 页并行预取、在途合并，翻页命中
     预取无感；总数/总页数/上一页/下一页可用性走下面纯函数。
     C 编号精确搜 10 条（结果本就少）。JLCPCB 英文接口快但为
     英文/USD/海外库存口径，中文详情与人民币价须国内接口，不换。 */
  public const int PageSize=20;
  public const int CodePageSize=10;
  public static int TotalPages(int total,int pageSize){return total<=0||pageSize<=0?0:(total+pageSize-1)/pageSize;}
  public static bool HasPreviousPage(int page){return page>1;}
  public static bool HasNextPage(int page,int pageSize,int total){return page>=1&&page<1000&&(long)page*pageSize<total;}
  public static int PageSizeFor(string keyword){return IsCode(keyword)?CodePageSize:PageSize;}
  public static bool IsCode(string value){return Regex.IsMatch((value??"").Trim(),@"\AC[0-9]{1,12}\z",RegexOptions.IgnoreCase);}
  /* 并行预取（首页+第 2 页、图片、替代料）需要同主机多连接：
     .NET Framework 默认每主机 2 条会把预取排队串行化。抬到 8，
     只升不降，不动宿主已设的更大值。 */
  internal static void EnsureConnectionLimit(){
   try{if(ServicePointManager.DefaultConnectionLimit<8)ServicePointManager.DefaultConnectionLimit=8;}catch(Exception){}
  }
  internal static void RaiseServicePointLimit(HttpWebRequest request){
   EnsureConnectionLimit();
   try{if(request.ServicePoint!=null&&request.ServicePoint.ConnectionLimit<8)request.ServicePoint.ConnectionLimit=8;}catch(Exception){}
  }
  public static string ValidateQuery(string value){
   string query=(value??"").Trim();
   if(query.Length<2||query.Length>100||query.Any(char.IsControl))throw new ArgumentException("请输入 2–100 个字符的搜索关键词。");
   return query;
  }
  static string Text(Dictionary<string,object> row,params string[] keys){
   foreach(string key in keys){object value;if(row.TryGetValue(key,out value)&&value!=null){string text=Convert.ToString(value).Trim();if(text.Length>0)return Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(text,"<[^>]*>","")),@"[\r\n\t]+"," ");}}
   return "";
  }
  static int Int(Dictionary<string,object> row,string key){
   object value;int parsed;
   return row.TryGetValue(key,out value)&&value!=null&&int.TryParse(Convert.ToString(value),out parsed)?parsed:0;
  }
  static readonly HashSet<string> SpecSkip=new HashSet<string>(StringComparer.OrdinalIgnoreCase){
   "Supplier","Supplier Part","Manufacturer","Manufacturer Part","Supplier Footprint",
   "JLCPCB Part Class","Datasheet","Add into BOM","Convert to PCB","Symbol","Footprint",
   "3D Model","3D Model Title","3D Model Transform","Name","LCSC Part Name","Designator"};
  static void FillDetail(ModelCandidate candidate,Dictionary<string,object> row){
   candidate.ProductId=Text(row,"id");
   candidate.CatalogId=Int(row,"catalogId");candidate.BrandId=Int(row,"brandId");
   candidate.StockUnit=Text(row,"stockUnit");candidate.PackageUnit=Text(row,"packageUnit");
   candidate.PackageNumber=Int(row,"packageNumber");candidate.SplitRatio=Int(row,"splitRatio");
   candidate.PartClass=Text(row,"JLCPCB Part Class");
   // image 以 "<$>" 连接多图，不能走 Text()（会剥掉尖括号标签）
   object imageRaw;string images=row.TryGetValue("image",out imageRaw)&&imageRaw!=null?Convert.ToString(imageRaw):"";
   candidate.Images=images.Length==0?new string[0]:images.Split(new[]{"<$>"},StringSplitOptions.RemoveEmptyEntries).Select(url=>url.Trim()).Where(url=>url.StartsWith("http",StringComparison.OrdinalIgnoreCase)).ToArray();
   candidate.ImageUrl=candidate.Images.Length>0?candidate.Images[0]:"";
   string pdf=Text(row,"pdfFileUrl");
   // pdfFileUrl 是站内相对路径，PDF 实际托管在 atta.szlcsc.com。
   // 拼到 item.szlcsc.com 上同一路径只会返回 {"code":403} 的 JSON，浏览器里就是「打不开」。
   if(pdf.StartsWith("//"))pdf="https:"+pdf;
   else if(pdf.StartsWith("/"))pdf="https://atta.szlcsc.com"+pdf;
   candidate.DatasheetUrl=pdf;
   var tiers=new List<KeyValuePair<int,string>>();
   object raw;
   if(row.TryGetValue("priceList",out raw)&&raw is object[]){
    foreach(var entry in (object[])raw){
     var tier=entry as Dictionary<string,object>;if(tier==null)continue;
     string price=Text(tier,"price");if(price.Length==0)continue;
     tiers.Add(new KeyValuePair<int,string>(Int(tier,"startNumber"),price));
    }
   }
   candidate.PriceTiers=tiers.OrderBy(tier=>tier.Key).ToArray();
   if(candidate.Price.Length==0&&candidate.PriceTiers.Length>0)candidate.Price=candidate.PriceTiers[0].Value;
   candidate.Specs=new KeyValuePair<string,string>[0];
   if(row.TryGetValue("device_info",out raw)){
    var info=raw as Dictionary<string,object>;
    if(info!=null){
     candidate.ParamDescription=Text(info,"description");
     object attrs;
     if(info.TryGetValue("attributes",out attrs)&&attrs is Dictionary<string,object>){
      var attributes=(Dictionary<string,object>)attrs;
      candidate.Designator=Text(attributes,"Designator");
      if(candidate.DatasheetUrl.Length==0)candidate.DatasheetUrl=Text(attributes,"Datasheet");
      candidate.Specs=attributes.Where(pair=>!SpecSkip.Contains(pair.Key)&&pair.Value!=null)
       .Select(pair=>new KeyValuePair<string,string>(pair.Key,Convert.ToString(pair.Value).Trim()))
       .Where(pair=>pair.Value.Length>0).ToArray();
     }
    }
   }
  }
  public static ModelSearchPage Parse(string json,int page){return Parse(json,page,PageSize);}
  public static ModelSearchPage Parse(string json,int page,int pageSize){
   var root=new JavaScriptSerializer{MaxJsonLength=16*1024*1024,RecursionLimit=128}.DeserializeObject(json) as Dictionary<string,object>;
   object raw;int status;
   if(root==null||!root.TryGetValue("code",out raw)||!int.TryParse(Convert.ToString(raw),out status)||status!=200)throw new IOException("暂时无法搜索，请稍后重试，或直接输入立创料号。");
   if(!root.TryGetValue("result",out raw))throw new IOException("型号搜索结果格式已变化。");
   var result=raw as Dictionary<string,object>;
   if(result==null||!result.TryGetValue("productList",out raw)||!(raw is object[]))throw new IOException("型号搜索结果格式已变化。");
   var items=new List<ModelCandidate>();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   foreach(var item in (object[])raw){
    var row=item as Dictionary<string,object>;if(row==null)continue;
    string code=Text(row,"code","number").ToUpperInvariant();if(!IsCode(code)||!seen.Add(code))continue;
    string available=Text(row,"hasDevice");
    var candidate=new ModelCandidate{Code=code,Model=Text(row,"model","mpn"),Manufacturer=Text(row,"brandName","manufacturer"),Package=Text(row,"standard","package"),Description=Text(row,"name","desc"),Catalog=Text(row,"catalogName","catalog","categoryName"),Stock=Text(row,"stockNumber","stock","inventory"),Price=Text(row,"price","minPrice","unitPrice"),Highlight=Text(row,"highlightDesc","highlight"),HasLibrary=available.Length>0&&!available.Equals("false",StringComparison.OrdinalIgnoreCase)&&available!="0"};
    FillDetail(candidate,row);
    items.Add(candidate);
   }
   int total;if(!result.TryGetValue("total",out raw)||!int.TryParse(Convert.ToString(raw),out total)||total<0)throw new IOException("型号搜索结果缺少总数，请稍后重试。");
   return new ModelSearchPage{Items=items.Take(pageSize).ToArray(),Total=total,Page=page,PageSize=pageSize};
  }
  public static ModelSearchPage Search(string keyword,int page,CancellationToken cancellation){return Search(keyword,page,cancellation,PageSize);}
  public static string BuildUrl(string keyword,int page,int pageSize,ModelSearchOptions options){
   var url=new StringBuilder("https://pro.lceda.cn/api/eda/product/search?keyword=");
   url.Append(Uri.EscapeDataString(keyword)).Append("&type=3&currPage=").Append(page).Append("&pageSize=").Append(pageSize);
   if(options!=null){
    if(options.CatalogId>0)url.Append("&catalog=").Append(options.CatalogId);
    if(options.BrandId>0)url.Append("&brand=").Append(options.BrandId);
    if(!string.IsNullOrEmpty(options.Standard))url.Append("&standard=").Append(Uri.EscapeDataString(options.Standard));
    if(options.InStockOnly)url.Append("&stock=1");
   }
   return url.ToString();
  }
  public static ModelSearchPage Search(string keyword,int page,CancellationToken cancellation,int pageSize){return Search(keyword,page,cancellation,pageSize,null);}
  public static ModelSearchPage Search(string keyword,int page,CancellationToken cancellation,int pageSize,ModelSearchOptions options){
   if(pageSize<10||pageSize>100)throw new ArgumentOutOfRangeException("pageSize");
   keyword=ValidateQuery(keyword);if(page<1||page>1000)throw new ArgumentOutOfRangeException("page");cancellation.ThrowIfCancellationRequested();
   // Older .NET host applications may retain a TLS 1.0 default. Preserve their flags and enable TLS 1.2.
   ServicePointManager.SecurityProtocol|=SecurityProtocolType.Tls12;
   var request=(HttpWebRequest)WebRequest.Create(BuildUrl(keyword,page,pageSize,options));
   RaiseServicePointLimit(request);
   request.Method="GET";request.UserAgent="Mozilla/5.0 Libris/"+ReleaseInfo.Version;request.Accept="application/json";request.Timeout=25000;request.ReadWriteTimeout=25000;request.AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate;
   try{
    using(cancellation.Register(request.Abort))using(var response=(HttpWebResponse)request.GetResponse())using(var stream=response.GetResponseStream())using(var reader=new StreamReader(stream,Encoding.UTF8)){
     var buffer=new char[8192];var body=new StringBuilder();int count;
     while((count=reader.Read(buffer,0,buffer.Length))>0){cancellation.ThrowIfCancellationRequested();if(body.Length+count>16*1024*1024)throw new IOException("型号搜索响应过大，请缩小关键词范围。");body.Append(buffer,0,count);}
     cancellation.ThrowIfCancellationRequested();return Parse(body.ToString(),page,pageSize);
    }
   }catch(WebException error){cancellation.ThrowIfCancellationRequested();throw new IOException("搜索连接超时，请检查网络后重试。",error);}
  }
 }

 /* 替代料（立创海外站 wmsc.lcsc.com，2026-12-15 实测）：
    GET /ftps/wm/product/detail?productCode=<C编号>
    result.alternatePartList 为完整商品对象数组（C48997937 有 4 条，
    C7420318 为空数组）。只取型号/C编号/品牌/封装/参数，
    海外库存与价格口径不同，不展示。 */
 public sealed class AlternativePart {
  public string Code,Model,Brand,Package,Description,Catalog;
 }
 public static class AlternativesClient {
  static readonly Dictionary<string,AlternativePart[]> cache=new Dictionary<string,AlternativePart[]>(StringComparer.OrdinalIgnoreCase);
  static string Text(Dictionary<string,object> row,params string[] keys){
   foreach(string key in keys){object value;if(row.TryGetValue(key,out value)&&value!=null){string text=Convert.ToString(value).Trim();if(text.Length>0)return Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(text,"<[^>]*>","")),@"[\r\n\t]+"," ");}}
   return "";
  }
  public static AlternativePart[] Parse(string json){
   var root=new JavaScriptSerializer{MaxJsonLength=16*1024*1024,RecursionLimit=128}.DeserializeObject(json) as Dictionary<string,object>;
   object raw;
   if(root==null||!root.TryGetValue("result",out raw))return new AlternativePart[0];
   var result=raw as Dictionary<string,object>;
   if(result==null||!result.TryGetValue("alternatePartList",out raw)||!(raw is object[]))return new AlternativePart[0];
   var items=new List<AlternativePart>();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   foreach(var entry in (object[])raw){
    var row=entry as Dictionary<string,object>;if(row==null)continue;
    string code=Text(row,"productCode").ToUpperInvariant();
    if(!ModelSearchClient.IsCode(code)||!seen.Add(code))continue;
    items.Add(new AlternativePart{
     Code=code,Model=Text(row,"productModel"),Brand=Text(row,"brandNameEn","brandName"),
     Package=Text(row,"encapStandard"),Description=Text(row,"productDescEn","productIntroEn"),
     Catalog=Text(row,"catalogName")});
   }
   return items.ToArray();
  }
  public static AlternativePart[] Fetch(string code,CancellationToken cancellation){
   if(!ModelSearchClient.IsCode(code))return new AlternativePart[0];
   code=code.Trim().ToUpperInvariant();
   lock(cache){AlternativePart[] hit;if(cache.TryGetValue(code,out hit))return hit;}
   ServicePointManager.SecurityProtocol|=SecurityProtocolType.Tls12;
   var request=(HttpWebRequest)WebRequest.Create("https://wmsc.lcsc.com/ftps/wm/product/detail?productCode="+Uri.EscapeDataString(code));
   ModelSearchClient.RaiseServicePointLimit(request);
   request.Method="GET";request.UserAgent="Mozilla/5.0 Libris/"+ReleaseInfo.Version;
   request.Accept="application/json";request.Timeout=15000;request.ReadWriteTimeout=15000;
   request.AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate;
   using(cancellation.Register(request.Abort))
   using(var response=(HttpWebResponse)request.GetResponse())
   using(var stream=response.GetResponseStream())
   using(var reader=new StreamReader(stream,Encoding.UTF8)){
    var buffer=new char[8192];var body=new StringBuilder();int count;
    while((count=reader.Read(buffer,0,buffer.Length))>0){
     cancellation.ThrowIfCancellationRequested();
     if(body.Length+count>16*1024*1024)throw new IOException("替代料响应过大。");
     body.Append(buffer,0,count);
    }
    var items=Parse(body.ToString());
    lock(cache)cache[code]=items;
    return items;
   }
  }
  internal static void ClearCacheForTests(){lock(cache)cache.Clear();}
 }

 /* 产品图缓存：内存 LRU（字节，32 条）+ 磁盘 LRU（按 URL 哈希，
    上限 200 个文件），切图/重选同一器件不再重复下载。 */
 internal static class ProductImageCache {
  internal const int MemoryCapacity=32,DiskCapacity=200;
  static readonly object gate=new object();
  static readonly Dictionary<string,byte[]> memory=new Dictionary<string,byte[]>(StringComparer.Ordinal);
  static readonly List<string> order=new List<string>();
  internal static Func<string> DirectoryOverride=null;
  static string Folder {
   get{
    string folder=DirectoryOverride!=null?DirectoryOverride():Path.Combine(ReleaseInfo.ProfileRoot,"ImageCache");
    return folder;
   }
  }
  internal static string DiskPath(string url){
   using(var sha=System.Security.Cryptography.SHA256.Create()){
    byte[] hash=sha.ComputeHash(Encoding.UTF8.GetBytes(url??""));
    var name=new StringBuilder();
    foreach(byte b in hash)name.Append(b.ToString("x2"));
    return Path.Combine(Folder,name.ToString()+".img");
   }
  }
  static void Remember(string url,byte[] bytes){
   lock(gate){
    memory[url]=bytes;order.Remove(url);order.Add(url);
    while(order.Count>MemoryCapacity){string oldest=order[0];order.RemoveAt(0);memory.Remove(oldest);}
   }
  }
  /* 返回字节与来源（memory/disk/network）；失败抛异常由调用方兜底。 */
  internal static byte[] Load(string url,CancellationToken cancellation,out string source){
   lock(gate){
    byte[] hit;
    if(memory.TryGetValue(url,out hit)){order.Remove(url);order.Add(url);source="memory";return hit;}
   }
   string path=null;
   try{
    path=DiskPath(url);
    if(File.Exists(path)){
     byte[] bytes=File.ReadAllBytes(path);
     if(bytes.Length>0){
      try{File.SetLastWriteTimeUtc(path,DateTime.UtcNow);}catch(Exception){}
      Remember(url,bytes);source="disk";return bytes;
     }
    }
   }catch(Exception){}
   ServicePointManager.SecurityProtocol|=SecurityProtocolType.Tls12;
   var request=(HttpWebRequest)WebRequest.Create(url);
   ModelSearchClient.RaiseServicePointLimit(request);
   request.UserAgent="Mozilla/5.0 Libris/"+ReleaseInfo.Version;request.Timeout=15000;
   request.AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate;
   byte[] downloaded;
   using(cancellation.Register(delegate{try{request.Abort();}catch(Exception){}}))
   using(var response=(HttpWebResponse)request.GetResponse())
   using(var stream=response.GetResponseStream())
   using(var memoryStream=new MemoryStream()){
    stream.CopyTo(memoryStream);
    downloaded=memoryStream.ToArray();
   }
   if(downloaded.Length==0)throw new IOException("图片为空。");
   Remember(url,downloaded);
   try{
    Directory.CreateDirectory(Folder);
    string temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
    File.WriteAllBytes(temporary,downloaded);
    if(File.Exists(path))File.Delete(path);
    File.Move(temporary,path);
    PruneDisk();
   }catch(Exception){}
   source="network";
   return downloaded;
  }
  static void PruneDisk(){
   try{
    var files=new DirectoryInfo(Folder).GetFiles("*.img").OrderBy(file=>file.LastWriteTimeUtc).ToArray();
    for(int i=0;i<files.Length-DiskCapacity;i++)try{files[i].Delete();}catch(Exception){}
   }catch(Exception){}
  }
  internal static int MemoryCount {get{lock(gate)return memory.Count;}}
  internal static void ClearMemoryForTests(){lock(gate){memory.Clear();order.Clear();}}
 }
}
