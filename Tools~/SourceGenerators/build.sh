#!/usr/bin/env bash
# Builds Runtime/Core/SourceGenerators/GameCore.SourceGenerators.dll with the C# compiler bundled in a Unity install.
# usage: Tools~/SourceGenerators/build.sh "<Unity Editor/Data folder>"
#   e.g. Tools~/SourceGenerators/build.sh "D:/Unity/Hub/Editor/2022.3.62f3/Editor/Data"
# Build with Unity 2022.3 so the generator links against Microsoft.CodeAnalysis 4.3, which Unity 2022.3 and Unity 6 both load.
# It is compiled against the .NET 6 runtime that hosts Unity's own compiler (the generator only ever runs inside that process).
set -euo pipefail
DATA="${1:?Pass the Unity Editor/Data folder}"
HERE="$(cd "$(dirname "$0")" && pwd)"
REPO="$(cd "$HERE/../.." && pwd)"
ROSLYN="$DATA/DotNetSdkRoslyn"
OUT="$REPO/Runtime/Core/SourceGenerators/GameCore.SourceGenerators.dll"
mkdir -p "$(dirname "$OUT")"
SHARED="$(ls -d "$DATA/NetCoreRuntime/shared/Microsoft.NETCore.App/"*/ | head -1)"
REFS=()
for name in System.Private.CoreLib System.Runtime System.Collections System.Collections.Immutable System.Linq System.Threading System.Text.Encoding.Extensions System.Runtime.Extensions; do
  REFS+=("-r:${SHARED}${name}.dll")
done
"$DATA/NetCoreRuntime/dotnet.exe" exec "$ROSLYN/csc.dll" \
  -nologo -target:library -optimize+ -deterministic -langversion:9 -nullable:disable -nostdlib+ -debug- \
  "${REFS[@]}" \
  -r:"$ROSLYN/Microsoft.CodeAnalysis.dll" \
  -r:"$ROSLYN/Microsoft.CodeAnalysis.CSharp.dll" \
  -out:"$OUT" "$HERE/GameCoreFactoryGenerator.cs"
echo "Built $OUT"
