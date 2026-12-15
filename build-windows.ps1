$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$Project = Join-Path $Root 'src\Janus\Janus.csproj'
$Output = Join-Path $Root 'dist\win-x64'

dotnet publish $Project `
  -c Release `
  -r win-x64 `
  --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -o $Output

Write-Host "Built: $(Join-Path $Output 'MuseLink.exe')"
