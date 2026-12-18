param([switch] $Network)
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$out = Join-Path $root '构建\测试-模型库'
$env:DOTNET_ROOT = Join-Path $root '构建\dotnet'
$env:DOTNET_CLI_HOME = Join-Path $out 'obj\home'
$env:TEMP = $env:TMP = Join-Path $out 'obj\tmp'
[void][IO.Directory]::CreateDirectory($env:TEMP)
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = '1'
$env:NUGET_PACKAGES = Join-Path $out 'obj\nuget'
$dotnet = Join-Path $env:DOTNET_ROOT 'dotnet.exe'
& $dotnet build "$PSScriptRoot\LibraryTests.csproj" -c Release --artifacts-path $out --configfile "$root\源码\NuGet.Config" -v:q
if($LASTEXITCODE){throw '构建失败'}
& $dotnet "$out\bin\LibraryTests\release\LibraryTests.dll" $Network
if($LASTEXITCODE){throw '回归失败'}
