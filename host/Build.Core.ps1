# Libris Next 共享 Core 构建，口径照现仓 Build.Shared.ps1 + Build.Modern.ps1：
# netfx48 用 Framework csc.exe（AD18–21），net6/8/10-windows 用 dotnet
# 生成临时工程（AD24–26）。产物 LibrarySearch.Core-<版本>[-netN].dll
# （LibrarySearch 字样为冻结宿主 ABI 保留）+ build-info 元数据，
# 输出到 host/shared/，供 Build.Host.ps1 与安装包取用。
param(
 [ValidateSet('netfx48','net6windows','net8windows','net10windows')]
 [string]$ManagedRuntime='netfx48',
 [string]$DotNet=$env:LIBRARYSEARCH_DOTNET,
 [string]$Version='0.2.0'
)
$ErrorActionPreference='Stop'
$sources=@(
 'src\LibraryStore.cs','src\UnifiedLibrary.cs','src\HostLibraryRefresh.cs',
 'src\PortableJson.cs','src\Diagnostics.cs','src\ModelSearch.cs',
 'src\PreviewPane.cs','src\WebPreviewPane.cs','src\Updates.cs',
 'src\UiTheme.cs','src\UiHelpers.cs','src\PartStatus.cs','src\PanelLayout.cs',
 'src\ToolbarLayout.cs','src\BackendService.cs','src\Bridge.cs',
 'src\WebPanel.cs')
if((Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $PSScriptRoot 'src\LibraryStore.cs')) -notmatch ('Version="'+[regex]::Escape($Version)+'"')){
 throw 'ReleaseInfo.Version 与 -Version 不一致'
}
$output=Join-Path $PSScriptRoot 'shared'
New-Item -ItemType Directory -Force -Path $output | Out-Null
$coreName='LibrarySearch.Core-'+$Version+'.dll'
if($ManagedRuntime -ne 'netfx48'){
 $coreName='LibrarySearch.Core-'+$Version+'-net'+($ManagedRuntime -replace '^net|windows$','')+'.dll'
}
$core=Join-Path $output $coreName
$absoluteSources=@($sources | ForEach-Object { Join-Path $PSScriptRoot $_ })
foreach($source in $absoluteSources){
 if(!(Test-Path -LiteralPath $source)){ throw ('缺少源文件: '+$source) }
}
if($ManagedRuntime -eq 'netfx48'){
 $compiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
 & $compiler /nologo /codepage:65001 /target:library /platform:x64 /optimize+ `
  "/out:$core" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll `
  /reference:System.Core.dll /reference:System.Runtime.Serialization.dll `
  /reference:System.Xml.dll /reference:System.IO.Compression.dll `
  /reference:System.IO.Compression.FileSystem.dll $absoluteSources
 if($LASTEXITCODE -ne 0){ throw 'Shared core compilation failed' }
}else{
 if(!$DotNet){ $DotNet='dotnet' }
 $number=$ManagedRuntime -replace '^net|windows$',''
 $framework='net'+$number+'.0-windows'
 if(!(Get-Command $DotNet -ErrorAction SilentlyContinue)){
  throw ('需要目标框架 '+$framework+' 对应的 SDK。可通过 LIBRARYSEARCH_DOTNET 指定 dotnet.exe。')
 }
 $assemblyName=[IO.Path]::GetFileNameWithoutExtension($coreName)
 $build=Join-Path $PSScriptRoot ('.modern-build/'+$assemblyName)
 New-Item -ItemType Directory -Force -Path $build | Out-Null
 $escape={ param($s) [Security.SecurityElement]::Escape($s) }
 $items=(@($absoluteSources | ForEach-Object {
  '<Compile Include="'+(& $escape $_)+'" />' })) -join "`n"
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
 if($LASTEXITCODE -ne 0){ throw ('Modern '+$framework+' compilation failed') }
 Copy-Item -LiteralPath (Join-Path $build ('bin/Release/'+$framework+'/'+$assemblyName+'.dll')) `
  -Destination $core -Force
}
$sourceHashes=@($sources | ForEach-Object {
 [ordered]@{Path=$_;SHA256=(Get-FileHash -LiteralPath (Join-Path $PSScriptRoot $_)).Hash} })
$metadata=if($ManagedRuntime -eq 'netfx48'){'build-info.json'}else{'build-info-'+$ManagedRuntime+'.json'}
[ordered]@{
 PluginVersion=$Version;Architecture='x64';ManagedRuntime=$ManagedRuntime
 CorePath=('shared\'+$coreName);CoreSHA256=(Get-FileHash -LiteralPath $core).Hash
 CoreSources=$sourceHashes
} | ConvertTo-Json -Depth 6 | Set-Content -Encoding UTF8 -LiteralPath (Join-Path $output $metadata)
Write-Host ('Shared core compiled: '+$coreName)
