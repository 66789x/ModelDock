param([string]$Version,[string]$PreviousVersion)
$ErrorActionPreference='Stop'
$root=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
if(!$Version){$Version=([xml](Get-Content -Raw -LiteralPath (Join-Path $root '源码\ModelDock.csproj'))).Project.PropertyGroup.Version}
foreach($value in $Version,$PreviousVersion){if($value -and $value -notmatch '^\d+\.\d+\.\d+$'){throw '请使用数字版本号'}}
$release=Join-Path $root "发布版本\V$Version"
$out=Join-Path $root ('构建\测试-便携版\'+[Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($out)
$env:TEMP=$env:TMP=$out
$full=Join-Path $release "ModelDock-$Version-完整包.zip"
$update=Join-Path $release "ModelDock-$Version-升级包.zip"
$app=@('ModelDock.exe','程序/ModelDock.dll','程序/ModelDock.runtimeconfig.json','程序/ModelDock.deps.json')
$folders=@('models','engines','数据','数据/模型库','数据/性能记录','数据/用量','缓存','日志')
$hashes=Get-Content -LiteralPath (Join-Path $release 'SHA256.txt')
foreach($zip in $full,$update){
 $hash=Get-FileHash -LiteralPath $zip -Algorithm SHA256
 if("$($hash.Hash)  $([IO.Path]::GetFileName($zip))" -notin $hashes){throw "SHA-256 不符 $zip"}
 $archive=[IO.Compression.ZipFile]::OpenRead($zip)
 try{
  foreach($name in $app){if($archive.GetEntry($name).Length -le 0){throw "缺少 $name"}}
  if($zip -eq $update){
   if(Compare-Object $app $archive.Entries.FullName -CaseSensitive){throw '升级包超出应用文件范围'}
  }else{
   foreach($dir in $folders){if($archive.GetEntry($dir+'/').Length -ne 0){throw "缺少空目录 $dir"}}
   foreach($entry in $archive.Entries){
    $key=$entry.FullName
    if($key -notin $app -and $key.TrimEnd('/') -notin $folders -and !$key.StartsWith('程序/运行时/')){throw "非分发文件 $key"}
   }
  }
  Write-Output "PASS $($archive.Entries.Count) entries + SHA-256 $zip"
 }finally{$archive.Dispose()}
}
function Test-PortableLaunch([string]$Folder,[switch]$Upgrade){
 # 在单独的副本中运行相同字节的启动器，避免在真实桌面留下指向测试目录的快捷方式。
 $exe=Join-Path $Folder '验收启动器.exe'
 Copy-Item -LiteralPath (Join-Path $Folder 'ModelDock.exe') -Destination $exe
 $proc=Start-Process -FilePath $exe -WorkingDirectory $Folder -WindowStyle Hidden -PassThru
 $index=Join-Path $Folder '数据\模型库\索引.json'
 $config=Join-Path $Folder '数据\设置.json'
 try{
  $until=[DateTime]::UtcNow.AddSeconds(35)
  while(!$proc.HasExited -and [DateTime]::UtcNow -lt $until){
   $proc.Refresh()
   if($proc.MainWindowHandle -and (Test-Path -LiteralPath $index) -and (Test-Path -LiteralPath $config)){break}
   Start-Sleep -Milliseconds 200
  }
  if($proc.HasExited -or $proc.MainWindowTitle -notlike "*V$Version*"){throw "未找到目标版本的窗口 $Folder"}
  if(!$proc.CloseMainWindow() -or !$proc.WaitForExit(12000) -or $proc.ExitCode -ne 0){throw "退出异常 $Folder"}
 }finally{
  if(!$proc.HasExited){$proc.Kill();$proc.WaitForExit()}
  $proc.Dispose()
 }
 $p=Get-Content -Raw -LiteralPath $config | ConvertFrom-Json
 if($p.LayoutVersion -ne 1 -or $p.Roots.Count -ne 1 -or $p.Roots[0] -ne '.\models' -or $p.EngineRoot -ne '.\engines' -or $p.Last -or $p.Selected -or $p.Profiles.PSObject.Properties.Name){throw "配置不符 $config"}
 if((Get-Content -Raw -LiteralPath $index).Trim() -ne '{}'){throw '空目录索引异常'}
 foreach($dir in $folders){
  $location=Join-Path $Folder $dir
  if(!(Test-Path -LiteralPath $location -PathType Container)){throw "启动后缺少 $dir"}
  if($dir -in 'models','engines','缓存','日志' -and (Get-ChildItem -LiteralPath $location -Force -Recurse -File)){throw "出现非预期文件 $dir"}
 }
 if($Upgrade -and ($p.IdleUnloadMinutes -ne 77 -or (Get-Content -LiteralPath (Join-Path $Folder '数据\保留.txt')) -ne 'keep')){throw '原设置或文件未保留'}
 Write-Output "PASS v$Version started, scanned empty models, saved relative settings, cache 0 B, exit 0. Upgrade=$Upgrade"
}
$fresh=Join-Path $out '全新'
[IO.Compression.ZipFile]::ExtractToDirectory($full,$fresh)
Test-PortableLaunch $fresh
if($PreviousVersion){
 $existing=Join-Path $out '升级'
 $previous=Join-Path $root "发布版本\V$PreviousVersion\ModelDock-$PreviousVersion-完整包.zip"
 [IO.Compression.ZipFile]::ExtractToDirectory($previous,$existing)
 $data=[IO.Directory]::CreateDirectory((Join-Path $existing '数据')).FullName
 $unused=(90..68 | ForEach-Object {[char]$_+':\'} | Where-Object {$_ -notin [IO.DriveInfo]::GetDrives().Name} | Select-Object -First 1)
 if(!$unused){throw '测试需要一个未映射的盘符'}
 @{Roots=@($unused+'AI\models');EngineRoot=$unused+'AI\大模型推理引擎';IdleUnloadMinutes=77} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $data '设置.json') -Encoding utf8
 Set-Content -LiteralPath (Join-Path $data '保留.txt') -Value 'keep'
 [IO.Compression.ZipFile]::ExtractToDirectory($update,$existing,$true)
 foreach($name in $app){
  if((Get-FileHash -LiteralPath (Join-Path $existing $name)).Hash -ne (Get-FileHash -LiteralPath (Join-Path $fresh $name)).Hash){throw "完整包和升级包程序不一致 $name"}
 }
 Test-PortableLaunch $existing -Upgrade
}
Write-Output $out
