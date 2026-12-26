# 生成 dist\PureUninstaller.exe（单文件，依赖系统自带的 .NET Framework 4.8）
$ErrorActionPreference = 'Stop'
$project = "$PSScriptRoot\src\PureUninstaller\PureUninstaller.csproj"
$output = "$PSScriptRoot\src\PureUninstaller\bin\Release\net48"
dotnet build $project -c Release
if ($LASTEXITCODE) { exit $LASTEXITCODE }

$extra = Get-ChildItem $output -File | Where-Object { $_.Name -like '*.dll' }
if ($extra) { throw "输出里出现了额外的 DLL，单独的 exe 将无法运行：$($extra.Name -join '、')" }

New-Item -ItemType Directory -Force "$PSScriptRoot\dist" | Out-Null
Copy-Item "$output\PureUninstaller.exe" "$PSScriptRoot\dist\PureUninstaller.exe" -Force
