# 生成两个版本：
#   dist\full   免安装运行库，约 65 MB，直接能用
#   dist\small  需要先安装 .NET 10 桌面运行时，约 26 MB
$ErrorActionPreference = 'Stop'
$project = "$PSScriptRoot\src\PureUninstaller\PureUninstaller.csproj"
dotnet publish $project -c Release -r win-x64 --self-contained true -p:EnableCompressionInSingleFile=true -o "$PSScriptRoot\dist\full"
if ($LASTEXITCODE) { exit $LASTEXITCODE }
dotnet publish $project -c Release -r win-x64 --self-contained false -o "$PSScriptRoot\dist\small"
exit $LASTEXITCODE
