#!/usr/bin/env bash
# SBOM (CycloneDX JSON) binarki ksef: pakiety NuGet z grafu, który naprawdę trafia do binarki (bez narzędzi
# budowania), plus to, czego CycloneDX nie widzi — wersja biblioteki MF z taga submodułu i środowisko .NET
# wkompilowane w binarkę Native AOT. Użycie: scripts/sbom.sh <wersja> <rid> <plik.cdx.json>
set -euo pipefail
cd "$(dirname "$0")/.."

version=$1 rid=$2 out=$3
mkdir -p "$(dirname "$out")"
# Bez --recursive: osobna analiza projektu MF dałaby jego własne (starsze) wersje pakietów zamiast tych,
# które rozwiązuje KsefCli (np. System.Security.Cryptography.* dla net11.0, a nie dla netstandard2.0).
dotnet tool run dotnet-CycloneDX -- src/KsefCli/KsefCli.csproj -tfm net11.0 -rt "$rid" -c Release \
    --exclude-dev --include-project-references --set-name ksef --set-version "$version" \
    --output-format Json -o "$(dirname "$out")" -fn "$(basename "$out")" >&2

mf=$(git -C external/ksef-client-csharp describe --tags --exact-match 2>/dev/null \
    || git -C external/ksef-client-csharp rev-parse --short HEAD)
# Wersja runtime'u z pakietu, z którego linkuje Native AOT, a nie z SDK (BundledNETCoreAppPackageVersion):
# mogą się różnić (SDK 11 budował net10.0 z runtime'em 10.0.x).
runtime=$(dotnet msbuild src/KsefCli -p:KsefAot=true -p:RuntimeIdentifier="$rid" -t:ProcessFrameworkReferences \
    -getItem:PackageDownload | python3 -c '
import json, sys
name = "Microsoft.NETCore.App.Runtime.NativeAOT." + sys.argv[1]
found = {i["Version"].strip("[]") for i in json.load(sys.stdin)["Items"]["PackageDownload"] if i["Identity"] == name}
sys.exit(f"sbom: {name}: oczekiwano jednej wersji, jest {sorted(found)}") if len(found) != 1 else print(found.pop())
' "$rid")
# Gdy obok leży archiwum, wersja musi zgadzać się z zapisaną w samej binarce („11.0.1+<commit>”).
archive=${out%.cdx.json}
if [ "$archive" != "$out" ] && [ -f "$archive" ]; then
    python3 - "$archive" "$runtime" <<'PY'
import sys, tarfile
archive, runtime = sys.argv[1:]
with tarfile.open(archive) as tar:
    binary = next(tar.extractfile(m).read() for m in tar if m.isfile() and m.name.endswith("/ksef"))
if f"{runtime}+".encode() not in binary:
    sys.exit(f"sbom: w binarce z {archive} nie ma .NET {runtime}")
PY
fi

python3 - "$out" "$version" "$rid" "$mf" "$runtime" <<'PY'
import json, sys
path, version, rid, mf, runtime = sys.argv[1:]
bom = json.load(open(path, encoding="utf-8"))
mf_url = "https://github.com/CIRFMF/ksef-client-csharp"
for c in bom.get("components", []):
    if c["name"] in ("KSeF.Client", "KSeF.Client.Core"):
        # Projekt z submodułu (bez numeru w csproj): wersja = tag biblioteki MF.
        c["version"] = mf
        c["purl"] = f"pkg:github/CIRFMF/ksef-client-csharp@{mf}"
        c["licenses"] = [{"license": {"id": "MIT"}}]
        c["externalReferences"] = [{"type": "vcs", "url": mf_url}]
    elif c["name"] == "Ksef.Fa3":
        c["version"] = version
# Native AOT: runtime .NET jest częścią binarki — bez tego skaner nie dopasuje luk w samym .NET.
root = bom["metadata"]["component"]
added = []
for name in (f"Microsoft.NETCore.App.Runtime.{rid}", f"runtime.{rid}.Microsoft.DotNet.ILCompiler"):
    ref = f"pkg:nuget/{name}@{runtime}"
    bom.setdefault("components", []).append({
        "type": "framework", "bom-ref": ref, "name": name, "version": runtime, "purl": ref,
        "licenses": [{"license": {"id": "MIT"}}],
    })
    added.append(ref)
for d in bom.get("dependencies", []):
    if d.get("ref") == root.get("bom-ref"):
        d.setdefault("dependsOn", []).extend(added)
json.dump(bom, open(path, "w", encoding="utf-8"), indent=2, ensure_ascii=False)
PY
echo "$out"
