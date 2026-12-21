# Libris Next AD 薄宿主构建，口径照现仓 Build.Host.ps1：每版 AD 一个
# LibrarySearch-<版本>-AD<主版本>.dll（LibrarySearch 字样为冻结宿主
# ABI 保留），只含 src/Plugin.cs + 生成的 HostRuntime.g.cs，引用
# 共享 Core 与该版 AD 的 Altium.Dxp.Classes/Interfaces.dll。
# 现仓靠 Installer.Common.ps1 自动探测 AD 版本/运行时；本仓安装器
# 尚未接入，这里显式传 -AdMajor / -ManagedRuntime / -SdkVersion，
# 探测逻辑归 installer/ 接入时补回。产物到 host/hosts/AD<主版本>/，
# 含 Libris.ins 注册文件；targets.json 清单由打包工具生成。
param(
 [Parameter(Mandatory=$true)][string]$AltiumSystem,
 [Parameter(Mandatory=$true)][int]$AdMajor,
 [ValidateSet('netfx48','net6windows','net8windows','net10windows')]
 [string]$ManagedRuntime='netfx48',
 [string]$SdkVersion='',
 [string]$Version='0.2.0',
 [switch]$SkipCore,
 [string]$DotNet=$env:LIBRARYSEARCH_DOTNET
)
$ErrorActionPreference='Stop'
foreach($sdk in @('Altium.Dxp.Classes.dll','Altium.Dxp.Interfaces.dll')){
 if(!(Test-Path -LiteralPath (Join-Path $AltiumSystem $sdk))){
  throw ('AD System 目录缺少 '+$sdk+': '+$AltiumSystem)
 }
}
if(!$SkipCore){
 & (Join-Path $PSScriptRoot 'Build.Core.ps1') -ManagedRuntime $ManagedRuntime `
  -DotNet $DotNet -Version $Version
}
$metadata=if($ManagedRuntime -eq 'netfx48'){'build-info.json'}else{'build-info-'+$ManagedRuntime+'.json'}
$shared=Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $PSScriptRoot ('shared\'+$metadata)) | ConvertFrom-Json
if($shared.PluginVersion -ne $Version){ throw 'Shared build metadata is stale' }
$core=Join-Path $PSScriptRoot $shared.CorePath
if((Get-FileHash -LiteralPath $core).Hash -ne $shared.CoreSHA256){
 throw 'Shared DLL changed after compilation'
}
foreach($entry in $shared.CoreSources){
 if((Get-FileHash -LiteralPath (Join-Path $PSScriptRoot $entry.Path)).Hash -ne $entry.SHA256){
  throw 'Shared source changed; rebuild the core'
 }
}
$output=Join-Path $PSScriptRoot ('hosts\AD'+$AdMajor)
New-Item -ItemType Directory -Force -Path $output | Out-Null
$dllName='LibrarySearch-'+$Version+'-AD'+$AdMajor+'.dll'
$dll=Join-Path $output $dllName
$bootstrap=Join-Path $output 'HostRuntime.g.cs'
$sdkEscaped=$SdkVersion.Replace('\','\\').Replace('"','\"')
$bootstrapSource='namespace LibrarySearch { internal static class HostRuntime { internal const string CoreFileName = "'+
 [IO.Path]::GetFileName($shared.CorePath)+'"; internal const int AdMajor = '+$AdMajor+
 '; internal const string SdkVersion = "'+$sdkEscaped+'"; } }'
[IO.File]::WriteAllText($bootstrap,$bootstrapSource,[Text.UTF8Encoding]::new($false))
# Pairing sidecar for tools/package.py: which core this thin host loads
# by name (HostRuntime.CoreFileName). Packaging records it in
# manifest.json hostCorePairs; verify + installer refuse a package
# whose selected host's paired core is missing.
$pairJson='{"host":"'+$dllName+'","core":"'+[IO.Path]::GetFileName($shared.CorePath)+
 '","adMajor":'+$AdMajor+',"managedRuntime":"'+$ManagedRuntime+'"}'
[IO.File]::WriteAllText((Join-Path $output 'host-core-pair.json'),$pairJson,[Text.UTF8Encoding]::new($false))
$hostSource=Join-Path $PSScriptRoot 'src\Plugin.cs'
if($ManagedRuntime -eq 'netfx48'){
 $compiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
 & $compiler /nologo /codepage:65001 /target:library /platform:x64 /optimize+ `
  "/out:$dll" "/reference:$core" `
  "/reference:$(Join-Path $AltiumSystem 'Altium.Dxp.Classes.dll')" `
  "/reference:$(Join-Path $AltiumSystem 'Altium.Dxp.Interfaces.dll')" `
  /reference:System.Windows.Forms.dll /reference:System.Drawing.dll `
  /reference:System.Core.dll $hostSource $bootstrap
 if($LASTEXITCODE -ne 0){ throw ('AD'+$AdMajor+' host compilation failed') }
}else{
 if(!$DotNet){ $DotNet='dotnet' }
 $number=$ManagedRuntime -replace '^net|windows$',''
 $framework='net'+$number+'.0-windows'
 if(!(Get-Command $DotNet -ErrorAction SilentlyContinue)){
  throw ('需要目标框架 '+$framework+' 对应的 SDK。可通过 LIBRARYSEARCH_DOTNET 指定 dotnet.exe。')
 }
 $assemblyName=[IO.Path]::GetFileNameWithoutExtension($dllName)
 $build=Join-Path $PSScriptRoot ('.modern-build/'+$assemblyName)
 New-Item -ItemType Directory -Force -Path $build | Out-Null
 $escape={ param($s) [Security.SecurityElement]::Escape($s) }
 $references=@($core,(Join-Path $AltiumSystem 'Altium.Dxp.Classes.dll'),
  (Join-Path $AltiumSystem 'Altium.Dxp.Interfaces.dll'))
 $items=(@(@($hostSource,$bootstrap) | ForEach-Object {
   '<Compile Include="'+(& $escape $_)+'" />' })+
  @($references | ForEach-Object {
   '<Reference Include="'+(& $escape ([IO.Path]::GetFileNameWithoutExtension($_)))+
   '"><HintPath>'+(& $escape $_)+'</HintPath><Private>false</Private></Reference>' })) -join "`n"
 $xml='<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>'+$framework+
  '</TargetFramework><OutputType>Library</OutputType><UseWindowsForms>true</UseWindowsForms>'+
  '<EnableDefaultItems>false</EnableDefaultItems><GenerateAssemblyInfo>false</GenerateAssemblyInfo>'+
  '<AssemblyName>'+(& $escape $assemblyName)+'</AssemblyName><PlatformTarget>x64</PlatformTarget>'+
  '<Nullable>disable</Nullable><ImplicitUsings>disable</ImplicitUsings>'+
  '<CheckEolTargetFramework>false</CheckEolTargetFramework>'+
  '<NoWarn>CA1416;SYSLIB0014;WFAC010</NoWarn><UseAppHost>false</UseAppHost>'+
  '<NuGetAudit>false</NuGetAudit></PropertyGroup><ItemGroup>'+$items+'</ItemGroup></Project>'
 $project=Join-Path $build 'Build.csproj'
 [IO.File]::WriteAllText($project,$xml,[Text.UTF8Encoding]::new($false))
 & $DotNet build $project -c Release --nologo -v minimal
 if($LASTEXITCODE -ne 0){ throw ('AD'+$AdMajor+' host compilation failed') }
 Copy-Item -LiteralPath (Join-Path $build ('bin/Release/'+$framework+'/'+$assemblyName+'.dll')) `
  -Destination $dll -Force
}
$registration=(Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $PSScriptRoot 'Libris.ins.template')).
 Replace('__HOST_DLL__',$dllName).Replace('__PLUGIN_VERSION__',$Version)
[IO.File]::WriteAllText((Join-Path $output 'Libris.ins'),$registration,[Text.UTF8Encoding]::new($false))
Write-Host ('AD'+$AdMajor+' host compiled: '+$dllName+'; not installed or tested.')
