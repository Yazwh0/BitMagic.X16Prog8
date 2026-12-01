#!/bin/sh
# Builds X16D (from ../BitMagic), the debug mode and its NuGet packages, then runs the end to end DAP tests (headless).
set -e
MSBUILD="${MSBUILD:-/c/Program Files/Microsoft Visual Studio/18/Community/MSBuild/Current/Bin/amd64/MSBuild.exe}"
"$MSBUILD" ../BitMagic/BitMagic.X16Debugger/X16D/X16D.csproj -restore -p:Configuration=Debug -p:Platform=x64 -v:q -nologo
dotnet pack src/BitMagic.X16Prog8 -c Debug -nologo -v q
"$MSBUILD" src/BitMagic.X16Prog8.Debugger/BitMagic.X16Prog8.Debugger.csproj -restore -t:Build,Pack -p:Configuration=Debug -p:Platform=x64 -v:q -nologo
(cd vscode && npm run compile)
dotnet test tests/BitMagic.X16Prog8.DapTests -nologo "$@"
