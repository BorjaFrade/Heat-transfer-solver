#!/usr/bin/env python3
"""Write THIRD-PARTY-NOTICES.txt, which every package includes.

python3 packaging/notices.py          rebuild it after a dependency changes (needs a network)
python3 packaging/notices.py --check  fail when a dependency is missing from it

Run `bash run.sh --test-only` first, so that NuGet has resolved its packages.
"""
import json
import pathlib
import subprocess
import sys
import urllib.request

root = pathlib.Path(__file__).resolve().parent.parent
target = root / "THIRD-PARTY-NOTICES.txt"

# NuGet prefix, name, site and license texts under raw.githubusercontent.com.
NUGET = [
    ("Avalonia.Angle.", "ANGLE", "https://github.com/google/angle", ["google/angle/main/LICENSE"]),
    ("Avalonia", "Avalonia", "https://github.com/AvaloniaUI/Avalonia",
     ["AvaloniaUI/Avalonia/12.2.2/licence.md", "AvaloniaUI/Avalonia/12.2.2/NOTICE.md"]),
    ("SkiaSharp", "SkiaSharp and Skia", "https://github.com/mono/SkiaSharp",
     ["mono/SkiaSharp/v3.119.4/LICENSE.txt", "mono/SkiaSharp/v3.119.4/External-Dependency-Info.txt"]),
    ("HarfBuzzSharp", "HarfBuzz", "https://github.com/harfbuzz/harfbuzz", ["harfbuzz/harfbuzz/8.3.1/COPYING"]),
    ("ScottPlot", "ScottPlot", "https://github.com/ScottPlot/ScottPlot", ["ScottPlot/ScottPlot/main/LICENSE"]),
    ("CommunityToolkit.Mvvm", ".NET Community Toolkit", "https://github.com/CommunityToolkit/dotnet",
     ["CommunityToolkit/dotnet/v8.4.2/License.md", "CommunityToolkit/dotnet/v8.4.2/ThirdPartyNotices.txt"]),
    ("MicroCom.Runtime", "MicroCom", "https://github.com/kekekeks/MicroCom", ["kekekeks/MicroCom/master/LICENSE"]),
    ("Tmds.DBus.Protocol", "Tmds.DBus", "https://github.com/tmds/Tmds.DBus", ["tmds/Tmds.DBus/main/COPYING"]),
    ("ACadSharp", "ACadSharp and CSUtilities", "https://github.com/DomCR/ACadSharp",
     ["DomCR/ACadSharp/master/LICENSE", "DomCR/CSUtilities/master/LICENSE"]),
]
# Parts that no package manager lists.
RUNTIMES = [
    (".NET runtime", "https://github.com/dotnet/runtime",
     ["dotnet/runtime/v10.0.0/LICENSE.TXT", "dotnet/runtime/v10.0.0/THIRD-PARTY-NOTICES.TXT"]),
    ("Rust standard library", "https://github.com/rust-lang/rust", ["rust-lang/rust/master/LICENSE-MIT"]),
    ("MinGW-w64 runtime (Windows package)", "https://www.mingw-w64.org",
     ["mirror/mingw-w64/master/COPYING.MinGW-w64-runtime/COPYING.MinGW-w64-runtime.txt",
      "mirror/mingw-w64/master/mingw-w64-libraries/winpthreads/COPYING"]),
]
# Crates published without their license text.
CRATES = [
    ("faer", "sarah-quinones/faer-rs/main/LICENSE"),
    ("equator", "sarah-ek/equator/main/LICENSE"),
    ("nano-gemm", "sarah-ek/nano-gemm/main/LICENSE"),
    ("pulp", "sarah-quinones/pulp/main/LICENSE"),
    ("rusty_h264", "remade-with-rust/rusty_h264/main/LICENSE"),
]


def crates():
    """Crates that the solver links or builds with, on every platform."""
    data = json.loads(subprocess.run(
        ["cargo", "metadata", "--format-version", "1", "--locked", "--manifest-path", root / "core/Cargo.toml"],
        check=True, stdout=subprocess.PIPE).stdout)
    packages = {p["id"]: p for p in data["packages"]}
    nodes = {n["id"]: n for n in data["resolve"]["nodes"]}
    start = data["resolve"]["root"]
    seen, waiting = set(), [start]
    while waiting:
        node = waiting.pop()
        if node in seen:
            continue
        seen.add(node)
        waiting += [d["pkg"] for d in nodes[node]["deps"] if any(k["kind"] is None for k in d["dep_kinds"])]
    return sorted((packages[i] for i in seen - {start}), key=lambda p: (p["name"], p["version"]))


def nuget():
    file = root / "app/src/HeatEditor.App/obj/project.assets.json"
    if not file.exists():
        sys.exit("Run `bash run.sh --test-only` first.")
    libraries = json.loads(file.read_text(encoding="utf-8"))["libraries"]
    return sorted(name.replace("/", " ") for name, item in libraries.items() if item["type"] == "package")


def download(path):
    with urllib.request.urlopen("https://raw.githubusercontent.com/" + path, timeout=30) as reply:
        return reply.read().decode("utf-8-sig")


def clean(text):
    return "\n".join(line.rstrip() for line in text.replace("\r", "").strip().split("\n"))


def crate_texts(package):
    folder = pathlib.Path(package["manifest_path"]).parent
    files = sorted(f for f in folder.iterdir() if f.is_file() and f.name.upper().startswith(("LICEN", "COPYING", "UNLICENSE")))
    # A crate with several licenses to choose from is used under MIT, or else Zlib.
    chosen = [f for f in files if "MIT" in f.name.upper()] or [f for f in files if "ZLIB" in f.name.upper()]
    if chosen:
        chosen = chosen[:1] + [f for f in files if "UNICODE" in f.name.upper()]
    texts = [f.read_text(encoding="utf-8") for f in chosen or files]
    if not texts or package["name"].startswith("faer"):
        source = next((s for name, s in CRATES if package["name"].startswith(name)), None)
        if source is None:
            sys.exit(f"{package['name']} has no license text. Add its source to CRATES.")
        texts.insert(0, download(source))
    return [clean(t) for t in texts]


def section(title, site, texts):
    return "\n".join(["=" * 78, title, *([site] if site else []), "=" * 78, "", "\n\n----\n\n".join(texts), "", ""])


def build():
    groups = {}
    for package in crates():
        for text in crate_texts(package):
            groups.setdefault(" ".join(text.split()), (text, []))[1].append(f"{package['name']} {package['version']}")
    libraries, parts, left = nuget(), [], None
    left = list(libraries)
    for prefix, title, site, sources in NUGET:
        names = [n for n in left if n.startswith(prefix)]
        left = [n for n in left if n not in names]
        if names:
            parts.append(section(title, site, [clean(download(s)) for s in sources]))
    if left:
        sys.exit("Add these packages to NUGET: " + ", ".join(left))
    parts += [section(title, site, [clean(download(s)) for s in sources]) for title, site, sources in RUNTIMES]
    font = root / "app/src/HeatEditor.App/Assets/OFL.txt"
    parts.append(section("Onest font", "https://github.com/googlefonts/onest", [clean(font.read_text(encoding="utf-8"))]))
    parts += [section(", ".join(names), "", [text]) for text, names in groups.values()]
    head = """HeatSim is distributed under the MIT license in LICENSE. It includes the
components below, each under its own terms.

faer contains algorithms ported from Eigen under the Mozilla Public License
2.0. The source of every crate in the exact version listed is available at
https://crates.io/crates/NAME/VERSION and through https://docs.rs.

This file is written by packaging/notices.py.

NuGet packages
"""
    listing = "".join(f"  {n}\n" for n in libraries) + "\nRust crates\n" + \
        "".join(f"  {p['name']} {p['version']} ({p['license']})\n" for p in crates())
    return head + listing + "\nOther components\n" + "".join(f"  {t}\n" for t, _, _ in RUNTIMES) + "  Onest font\n\n" + "\n".join(parts)


if "--check" in sys.argv:
    listed = {" ".join(line.split()[:2]) for line in target.read_text(encoding="utf-8").split("\n" + "=" * 78)[0].splitlines()
              if line.startswith("  ")}
    missing = [n for n in nuget() + [f"{p['name']} {p['version']}" for p in crates()] if n not in listed]
    if missing:
        sys.exit("THIRD-PARTY-NOTICES.txt lacks " + ", ".join(missing) + ". Run python3 packaging/notices.py.")
    print("THIRD-PARTY-NOTICES.txt lists every dependency.")
else:
    target.write_text(build(), encoding="utf-8", newline="\n")
    print(f"Wrote {target.name}, {target.stat().st_size // 1024} KiB.")
