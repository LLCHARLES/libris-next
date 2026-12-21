using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Diagnostics;
using System.Collections.Generic;
using System.Security.Cryptography;

namespace LibrarySearch {
 internal static class UnifiedLibrary {
  static readonly object gate=new object();static string converter;
  // Auto-adopt (local prototype): hand edits to the global/project total are
  // adopted into Overrides on the next placement, no settings click needed.
  internal static bool AutoAdoptEnabled=true;
  static readonly Dictionary<string,string> hashCache=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
  static bool MatchesCached(string path,string hash){
   if(hash==null||!File.Exists(path))return false;
   var info=new FileInfo(path);string stamp=info.Length+"|"+info.LastWriteTimeUtc.Ticks,seen;
   lock(hashCache){if(hashCache.TryGetValue(path,out seen)&&seen.StartsWith(stamp+"|"))return seen.Substring(stamp.Length+1).Equals(hash,StringComparison.OrdinalIgnoreCase);}
   string actual=LibraryStore.Hash(path);
   lock(hashCache)hashCache[path]=stamp+"|"+actual;
   return actual.Equals(hash,StringComparison.OrdinalIgnoreCase);
  }
  // True only when both files exist and differ from the recorded hashes
  // (i.e. hand-edited). Missing state/files are not auto-adoptable.
  static bool IsHandEdited(string folder,out State state){
   state=null;
   try{Recover(folder);state=ReadState(folder);}catch(Exception error){UserLog.Write("Auto-adopt state check "+folder,error);return false;}
   if(state==null)return false;
   string sch=Library(folder,true),pcb=Library(folder,false);
   if(!File.Exists(sch)||!File.Exists(pcb))return false;
   return !MatchesCached(sch,state.SymbolHash)||!MatchesCached(pcb,state.FootprintHash);
  }
  // Blocking changes for auto-adopt: anything that is not a plain modified
  // component with an LCSC code (only-in-edited / only-in-baseline / rename).
  // Project totals only hold components placed in that project, so against
  // the global baseline most components are only-in-baseline; that is not a
  // deletion and must not block project adoption.
  static bool HasBlockingChanges(LibraryChange[] changes,bool ignoreOnlyInBaseline=false){
   foreach(var change in changes){
    if(change.Status=="unchanged")continue;
    if(ignoreOnlyInBaseline&&change.Status=="only-in-baseline")continue;
    if(change.Status=="modified"&&!string.IsNullOrEmpty(change.Code))continue;
    UserLog.Write("Auto-adopt skipped, non-adoptable change: "+(change.Code??change.SymbolName)+" status="+change.Status);
    return true;
   }
   return false;
  }
  internal static bool Enabled {get{return !string.IsNullOrWhiteSpace(converter);}}
  internal static void Configure(string executable){converter=File.Exists(executable)?Path.GetFullPath(executable):null;}
  // Human library names (2026-12-12): symbol = pure model, footprint =
  // source footprint name. The LCSC code lives in the symbol's
  // "LCSC Part" parameter, which adoption reads for identity; legacy LS_
  // names remain only as a fallback when no usable model/source name is
  // known, and old libraries carrying them are still recognised.
  static string CleanLibraryName(string name){
   if(string.IsNullOrWhiteSpace(name))return null;
   string cleaned=Regex.Replace(name.Trim(),@"[|/\\\u0000-\u001f]","_").Trim('_','.',' ');
   if(cleaned.Length==0||cleaned.Any(c=>c>127))return null;
   return cleaned;
  }
  internal static string SymbolName(LibraryPackage p){
   string model=CleanLibraryName(p.ManufacturerPart)??CleanLibraryName(p.SymbolName);
   if(model!=null)return model;
   if(p.SymbolHash==null||p.SymbolHash.Length<12||p.FootprintHash==null||p.FootprintHash.Length<12)throw new IOException("缓存校验信息不完整，请重新获取元件。");
   return "LS_"+LibraryStore.Normalize(p.Code)+"_"+p.SymbolHash.Substring(0,12)+p.FootprintHash.Substring(0,12);
  }
  // Pure source footprint name (C0603, SMD_BD8.7-D6.2, ...). Same-name
  // merging/disambiguation happens in the converter merge, keyed by the
  // footprint content hash, so no hash suffix is baked into the name here.
  static string SourceFootprintStem(LibraryPackage package){
   foreach(string name in new[]{package.SourceFootprintName,package.PackageName}){
    if(string.IsNullOrWhiteSpace(name))continue;
    string stem=Regex.Replace(name.Trim(),@"[^A-Za-z0-9_.+()-]+","_").Trim('_','.');
    // C0603/C0805/C1206/C1812 are standard capacitor footprints, not LCSC
    // codes; only the part's own code is rejected as a footprint name.
    if(string.Equals(stem,package.Code,StringComparison.OrdinalIgnoreCase))continue;
    if(!Regex.IsMatch(stem,@"[A-Za-z]|\A[0-9]{4,6}\z")||Regex.IsMatch(stem,@"\A(?:LS_C[0-9]+_.*|P_C[0-9]+_.*|N[._]?(?:A|C)|NONE|NULL|UNKNOWN|UNSPECIFIED|PACKAGE|FOOTPRINT|DEFAULT)\z",RegexOptions.IgnoreCase))continue;
    return stem;
   }
   return null;
  }
  internal static string FootprintName(LibraryPackage p){
   string stem=SourceFootprintStem(p);
   if(stem!=null)return stem;
   if(p.FootprintHash==null||p.FootprintHash.Length<20)throw new IOException("缓存校验信息不完整，请重新获取元件。");
   return LegacyFootprintName(p);
  }
  static string LegacyFootprintName(LibraryPackage package){return "LS_"+LibraryStore.Normalize(package.Code)+"_"+package.FootprintHash.Substring(0,20);}
  public sealed class MergeInput {public string Code,SymbolName,SymbolAlias,FootprintName,FootprintAlias,SymbolPath,FootprintPath,FootprintContentHash,Designator;}
  /* Designator 编辑覆盖值（立创编号->位号），宿主从 settings 注入；
     合并时写进符号 Designator 参数，放置真正生效（local.18）。 */
  internal static System.Collections.Generic.Dictionary<string,string> DesignatorOverrides;
  static string DesignatorFor(string code){
   string value;
   if(code!=null&&DesignatorOverrides!=null&&DesignatorOverrides.TryGetValue(code,out value)&&!string.IsNullOrWhiteSpace(value))return value.Trim();
   return null;
  }
  static MergeInput DownloadedPair(LibraryPackage package,LibraryRecord[] records,string symbol,string footprint,string contentHash){
   return new MergeInput{Code=package.Code,SymbolName=package.SymbolName,SymbolAlias=symbol,FootprintName=package.FootprintName,
    FootprintAlias=footprint,SymbolPath=records[0].FilePath,FootprintPath=records[1].FilePath,FootprintContentHash=contentHash,Designator=DesignatorFor(package.Code)};
  }
  public sealed class MergedName {public string Code,SymbolName,FootprintName;}
  public sealed class MergeSummary {public int SchemaVersion,Symbols,Footprints,Models;public MergedName[] Names;}
  // User-adopted component overrides (local prototype): an edited total
  // library is diffed component by component against a baseline, changed
  // components are extracted into Overrides/<code>/ and merged ahead of the
  // downloaded originals under their original LS names.
  public sealed class LibraryChange {public string Code,SymbolName,FootprintName,Status;public bool SymbolChanged,FootprintChanged;}
  public sealed class DetectReport {public int SchemaVersion;public LibraryChange[] Changes;}
  public sealed class ExtractSummary {public int SchemaVersion,Models;public string SymbolName,FootprintName;}
  public sealed class OverrideManifest {public int SchemaVersion;public string Code,SymbolName,FootprintName,Source,AdoptedUtc,SymbolHash,FootprintHash;public bool SymbolChanged,FootprintChanged;}
  public sealed class State {public int SchemaVersion;public string Signature,SymbolHash,FootprintHash;public int Symbols,Footprints,Models;public string[] SkippedCodes;public string[] Names;}
  public sealed class Journal {public State Previous,Next;}
  sealed class ChangedLibraryException:IOException {
   internal ChangedLibraryException(string path):base("库文件与生成记录不一致，已保留原文件："+path+"。请到设置中执行“采纳总库修改”或“修复已下载总库”后重试。"){}
  }
  sealed class FolderLock:IDisposable {
   readonly Mutex mutex;
   internal FolderLock(string folder,CancellationToken token){
    mutex=new Mutex(false,"Local\\LibrisUnified_"+Digest(Path.GetFullPath(folder).ToUpperInvariant()));
    try{if(WaitHandle.WaitAny(new WaitHandle[]{mutex,token.WaitHandle})==1){mutex.Dispose();throw new OperationCanceledException(token);}}
    catch(AbandonedMutexException){} // Recover a journal left by the previous process.
   }
   public void Dispose(){mutex.ReleaseMutex();mutex.Dispose();}
  }
  static string Digest(string value){using(var hash=SHA256.Create())return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-","").ToLowerInvariant();}
  static string Library(string folder,bool symbol,string stem="Libris"){return Path.Combine(folder,stem+"."+(symbol?"SchLib":"PcbLib"));}
  static string Backup(string folder,bool symbol){return Path.Combine(folder,"rollback."+(symbol?"SchLib":"PcbLib"));}
  static string StatePath(string folder){return Path.Combine(folder,"state.json");}
  static bool IsRedirected(string path){
   try{return (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0;}
   catch(FileNotFoundException){return false;}catch(DirectoryNotFoundException){return false;}
  }
  static void CheckManagedPaths(string folder){
   // The chosen library/project root and its ancestors may legitimately be
   // junctions (moved Desktop/Documents). Only plugin-owned children are guarded.
   if(IsRedirected(folder))throw new IOException("总库子目录指向其他位置，未修改文件："+folder);
   foreach(string name in new[]{"Libris.SchLib","Libris.PcbLib","state.json","pending.json","rollback.SchLib","rollback.PcbLib"}){
    string path=Path.Combine(folder,name);if(IsRedirected(path))throw new IOException("总库文件指向其他位置，未修改文件："+path);
   }
  }
  static string ProjectFolder(string projectPath){
   string folder=Path.GetDirectoryName(Path.GetFullPath(projectPath));
   foreach(string child in new[]{"Libraries","Libris","Unified"}){
    folder=Path.Combine(folder,child);
    if(IsRedirected(folder))throw new IOException("工程库子目录指向其他位置，未修改文件："+folder);
   }
   return folder;
  }
  static bool Matches(string path,string hash){return File.Exists(path)&&hash!=null&&LibraryStore.Hash(path).Equals(hash,StringComparison.OrdinalIgnoreCase);}
  static State ReadState(string folder){var path=StatePath(folder);if(!File.Exists(path))return null;var state=Json.Read<State>(path);if(state==null||state.SchemaVersion!=1)throw new IOException("总库记录格式无效，请保留文件并导出反馈。");return state;}
  static void Recover(string folder,string stem="Libris"){
   CheckManagedPaths(folder);
   string pending=Path.Combine(folder,"pending.json");if(!File.Exists(pending))return;
   var journal=Json.Read<Journal>(pending);if(journal==null||journal.Next==null||journal.Next.SchemaVersion!=1)throw new IOException("总库回滚记录无效，请导出反馈。");
   foreach(bool symbol in new[]{false,true}){
    string path=Library(folder,symbol,stem),next=symbol?journal.Next.SymbolHash:journal.Next.FootprintHash;
    string previous=journal.Previous==null?null:(symbol?journal.Previous.SymbolHash:journal.Previous.FootprintHash);
    if(previous!=null&&Matches(path,previous))continue;
    if(File.Exists(path)&&!Matches(path,next))throw new IOException("总库文件已被外部修改，未覆盖；请导出反馈。");
    if(previous==null){if(File.Exists(path))File.Delete(path);}
    else{if(!Matches(Backup(folder,symbol),previous))throw new IOException("总库回滚副本缺失，请导出反馈。");File.Copy(Backup(folder,symbol),path,true);}
   }
   if(journal.Previous==null){if(File.Exists(StatePath(folder)))File.Delete(StatePath(folder));}
   else Json.WriteAtomic(StatePath(folder),journal.Previous);
   File.Delete(pending);foreach(bool symbol in new[]{false,true})if(File.Exists(Backup(folder,symbol)))File.Delete(Backup(folder,symbol));
  }
  static State VerifyState(string folder){
   Recover(folder);var state=ReadState(folder);
   if(state==null){if(File.Exists(Library(folder,true))||File.Exists(Library(folder,false)))throw new IOException("总库位置已有其他库文件，未覆盖。请调整保存目录或导出反馈。");}
   else foreach(bool symbol in new[]{true,false}){
    string path=Library(folder,symbol);
    if(!File.Exists(path))throw new IOException("总库文件缺失："+path);
    if(!Matches(path,symbol?state.SymbolHash:state.FootprintHash))throw new ChangedLibraryException(path);
   }
   return state;
  }
  static void Commit(string folder,string generated,State previous,State next,string stem){
   Directory.CreateDirectory(folder);
   foreach(bool symbol in new[]{false,true})if(previous!=null){
    string path=Library(folder,symbol,stem),hash=symbol?previous.SymbolHash:previous.FootprintHash;
    if(!Matches(path,hash))throw new ChangedLibraryException(path);
    File.Copy(path,Backup(folder,symbol),true);
    if(!Matches(Backup(folder,symbol),hash))throw new ChangedLibraryException(path);
   }
   string pending=Path.Combine(folder,"pending.json");Json.WriteAtomic(pending,new Journal{Previous=previous,Next=next});
   try{
    foreach(bool symbol in new[]{false,true}){
     string input=Path.ChangeExtension(generated,symbol?"SchLib":"PcbLib"),path=Library(folder,symbol,stem);
     if(previous!=null && (symbol?previous.SymbolHash:previous.FootprintHash)==(symbol?next.SymbolHash:next.FootprintHash))continue;
     if(File.Exists(path))File.Replace(input,path,null);else File.Move(input,path);
    }
    Json.WriteAtomic(StatePath(folder),next);File.Delete(pending);
   }catch{Recover(folder,stem);throw;}
   foreach(bool symbol in new[]{false,true})if(File.Exists(Backup(folder,symbol)))File.Delete(Backup(folder,symbol));
  }
  static State Build(string folder,string signature,MergeInput[] entries,State previous,CancellationToken token,Action<string> progress,string[] skippedCodes=null,string stem="Libris"){
   Directory.CreateDirectory(folder);string run=Path.Combine(folder,".m-"+Guid.NewGuid().ToString("N").Substring(0,16));Directory.CreateDirectory(run);
   try{
    string request=Path.Combine(run,"request.json"),output=Path.Combine(run,"Libris");
    // Private staging request has no readers until the process starts. Avoid
    // atomic-write suffixes here: legacy AD hosts still use MAX_PATH limits.
    File.WriteAllText(request,new LibrarySearch.Serialization.JavaScriptSerializer{MaxJsonLength=16*1024*1024}.Serialize(new {ModelNamespace=Guid.NewGuid().ToString("N"),Entries=entries}),new UTF8Encoding(false));
    if(progress!=null)progress("正在更新已下载元件总库…");
    var info=new ProcessStartInfo(converter,"--merge-libraries "+AutomaticLocalIndex.Quote(request)+" --output "+AutomaticLocalIndex.Quote(output)){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=run,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
    using(var process=Process.Start(info)){
     var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();var timer=Stopwatch.StartNew();
     try{
      while(!process.WaitForExit(100)){token.ThrowIfCancellationRequested();if(timer.Elapsed.TotalMinutes>5)throw new IOException("整理总库耗时过长，请导出反馈。");}
      token.ThrowIfCancellationRequested();string log=stderr.GetAwaiter().GetResult()+stdout.GetAwaiter().GetResult();
      UserLog.Write("Unified library exit="+process.ExitCode+" elapsed_ms="+timer.ElapsedMilliseconds+" "+log);
      if(process.ExitCode!=0)throw new IOException("总库更新未完成；原总库保留。请关闭 AD 中打开的总库文件后重试，或导出反馈。");
     }finally{try{if(!process.HasExited){process.Kill();process.WaitForExit(5000);}}catch{}}
    }
    var summary=Json.Read<MergeSummary>(output+".merged.json");if(summary==null||summary.SchemaVersion!=1||summary.Symbols<0||summary.Footprints<0||summary.Models<0)throw new IOException("总库转换结果不完整。");
    LibraryStore.CheckLibrary(output+".SchLib");LibraryStore.CheckLibrary(output+".PcbLib");
    var next=new State{SchemaVersion=1,Signature=signature,SymbolHash=LibraryStore.Hash(output+".SchLib"),FootprintHash=LibraryStore.Hash(output+".PcbLib"),Symbols=summary.Symbols,Footprints=summary.Footprints,Models=summary.Models,SkippedCodes=skippedCodes??new string[0],Names=(summary.Names??new MergedName[0]).Select(n=>n.Code+"|"+n.SymbolName+"|"+n.FootprintName).ToArray()};
    token.ThrowIfCancellationRequested();Commit(folder,output,previous,next,stem);return next;
   }finally{try{if(Directory.Exists(run))Directory.Delete(run,true);}catch(Exception error){UserLog.Write("Unified library staging cleanup",error);}}
  }
  static string Folder(LibraryStore store){return LibraryStore.ContainedPath(store.Root,"Unified");}
  static MergeInput[] CollectInputs(LibraryStore store,CancellationToken token,out string signature,out string[] skipped){
   var inputs=new List<MergeInput>();var invalid=new List<string>();var key=new StringBuilder("unified-library-9-naming\n");string index=Path.Combine(store.Root,"Index");
   foreach(var input in CollectOverrideInputs(store,key))inputs.Add(input);
   foreach(string file in Directory.Exists(index)?Directory.GetFiles(index,"C*.json").OrderBy(p=>p,StringComparer.OrdinalIgnoreCase):Enumerable.Empty<string>()){
    token.ThrowIfCancellationRequested();string code=Path.GetFileNameWithoutExtension(file);
    try{
     var package=Json.Read<LibraryPackage>(file);if(package==null||code!=package.Code)throw new IOException("已下载编号索引不匹配。");
     var records=store.Records(package,true);
     inputs.Add(DownloadedPair(package,records,SymbolName(package),FootprintName(package),package.FootprintContentHash));
     key.Append(package.Code).Append('|').Append(package.SymbolHash).Append('|').Append(package.FootprintHash).Append('|').Append(SymbolName(package)).Append('|').Append(FootprintName(package)).Append('|').Append(DesignatorFor(package.Code)??"");
     key.Append('\n');
    }catch(Exception error){
     if(error is OperationCanceledException||error is OutOfMemoryException)throw;
     invalid.Add(code);key.Append("needs-refetch|").Append(code).Append('\n');UserLog.Write("Excluded invalid downloaded pair "+code+"; original files retained",error);
    }
   }
   skipped=invalid.ToArray();signature=Digest(key.ToString());
   if(inputs.Count==0&&skipped.Length>0)throw new IOException("以下缓存需要重新获取："+string.Join("、",skipped.Take(8))+"。原文件已保留。");
   return inputs.ToArray();
  }

  static string OverridesFolder(LibraryStore store){return LibraryStore.ContainedPath(store.Root,"Overrides");}
  static MergeInput[] CollectOverrideInputs(LibraryStore store,StringBuilder key){
   var inputs=new List<MergeInput>();string root=OverridesFolder(store);
   if(!Directory.Exists(root))return inputs.ToArray();
   foreach(string folder in Directory.GetDirectories(root).OrderBy(p=>p,StringComparer.OrdinalIgnoreCase)){
    string code=Path.GetFileName(folder);
    try{
     code=LibraryStore.Normalize(code);
     var manifest=Json.Read<OverrideManifest>(Path.Combine(folder,"manifest.json"));
     string symbol=Path.Combine(folder,"Override.SchLib"),footprint=Path.Combine(folder,"Override.PcbLib");
     if(manifest==null||manifest.SchemaVersion!=1||!string.Equals(manifest.Code,code,StringComparison.OrdinalIgnoreCase))throw new IOException("覆盖记录无效");
     if(!Matches(symbol,manifest.SymbolHash)||!Matches(footprint,manifest.FootprintHash))throw new IOException("覆盖库文件与采纳记录不一致");
     string symbolAlias=manifest.SymbolName,footprintAlias=manifest.FootprintName;
     string indexFile=Path.Combine(store.Root,"Index",code+".json");
     if(File.Exists(indexFile)){var package=Json.Read<LibraryPackage>(indexFile);if(package!=null&&package.Code==code){symbolAlias=SymbolName(package);footprintAlias=FootprintName(package);}}
     inputs.Add(new MergeInput{Code=code,SymbolName=manifest.SymbolName,SymbolAlias=symbolAlias,FootprintName=manifest.FootprintName,FootprintAlias=footprintAlias,SymbolPath=symbol,FootprintPath=footprint,Designator=DesignatorFor(code)});
     key.Append("override|").Append(code).Append('|').Append(manifest.SymbolHash).Append('|').Append(manifest.FootprintHash).Append('|').Append(DesignatorFor(code)??"").Append('\n');
    }catch(Exception error){key.Append("override-invalid|").Append(code).Append('\n');UserLog.Write("Skipped invalid override "+code,error);}
   }
   return inputs.ToArray();
  }
  // Valid override input for one code, or null. Key carries its hashes so
  // callers can fold override state into their rebuild signature.
  static MergeInput OverrideInputFor(LibraryStore store,string code,out string key){
   var builder=new StringBuilder();string normalized=LibraryStore.Normalize(code);
   foreach(var input in CollectOverrideInputs(store,builder))
    if(string.Equals(input.Code,normalized,StringComparison.OrdinalIgnoreCase)){key=builder.ToString();return input;}
   key="no-override|"+normalized+"\n";return null;
  }
  static void RunConverterTool(string mode,object request,string output,string workDir){
   string requestPath=Path.Combine(workDir,"request.json");
   File.WriteAllText(requestPath,new LibrarySearch.Serialization.JavaScriptSerializer{MaxJsonLength=16*1024*1024}.Serialize(request),new UTF8Encoding(false));
   var info=new ProcessStartInfo(converter,mode+" "+AutomaticLocalIndex.Quote(requestPath)+" --output "+AutomaticLocalIndex.Quote(output)){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=workDir,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
   using(var process=Process.Start(info)){
    var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();var timer=Stopwatch.StartNew();
    try{
     while(!process.WaitForExit(100)){if(timer.Elapsed.TotalMinutes>5)throw new IOException("元件处理耗时过长，请导出反馈。");}
     string log=stderr.GetAwaiter().GetResult()+stdout.GetAwaiter().GetResult();
     UserLog.Write("Converter "+mode+" exit="+process.ExitCode+" "+log);
     if(process.ExitCode!=0)throw new IOException("元件处理未完成："+AutomaticLocalIndex.FailureReason(log));
    }finally{try{if(!process.HasExited){process.Kill();process.WaitForExit(5000);}}catch{}}
   }
  }
  // Diff an edited total library folder against a baseline total folder.
  internal static LibraryChange[] DetectChanges(string editedFolder,string baselineFolder){
   if(!Enabled)throw new IOException("元件处理文件缺失，请安装完整版本。");
   string run=Path.Combine(Path.GetTempPath(),"LibrarySearch-detect-"+Guid.NewGuid().ToString("N").Substring(0,12));Directory.CreateDirectory(run);
   try{
    string output=Path.Combine(run,"report.json");
    RunConverterTool("--detect-library-changes",new{
     EditedSymbolPath=Library(editedFolder,true),EditedFootprintPath=Library(editedFolder,false),
     BaselineSymbolPath=Library(baselineFolder,true),BaselineFootprintPath=Library(baselineFolder,false)},output,run);
    var report=Json.Read<DetectReport>(output);
    if(report==null||report.SchemaVersion!=1||report.Changes==null)throw new IOException("修改检测结果不完整。");
    return report.Changes;
   }finally{try{Directory.Delete(run,true);}catch{}}
  }
  // Explicitly adopt the modified components of an edited total library into
  // the global Overrides store. Returns the adopted LCSC codes.
  internal static string[] AdoptChanges(LibraryStore store,string editedFolder,LibraryChange[] changes,string source){
   var adopted=new List<string>();
   foreach(var change in changes.Where(c=>c.Status=="modified"&&!string.IsNullOrEmpty(c.Code))){
    string code=LibraryStore.Normalize(change.Code);
    string folder=Path.Combine(OverridesFolder(store),code);Directory.CreateDirectory(folder);
    string stage=Path.Combine(folder,".adopt-"+Guid.NewGuid().ToString("N").Substring(0,12));Directory.CreateDirectory(stage);
    try{
     string output=Path.Combine(stage,"Override");
     RunConverterTool("--extract-component",new{
      SymbolPath=Library(editedFolder,true),FootprintPath=Library(editedFolder,false),
      SymbolName=change.SymbolName,FootprintName=change.FootprintName},output,stage);
     LibraryStore.CheckLibrary(output+".SchLib");LibraryStore.CheckLibrary(output+".PcbLib");
     var extracted=Json.Read<ExtractSummary>(output+".extracted.json");
     if(extracted==null||extracted.SchemaVersion!=1||string.IsNullOrEmpty(extracted.FootprintName))throw new IOException("器件提取结果不完整。");
     foreach(string ext in new[]{"SchLib","PcbLib"}){
      string target=Path.Combine(folder,"Override."+ext);
      if(File.Exists(target))File.Replace(output+"."+ext,target,null);else File.Move(output+"."+ext,target);
     }
     Json.WriteAtomic(Path.Combine(folder,"manifest.json"),new OverrideManifest{
      SchemaVersion=1,Code=code,SymbolName=extracted.SymbolName,FootprintName=extracted.FootprintName,
      SymbolChanged=change.SymbolChanged,FootprintChanged=change.FootprintChanged,Source=source,
      AdoptedUtc=DateTime.UtcNow.ToString("o"),
      SymbolHash=LibraryStore.Hash(Path.Combine(folder,"Override.SchLib")),
      FootprintHash=LibraryStore.Hash(Path.Combine(folder,"Override.PcbLib"))});
     adopted.Add(code);UserLog.Write("Adopted user edit "+code+" from "+source);
    }finally{try{Directory.Delete(stage,true);}catch{}}
   }
   return adopted.ToArray();
  }
  // Baseline total rebuilt from downloaded pairs only (no overrides, never
  // the possibly-edited global total itself).
  static string BuildBaseline(LibraryStore store,CancellationToken token){
   string folder=Path.Combine(store.Root,".adopt-baseline-"+Guid.NewGuid().ToString("N").Substring(0,12));
   var inputs=new List<MergeInput>();string index=Path.Combine(store.Root,"Index");
   foreach(string file in Directory.Exists(index)?Directory.GetFiles(index,"C*.json").OrderBy(p=>p,StringComparer.OrdinalIgnoreCase):Enumerable.Empty<string>()){
    string code=Path.GetFileNameWithoutExtension(file);
    try{
     var package=Json.Read<LibraryPackage>(file);if(package==null||code!=package.Code)continue;
     var records=store.Records(package,true);
     inputs.Add(DownloadedPair(package,records,SymbolName(package),FootprintName(package),package.FootprintContentHash));
    }catch(Exception error){UserLog.Write("Baseline excluded "+code,error);}
   }
   if(inputs.Count==0)throw new IOException("没有可用的已下载元件，无法建立修改比对基线。");
   Build(folder,"adopt-baseline",inputs.ToArray(),null,token,null);
   return folder;
  }
  internal static LibraryChange[] DetectGlobalEdits(LibraryStore store,CancellationToken token){
   string global=Folder(store);string baseline=null;
   lock(gate)using(new FolderLock(global,token)){
    baseline=BuildBaseline(store,token);
    try{return DetectChanges(global,baseline);}
    finally{try{Directory.Delete(baseline,true);}catch{}}
   }
  }
  // Adopt edits made in the global total, then rebuild it (the edited files
  // are backed up by the repair path; adopted components win via Overrides).
  internal static string[] AdoptGlobalEdits(LibraryStore store,CancellationToken token,Action<string> progress){
   string[] adopted;bool missing=false;
   lock(gate)using(new FolderLock(Folder(store),token)){
    string baseline=BuildBaseline(store,token);
    try{
     var changes=DetectChanges(Folder(store),baseline);
     missing=changes.Any(c=>c.Status=="only-in-baseline");
     adopted=AdoptChanges(store,Folder(store),changes,"global-unified");
    }finally{try{Directory.Delete(baseline,true);}catch{}}
   }
   // Rebuild also when components are merely missing from the total
   // (only-in-baseline): the repair path backs the edited files up and
   // restores the missing components from their download sources, so
   // manual adoption is a working exit from a blocked total even when
   // nothing was modified.
   if(adopted.Length>0||missing)RepairDownloaded(store,token,progress);
   return adopted;
  }
  internal static LibraryChange[] DetectProjectEdits(LibraryStore store,string projectPath,CancellationToken token,Action<string> progress){
   string global=Folder(store),folder=ProjectFolder(projectPath);
   if(!File.Exists(Library(folder,true))||!File.Exists(Library(folder,false)))throw new IOException("当前工程还没有工程总库，无需采纳。先从 Libris 放置一个元件。");
   lock(gate)using(new FolderLock(global,token)){
    EnsureLocked(store,token,progress);
    // Project total holds only this project's placed components; everything
    // else in the global baseline is only-in-baseline and not a change.
    using(new FolderLock(folder,token))return DetectChanges(folder,global).Where(c=>c.Status!="only-in-baseline").ToArray();
   }
  }
  // Adopt edits made in a project total against the global baseline, then
  // rebuild the project total in place: adopted overrides first, the edited
  // project total carried behind them so components already placed in this
  // project stay in its library (the project total no longer mirrors the
  // whole global total, so it cannot be rebuilt from global alone).
  // Assumes gate + global + project folder locks are held. When autoOnly,
  // any non-modified change aborts adoption (returns empty, files untouched).
  static string[] AdoptProjectEditsLocked(LibraryStore store,string folder,string global,bool autoOnly,out bool handled){
   handled=false;
   var changes=DetectChanges(folder,global);
   if(autoOnly&&HasBlockingChanges(changes,true))return new string[0];
   var adopted=AdoptChanges(store,folder,changes,autoOnly?"project-unified-auto":"project-unified");
   // Manual adoption with nothing modified leaves the edited files alone.
   // Auto-adopt also rebuilds on a plain AD resave (adopted empty, no
   // blocking changes) so the recorded hashes match again instead of
   // scattering the placement to Parts.
   if(adopted.Length>0||autoOnly){
    handled=true;
    string backup=Path.Combine(folder,"Backups",(autoOnly?"auto-adopt-":"adopt-")+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss"));Directory.CreateDirectory(backup);
    foreach(string name in new[]{"Libris.SchLib","Libris.PcbLib","state.json"}){
     string source=Path.Combine(folder,name);if(File.Exists(source))File.Copy(source,Path.Combine(backup,name),true);
    }
    UserLog.Write("Edited project total backed up before adoption: "+backup);
    var inputs=new List<MergeInput>();
    foreach(string code in adopted){string key;var input=OverrideInputFor(store,code,out key);if(input!=null)inputs.Add(input);}
    inputs.Add(new MergeInput{SymbolPath=Library(folder,true),FootprintPath=Library(folder,false)});
    var edited=new State{SchemaVersion=1,Signature="adopt-backup",SymbolHash=LibraryStore.Hash(Library(folder,true)),FootprintHash=LibraryStore.Hash(Library(folder,false))};
    string signature="project-9-adopted-"+Digest(string.Join(",",adopted)+"|"+edited.SymbolHash+"|"+edited.FootprintHash);
    Build(folder,signature,inputs.ToArray(),edited,CancellationToken.None,null);
   }
   return adopted;
  }
  internal static string[] AdoptProjectEdits(LibraryStore store,string projectPath,CancellationToken token,Action<string> progress){
   string global=Folder(store),folder=ProjectFolder(projectPath);string[] adopted;
   lock(gate)using(new FolderLock(global,token)){
    EnsureLocked(store,token,progress);
    using(new FolderLock(folder,token)){bool handled;adopted=AdoptProjectEditsLocked(store,folder,global,false,out handled);}
   }
   if(adopted.Length>0)RepairDownloaded(store,token,progress);
   return adopted;
  }
  static State EnsureLocked(LibraryStore store,CancellationToken token,Action<string> progress){
   token.ThrowIfCancellationRequested();string folder=Folder(store);Recover(folder);var previous=ReadState(folder);string key;string[] skipped;
   // Hand-edited global total: auto-adopt modified components, then rebuild
   // with the edited files as the commit baseline (backed up first) instead
   // of failing placement. Hash check first, so untouched totals never pay
   // for a converter detection run.
   State editedState=null;bool handEdited=Enabled&&IsHandEdited(folder,out editedState);
   if(AutoAdoptEnabled&&handEdited){
    try{
     string baseline=BuildBaseline(store,token);
     try{
      var changes=DetectChanges(folder,baseline);
      // only-in-baseline (a component missing from the edited total, e.g.
      // AD saved an older in-memory copy over a freshly rebuilt total) is
      // not blocking: modified components are adopted, the edited files
      // are backed up, and the rebuild below restores the missing
      // component from its download source. Manual deletions in the
      // total are therefore not adopted and the component returns, the
      // same no-delete-tombstone rule as the project total.
      if(!HasBlockingChanges(changes,true)){
       var adopted=AdoptChanges(store,folder,changes,"global-unified-auto");
       string backup=Path.Combine(folder,"Backups","auto-adopt-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss"));Directory.CreateDirectory(backup);
       foreach(string name in new[]{"Libris.SchLib","Libris.PcbLib","state.json"}){
        string source=Path.Combine(folder,name);if(File.Exists(source))File.Copy(source,Path.Combine(backup,name),true);
       }
       UserLog.Write("Auto-adopted global edits: "+string.Join(",",adopted)+"; edited total backed up to "+backup);
       if(adopted.Length>0)LastAutoAdopted=adopted;
       previous=new State{SchemaVersion=1,Signature="auto-adopt-backup",SymbolHash=LibraryStore.Hash(Library(folder,true)),FootprintHash=LibraryStore.Hash(Library(folder,false))};
      }
     }finally{try{Directory.Delete(baseline,true);}catch{}}
    }catch(Exception error){if(error is OperationCanceledException)throw;UserLog.Write("Auto-adopt global edits failed; keeping original behaviour",error);previous=ReadState(folder);}
   }
   var inputs=CollectInputs(store,token,out key,out skipped);
   // Unresolved hand edit (auto-adopt off/blocked/failed): keep the original
   // behaviour of returning the edited total here; VerifyState callers on
   // the placement path still enforce it until manual adoption/repair.
   if(previous!=null&&previous.Signature==key&&File.Exists(Library(folder,true))&&File.Exists(Library(folder,false)))return previous;
   if(previous==null||previous.Signature!="auto-adopt-backup")VerifyState(folder);
   return Build(folder,key,inputs,previous,token,progress,skipped);
  }
  // Codes auto-adopted during the most recent placement/ensure, for panel
  // feedback. Consumed (cleared) by CopyToProject into ProjectFiles.
  internal static string[] LastAutoAdopted;
  static string[] ConsumeAutoAdopted(){var codes=LastAutoAdopted;LastAutoAdopted=null;return codes;}
  internal static void Ensure(LibraryStore store,CancellationToken token,Action<string> progress){
   if(!Enabled)return;lock(gate)using(new FolderLock(Folder(store),token)){EnsureLocked(store,token,progress);}
  }
  internal static string RepairDownloaded(LibraryStore store,CancellationToken token,Action<string> progress){
   if(!Enabled)throw new IOException("元件处理文件缺失，请安装完整版本。");
   string folder=Folder(store);
   lock(gate)using(new FolderLock(folder,token)){
    token.ThrowIfCancellationRequested();CheckManagedPaths(folder);
    if(File.Exists(Path.Combine(folder,"pending.json")))throw new IOException("存在未完成的库更新，请关闭 AD 后重试或导出诊断信息。");
    bool sch=File.Exists(Library(folder,true)),pcb=File.Exists(Library(folder,false));
    if(sch!=pcb)throw new IOException("总库文件不完整，请保留目录并导出诊断信息。");
    string signature;string[] skipped;var inputs=CollectInputs(store,token,out signature,out skipped);
    var actual=sch?new State{SchemaVersion=1,Signature="repair-backup",SymbolHash=LibraryStore.Hash(Library(folder,true)),FootprintHash=LibraryStore.Hash(Library(folder,false))}:null;
    string backupRoot=Path.Combine(folder,"Backups");CheckManagedPaths(backupRoot);Directory.CreateDirectory(backupRoot);
    string backup=Path.Combine(backupRoot,"repair-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N").Substring(0,8));Directory.CreateDirectory(backup);
    foreach(string name in new[]{"Libris.SchLib","Libris.PcbLib","state.json"}){
     string source=Path.Combine(folder,name);if(File.Exists(source))File.Copy(source,Path.Combine(backup,name));
    }
    if(actual!=null&&(!Matches(Path.Combine(backup,"Libris.SchLib"),actual.SymbolHash)||!Matches(Path.Combine(backup,"Libris.PcbLib"),actual.FootprintHash)||!Matches(Library(folder,true),actual.SymbolHash)||!Matches(Library(folder,false),actual.FootprintHash)))throw new IOException("备份时总库发生变化，请关闭打开的库文件后重试。");
    token.ThrowIfCancellationRequested();
    try{Build(folder,signature,inputs,actual,token,progress,skipped);}
    catch{
     if(actual!=null&&Matches(Library(folder,true),actual.SymbolHash)&&Matches(Library(folder,false),actual.FootprintHash)){
      string stateBackup=Path.Combine(backup,"state.json");if(File.Exists(stateBackup))File.Copy(stateBackup,StatePath(folder),true);else if(File.Exists(StatePath(folder)))File.Delete(StatePath(folder));
     }
     throw;
    }
    UserLog.Write("Downloaded unified libraries rebuilt; backup="+backup);return backup;
   }
  }
  internal static LibraryRecord ViewRecord(LibraryRecord record){
   if(record.Package==null||!Enabled)return record;
   var store=new LibraryStore(record.LibraryRoot);string folder=Folder(store);
   store.Records(record.Package,true);
   lock(gate)using(new FolderLock(folder,CancellationToken.None)){
    EnsureLocked(store,CancellationToken.None,null);VerifyState(folder);
    return new LibraryRecord{Name=record.Name,Kind=record.Kind,FilePath=Library(folder,record.Kind=="Symbol"),Code=record.Code,RelatedName=record.RelatedName,Package=record.Package,LibraryRoot=record.LibraryRoot,Description=record.Description,PackageName=record.PackageName};
   }
  }
  // A project library saved in AD can contain edits that the converter cannot
  // round-trip. Keep it in place and give new placements distinct library names.
  static string ProjectPartId(LibraryPackage package){
   string identity="project-part-2|"+package.SymbolHash+"|"+package.FootprintHash+"|"+SymbolName(package)+"|"+FootprintName(package);
   return LibraryStore.Normalize(package.Code)+"_"+Digest(identity).Substring(0,16);
  }
  static ProjectFiles PreparePart(LibraryStore store,string projectTotal,LibraryRecord record,LibraryRecord[] selected){
   var package=record.Package;
   string code=LibraryStore.Normalize(package.Code),id=ProjectPartId(package);
   string parts=Path.Combine(Path.GetDirectoryName(projectTotal),"Parts"),folder=Path.Combine(parts,id);
   string symbol=SymbolName(package),footprint=FootprintName(package);
   CheckManagedPaths(parts);CheckManagedPaths(folder);
   string sch=Path.Combine(folder,id+".SchLib"),pcb=Path.Combine(folder,id+".PcbLib");
   if(IsRedirected(sch)||IsRedirected(pcb))throw new IOException("独立元件库指向其他位置："+folder);
   string overrideKey;var adopted=OverrideInputFor(store,code,out overrideKey);
   // Signature folds in override state: adopting an edit changes it, so an
   // existing Parts pair is rebuilt from the corrected version below.
   string signature="pcb-storage-5-"+id+"-"+Digest(overrideKey+"|"+(DesignatorFor(code)??"")).Substring(0,16);
   var input=adopted!=null
    ?new MergeInput{Code=code,SymbolPath=adopted.SymbolPath,SymbolName=adopted.SymbolName,SymbolAlias=symbol,
     FootprintPath=adopted.FootprintPath,FootprintName=adopted.FootprintName,FootprintAlias=footprint,Designator=DesignatorFor(code)}
    :DownloadedPair(package,selected,symbol,footprint,null);
   if(!Directory.Exists(folder)){
    Directory.CreateDirectory(parts);
    string stage=Path.Combine(parts,".p-"+Guid.NewGuid().ToString("N").Substring(0,12));
    Directory.CreateDirectory(stage);
    try{
     Build(stage,signature,new[]{input},null,CancellationToken.None,null,stem:id);
     Directory.Move(stage,folder);
    }finally{if(Directory.Exists(stage))Directory.Delete(stage,true);}
   }
   Recover(folder,id);
   var state=ReadState(folder);
   // Known signatures are plugin-generated generations (legacy id, original
   // download, adopted override). Files matching their recorded hashes are
   // not hand edits, so a signature change (e.g. an override was adopted)
   // may rebuild them; a hash mismatch still blocks, preserving hand edits.
   bool known=state!=null&&(state.Signature==id||state.Signature=="pcb-storage-2-"+id||state.Signature.StartsWith("pcb-storage-3-"+id+"-")||state.Signature.StartsWith("pcb-storage-4-"+id+"-")||state.Signature.StartsWith("pcb-storage-5-"+id+"-"));
   if(!known||!Matches(sch,state.SymbolHash)||!Matches(pcb,state.FootprintHash))
    throw new IOException("工程中的独立元件库已变化，请核对文件："+folder);
   if(state.Signature!=signature)state=Build(folder,signature,new[]{input},state,CancellationToken.None,null,stem:id);
   return new ProjectFiles{SymbolPath=sch,FootprintPath=pcb,Revision=state.SymbolHash+state.FootprintHash,
    PlacementName=record.Kind=="Symbol"?symbol:footprint};
  }
  internal static ProjectFiles CopyToProject(LibraryRecord record,string projectPath){
   var store=new LibraryStore(record.LibraryRoot);string global=Folder(store);
   UserLog.Write("Prepare project total: "+projectPath);
   string folder=ProjectFolder(projectPath);
   lock(gate)using(new FolderLock(global,CancellationToken.None)){
    EnsureLocked(store,CancellationToken.None,null);VerifyState(global);var selected=store.Records(record.Package,true);
    using(new FolderLock(folder,CancellationToken.None)){
     string existingPart=Path.Combine(Path.GetDirectoryName(folder),"Parts",ProjectPartId(record.Package));
     if(record.UseProjectPart)return PreparePart(store,folder,record,selected);
     State previous;
     try{previous=VerifyState(folder);}
     catch(ChangedLibraryException error){
      // Hand-edited project total: auto-adopt modified components and keep
      // merging into the same project total instead of scattering to Parts.
      string[] autoAdopted=null;bool handled=false;
      if(AutoAdoptEnabled){
       try{autoAdopted=AdoptProjectEditsLocked(store,folder,global,true,out handled);}
       catch(Exception adoptError){UserLog.Write("Auto-adopt project edits failed; falling back to separate pair",adoptError);}
      }
      if(!handled){
       UserLog.Write("Preserving edited project library; using a separate pair for "+record.Code+": "+error.Message);
       return PreparePart(store,folder,record,selected);
      }
      UserLog.Write("Auto-adopted project edits: "+string.Join(",",autoAdopted??new string[0]));
      LastAutoAdopted=(LastAutoAdopted??new string[0]).Concat(autoAdopted??new string[0]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
      // Rebuild global so it carries the new overrides. The project total
      // was already rebuilt in place by adoption, keeping this project's
      // placed components; carry it into the placement merge below.
      EnsureLocked(store,CancellationToken.None,null);VerifyState(global);
      previous=VerifyState(folder);
     }
     if(previous!=null&&Directory.Exists(existingPart))return PreparePart(store,folder,record,selected);
     string overrideKey;var adopted=OverrideInputFor(store,record.Package.Code,out overrideKey);
     // Project total holds only components actually placed in this project.
     // Legacy totals (pre project-8) mirror the whole global total; carrying
     // one forward would keep every downloaded component in the project
     // library, so converge by rebuilding from this placement only. The old
     // files are backed up first; already-placed schematic/PCB instances are
     // embedded copies and keep working, but library update for a component
     // no longer in the project total needs it re-placed from LibrarySearch.
     bool legacy=previous!=null&&!previous.Signature.StartsWith("project-8-")&&!previous.Signature.StartsWith("project-9-")&&!previous.Signature.StartsWith("project-10-");
     var ready=previous;
     string signature="project-10-designator-"+record.Package.SymbolHash+record.Package.FootprintHash+Digest(overrideKey+"|"+SymbolName(record.Package)+"|"+FootprintName(record.Package)+"|"+(DesignatorFor(record.Package.Code)??""));
     if(previous==null||previous.Signature!=signature){
      var package=record.Package;
      // Merger is first-wins per LS name. An adopted override must come
      // before the downloaded original, or re-placing after adoption would
      // restore the online original. Without an override the freshly
      // downloaded pair stays first, as before.
      var inputs=new List<MergeInput>();
      if(adopted!=null)inputs.Add(adopted);
      inputs.Add(DownloadedPair(package,selected,SymbolName(package),FootprintName(package),package.FootprintContentHash));
      if(legacy){
       string backup=Path.Combine(folder,"Backups","legacy-project-8-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss"));Directory.CreateDirectory(backup);
       foreach(string name in new[]{"Libris.SchLib","Libris.PcbLib","state.json"}){
        string source=Path.Combine(folder,name);if(File.Exists(source))File.Copy(source,Path.Combine(backup,name),true);
       }
       UserLog.Write("Legacy project total mirrored the global total; converging to placed components only, old files backed up to "+backup);
      }else if(previous!=null){
       // Keep components already placed in this project (and their old 3D
       // revisions), even if their source cache was deleted or upgraded.
       inputs.Add(new MergeInput{SymbolPath=Library(folder,true),FootprintPath=Library(folder,false)});
      }
      ready=Build(folder,signature,inputs.ToArray(),previous,CancellationToken.None,null);
     }
     // Same model/footprint names from different codes are disambiguated
     // during merge; place by the actual merged name when it differs.
     string actualName=null;
     if(ready.Names!=null)foreach(string entry in ready.Names){
      string[] fields=entry.Split('|');
      if(fields.Length==3&&string.Equals(fields[0],record.Package.Code,StringComparison.OrdinalIgnoreCase))
       actualName=record.Kind=="Symbol"?fields[1]:fields[2];
     }
     return new ProjectFiles{SymbolPath=Library(folder,true),FootprintPath=Library(folder,false),Revision=ready.SymbolHash+ready.FootprintHash,AutoAdoptedCodes=ConsumeAutoAdopted(),ActualName=actualName};
    }
   }
  }
 }
}
