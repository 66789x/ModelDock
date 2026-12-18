$ErrorActionPreference='Stop'
$root=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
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
$testBuild=Join-Path $b '测试-对话'
$proj=Join-Path $PSScriptRoot 'Workloads.Tests.csproj'
& $dotnet build $proj -c Release --artifacts-path $testBuild --configfile (Join-Path $root '源码\NuGet.Config') --nologo
if ($LASTEXITCODE){ throw '编译失败' }
& $dotnet (Join-Path $testBuild 'bin\Workloads.Tests\release\Workloads.Tests.dll')
if ($LASTEXITCODE){ throw '验证失败' }
