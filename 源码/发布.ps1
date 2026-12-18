param([string]$Version='1.6.0')
$ErrorActionPreference='Stop'
if($Version -notmatch '^\d+\.\d+\.\d+$'){throw '请使用数字版本号'}
$root=Split-Path $PSScriptRoot -Parent
$project=[xml](Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'ModelDock.csproj') -Encoding UTF8)
if($project.Project.PropertyGroup.Version -ne $Version){throw '项目版本不一致'}
$out=Join-Path $root "发布版本\V$Version"
if(Test-Path -LiteralPath $out){throw '已有同版本发布，请勿覆盖'}
& (Join-Path $PSScriptRoot '构建.ps1') -Publish -WithRuntime
$stage=Join-Path $root '构建\便携版'
$folder=Join-Path $root ('构建\打包\'+[Guid]::NewGuid().ToString('N'))
$thin=Join-Path $folder '升级包'
$release=Join-Path $folder '产物'
foreach($d in $thin,$release){[void][IO.Directory]::CreateDirectory($d)}
[void][IO.Directory]::CreateDirectory((Join-Path $thin '程序'))
Copy-Item -LiteralPath (Join-Path $stage 'ModelDock.exe') -Destination $thin
foreach($f in 'ModelDock.dll','ModelDock.runtimeconfig.json','ModelDock.deps.json'){
 Copy-Item -LiteralPath (Join-Path $stage "程序\$f") -Destination (Join-Path $thin '程序')
}
$short=Join-Path $release "ModelDock-$Version-升级包.zip"
$full=Join-Path $release "ModelDock-$Version-完整包.zip"
[IO.Compression.ZipFile]::CreateFromDirectory($thin,$short)
Copy-Item -LiteralPath (Join-Path $stage '程序\运行时') -Destination (Join-Path $thin '程序') -Recurse
[IO.Compression.ZipFile]::CreateFromDirectory($thin,$full)
Copy-Item -LiteralPath (Join-Path $root '使用说明.md') -Destination $release
Get-ChildItem -LiteralPath $release -File -Filter '*.zip' | ForEach-Object{
 $f=Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256
 "$($f.Hash)  $($_.Name)"
} | Set-Content -LiteralPath (Join-Path $release 'SHA256.txt') -Encoding UTF8
[void][IO.Directory]::CreateDirectory((Split-Path $out -Parent))
[IO.Directory]::Move($release,$out)
Get-ChildItem -LiteralPath $out | Select-Object Name,Length
