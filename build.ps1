$ErrorActionPreference = 'Stop'
# Intermediate output goes to .build\ so a running copy of Overhead never blocks the build.
$out = "-p:BaseOutputPath=$PSScriptRoot\.build\bin\"
dotnet test "$PSScriptRoot\tests\Overhead.Tests.csproj" -c Release $out
dotnet publish "$PSScriptRoot\Overhead.csproj" -c Release -r win-x64 --self-contained true $out `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o "$PSScriptRoot\publish"
Compress-Archive -Force "$PSScriptRoot\publish\Overhead.exe", "$PSScriptRoot\README.md" "$PSScriptRoot\Overhead-portable-win-x64.zip"
Write-Host "Done: publish\Overhead.exe and Overhead-portable-win-x64.zip"
