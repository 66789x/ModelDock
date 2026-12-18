param([switch]$Compact)
$ErrorActionPreference='Stop'
$root=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$out=Join-Path $root ('构建\测试-便携版\'+[Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($out)
& (Join-Path $root '源码\构建.ps1') -IntegrationTests
$exe=Join-Path $root '构建\输出\Release\net10.0-windows\win-x64\ModelDock.exe'
$env:TMP=$env:TEMP=$out
$options=@('--verify',('"'+$out+'"'),'--portable')
if($Compact){$options+='--compact'}
$proc=Start-Process -FilePath $exe -ArgumentList $options -WorkingDirectory $out -WindowStyle Hidden -PassThru
if(!$proc.WaitForExit(90000)){throw "验收超时，请检查 $out"}
Get-Content -Path (Join-Path $out '*.txt')
if($proc.ExitCode -or (Get-Content -LiteralPath (Join-Path $out 'checks.txt') -Tail 1) -ne 'OK'){
 throw "便携版验收失败，请检查 $out"
}
Write-Output $out
