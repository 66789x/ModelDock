param([switch] $Publish,[switch] $WithRuntime,[switch] $IntegrationTests)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$b=Join-Path $root '构建'
$env:DOTNET_ROOT=Join-Path $b 'dotnet'
$env:DOTNET_CLI_HOME=Join-Path $b '缓存'
$env:DOTNET_NOLOGO='1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='1'
$env:NUGET_PACKAGES=Join-Path $b 'NuGet'
$env:TEMP=$env:TMP=Join-Path $b '临时'
[void][IO.Directory]::CreateDirectory($env:TEMP)
$dotnet=Join-Path $env:DOTNET_ROOT 'dotnet.exe'
if(!(Test-Path -LiteralPath $dotnet)){
 $manifest=Get-Content (Join-Path $PSScriptRoot 'SDK.json') -Raw |ConvertFrom-Json
 $zip=Join-Path $b 'sdk.zip'
 if(!(Test-Path -LiteralPath $zip)){Invoke-WebRequest -Uri $manifest.url -OutFile $zip}
 if((Get-FileHash $zip -Algorithm SHA512).Hash -ne $manifest.hash){throw 'SDK 校验失败'}
 [IO.Compression.ZipFile]::ExtractToDirectory($zip,$env:DOTNET_ROOT)
}
$proj=Join-Path $PSScriptRoot 'ModelDock.csproj'
if($Publish){
 $out=Join-Path $b '便携版\程序'
 & $dotnet publish $proj -c Release "-p:IntegrationTests=$IntegrationTests" -o $out --nologo
 if($LASTEXITCODE){throw '发布失败'}
 if($WithRuntime){
  $dest=Join-Path $out '运行时'
  foreach($name in 'host','shared\Microsoft.NETCore.App','shared\Microsoft.WindowsDesktop.App','LICENSE.txt','ThirdPartyNotices.txt'){
   $target=Join-Path $dest $name
   [void][IO.Directory]::CreateDirectory((Split-Path $target -Parent))
   if(!(Test-Path -LiteralPath $target)){Copy-Item -LiteralPath (Join-Path $env:DOTNET_ROOT $name) -Destination $target -Recurse}
  }
 }
}else{
 & $dotnet build $proj -c Release "-p:IntegrationTests=$IntegrationTests" --nologo
 if($LASTEXITCODE){throw '构建失败'}
}
