param([string]$Version)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$project=[xml](Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'ModelDock.csproj') -Encoding UTF8)
if(!$PSBoundParameters.ContainsKey('Version')){$Version=$project.Project.PropertyGroup.Version}
if($Version -notmatch '^\d+\.\d+\.\d+$'){throw '请使用数字版本号'}
if($project.Project.PropertyGroup.Version -ne $Version){throw '项目版本不一致'}
$out=Join-Path $root "发布版本\V$Version"
if(Test-Path -LiteralPath $out){throw '已有同版本发布，请勿覆盖'}
$folder=Join-Path $root ('构建\打包\'+[Guid]::NewGuid().ToString('N'))
$stage=Join-Path $folder '暂存'
$release=Join-Path $folder '产物'
& (Join-Path $PSScriptRoot '构建.ps1') -Publish -ReleaseStage $stage
[void][IO.Directory]::CreateDirectory($release)

# 不递归打包开发环境。只收本次生成的四个文件、指定的空目录和经 SHA-512 校验的 SDK 中的桌面运行时。
$app=@('ModelDock.exe','程序/ModelDock.dll','程序/ModelDock.runtimeconfig.json','程序/ModelDock.deps.json')
$empty=@('models/','engines/','数据/','数据/模型库/','数据/性能记录/','数据/用量/','缓存/','日志/')
function Write-Package([string]$Path,[switch]$Full){
 $archive=[IO.Compression.ZipFile]::Open($Path,'Create')
 try{
  foreach($name in $app){
   [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,(Join-Path $stage $name),$name)
  }
  if($Full){
   foreach($name in $empty){[void]$archive.CreateEntry($name)}
   foreach($entry in $runtime){
    $source=$entry.Open()
    try{
     $target=$archive.CreateEntry('程序/运行时/'+$entry.FullName).Open()
     try{$source.CopyTo($target)}finally{$target.Dispose()}
    }finally{$source.Dispose()}
   }
  }
 }finally{$archive.Dispose()}
}
function Assert-CleanApplicationFile([string]$Name,[byte[]]$Bytes){
 if($Bytes.Length -eq 0){throw "程序文件为空 $Name"}
 if($Name -eq '程序/ModelDock.dll'){
  # IL 的 ldstr 指令及其数字令牌偶尔会拼成盘符。只在校验用的副本中跳过方法体，
  # 保留 .NET 字符串堆、元数据、静态数据、WPF 资源和文件尾部用于检查。
  $pe=[System.Reflection.PortableExecutable.PEReader]::new([IO.MemoryStream]::new($Bytes))
  try{
   $metadata=[System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
   foreach($handle in $metadata.MethodDefinitions){
    $rva=$metadata.GetMethodDefinition($handle).RelativeVirtualAddress
    if(!$rva){continue}
    $section=$pe.PEHeaders.SectionHeaders[$pe.PEHeaders.GetContainingSectionIndex($rva)]
    $offset=$rva-$section.VirtualAddress+$section.PointerToRawData
    $length=[System.Reflection.Metadata.PEReaderExtensions]::GetMethodBody($pe,$rva).Size
    [Array]::Clear($Bytes,$offset,$length)
   }
  }finally{$pe.Dispose()}
 }
 # .NET 字符串可能从奇数偏移开始。排除微软 apphost 自带的调试符号路径。
 foreach($text in [Text.Encoding]::UTF8.GetString($Bytes),[Text.Encoding]::Unicode.GetString($Bytes),[Text.Encoding]::Unicode.GetString($Bytes,1,$Bytes.Length-1)){
  if($Name -eq 'ModelDock.exe'){$text=$text -replace 'C:\\a\\_work\\\d+\\s\\src\\runtime\\[^\x00]*?\\apphost\.pdb',''}
  if($text -match '[a-z]:[\\/](?![*/])|\\\\[\w.-]+\\\w|--verify'){throw "检测到硬编码绝对路径或测试入口，请检查 $Name"}
 }
}
function Assert-Package([string]$Path,[switch]$Full){
 $archive=[IO.Compression.ZipFile]::OpenRead($Path)
 try{
  $expected=$app
  if($Full){
   $expected+=$empty
   foreach($name in $empty){
    if($archive.GetEntry($name).Length -ne 0){throw "分发目录必须为空 $name"}
   }
   foreach($entry in $runtime){
    $name='程序/运行时/'+$entry.FullName
    $copy=$archive.GetEntry($name)
    if($copy.Length -ne $entry.Length -or $copy.Crc32 -ne $entry.Crc32){throw "运行时校验失败 $name"}
    $expected+=$name
   }
  }
  if(Compare-Object $expected $archive.Entries.FullName -CaseSensitive){throw "压缩包清单不符 $Path"}
  foreach($name in $app){
   $stream=$archive.GetEntry($name).Open()
   $buffer=[IO.MemoryStream]::new()
   try{$stream.CopyTo($buffer);$bytes=$buffer.ToArray()}finally{$stream.Dispose();$buffer.Dispose()}
   Assert-CleanApplicationFile $name $bytes
  }
 }finally{$archive.Dispose()}
}
$sdk=[IO.Compression.ZipFile]::OpenRead((Join-Path $root '构建\sdk.zip'))
try{
 $runtime=$sdk.Entries|Where-Object FullName -Match '^(host/fxr/|shared/Microsoft\.(NETCore|WindowsDesktop)\.App/|LICENSE\.txt$|ThirdPartyNotices\.txt$)'
 foreach($name in 'hostfxr.dll','coreclr.dll','PresentationFramework.dll','LICENSE.txt','ThirdPartyNotices.txt'){
  if($name -notin $runtime.Name){throw "SDK 缺少运行时组件 $name"}
 }
 $short=Join-Path $release "ModelDock-$Version-升级包.zip"
 $full=Join-Path $release "ModelDock-$Version-完整包.zip"
 Write-Package $short
 Assert-Package $short
 Write-Package $full -Full
 Assert-Package $full -Full
}finally{$sdk.Dispose()}
Copy-Item -LiteralPath (Join-Path $root '使用说明.md') -Destination $release
Get-ChildItem -LiteralPath $release -File -Filter '*.zip' | ForEach-Object{
 $f=Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256
 "$($f.Hash)  $($_.Name)"
} | Set-Content -LiteralPath (Join-Path $release 'SHA256.txt') -Encoding UTF8
[void][IO.Directory]::CreateDirectory((Split-Path $out -Parent))
[IO.Directory]::Move($release,$out)
Get-ChildItem -LiteralPath $out | Select-Object Name,Length
