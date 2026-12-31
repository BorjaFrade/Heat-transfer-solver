#!/usr/bin/env python3
"""Measure the CPU time and memory of every example and compare them with the saved values.

python3 benchmarks/benchmark.py                          compare with this computer's values
python3 benchmarks/benchmark.py --save                   save the values of this version
python3 benchmarks/benchmark.py --save --reason "..."    accept a value that got worse
"""
import argparse, copy, datetime, json, os, platform, re, statistics, subprocess, sys, tempfile, time
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
RESULTS = HERE / "results"
HEAT = ROOT / "app/cli/bin/Release/net10.0/heat"
# A value is worse when it exceeds the saved one by both the share and the amount.
LIMITS = {"cpu_s": (0.10, 0.05), "memory_mb": (0.05, 5), "steps": (0.02, 1)}
NAMES = {"cpu_s": "CPU time", "memory_mb": "memory", "steps": "steps"}
DEGREES = 0.01
# Another processor rounds differently and can place a few nodes elsewhere.
DEGREES_ELSEWHERE = 0.05


def cases():
    """The examples as they are, plus finer meshes in which the solver does most of the work."""
    found = {p.stem: (json.loads(p.read_text("utf-8")), []) for p in sorted((ROOT / "examples").glob("*.json"))}

    def finer(name, spacing, layers=None, **time):
        case = copy.deepcopy(found[name][0])
        case["settings"]["mesh"].update(level="Custom", spacing_mm=spacing)
        case["settings"]["time"].update(time)
        if layers:
            case["settings"]["geometry"]["layers"] = layers
        return case, []

    automatic = {"mode": "Automatic", "dt": 0, "integrator": "BDF2"}
    found["fine: plate"] = finer("plate", 0.5, **automatic)
    found["fine: block"] = finer("block", 1.5, 25, **automatic)
    found["fine: radiative-plate"] = finer("radiative-plate", 1.5, **automatic)
    solid = json.loads((HERE / "pin-fin.json").read_text("utf-8"))
    found["solid: pin-fin"] = solid, []
    found["solid: pin-fin, steady"] = solid, ["--steady"]
    return found


def machine():
    system = {"Darwin": "macOS"}.get(platform.system(), platform.system())
    chip = platform.machine()
    if system == "macOS":
        chip = subprocess.run(["sysctl", "-n", "machdep.cpu.brand_string"], capture_output=True, text=True).stdout.strip() or chip
    elif Path("/proc/cpuinfo").exists():
        name = re.search(r"model name\s*:\s*(.+)", Path("/proc/cpuinfo").read_text())
        chip = name[1] if name else chip
    return {"system": system, "architecture": platform.machine(), "chip": chip, "cores": os.cpu_count()}


def run(file, options, folder):
    """Run one case in its own process. Return its CPU time, peak memory and result."""
    with open(folder / "output.txt", "w+", encoding="utf-8") as output, open(folder / "errors.txt", "w+", encoding="utf-8") as errors:
        start = time.perf_counter()
        process = subprocess.Popen([HEAT, "run", file, "--out", folder / "run", *options], stdout=output, stderr=errors)
        _, status, used = os.wait4(process.pid, 0)
        elapsed = time.perf_counter() - start
        process.returncode = os.waitstatus_to_exitcode(status)
        output.seek(0), errors.seek(0)
        text = output.read()
        if process.returncode:
            raise SystemExit(f"{file.stem} failed: {errors.read().strip()}")
    found = re.match(r"\S+ s, (\d+) steps, (\d+) values, maximum (\S+) ", text)
    # macOS gives the peak memory in bytes and Linux in KiB.
    memory = used.ru_maxrss / (1 if sys.platform == "darwin" else 1 / 1024) / 1e6
    return {"cpu_s": used.ru_utime + used.ru_stime, "time_s": elapsed, "memory_mb": memory,
            "steps": int(found[1]), "values": int(found[2]), "maximum_c": float(found[3])}


def measure(selected, repeats):
    """Alternate the cases, so that a slow moment does not fall on a single one."""
    runs = {name: [] for name in selected}
    with tempfile.TemporaryDirectory() as temporary:
        folder = Path(temporary)
        for i, (name, (case, _)) in enumerate(selected.items()):
            (folder / f"{i}.json").write_text(json.dumps(case), "utf-8")
        for turn in range(repeats):
            for i, (name, (_, options)) in enumerate(selected.items()):
                if sys.stdout.isatty():
                    print(f"\r  Run {turn + 1} of {repeats}: {name:<28}", end="", flush=True)
                runs[name].append(run(folder / f"{i}.json", options, folder))
        if sys.stdout.isatty():
            print("\r" + " " * 60 + "\r", end="")
    result = {}
    for name, all_runs in runs.items():
        median = {key: statistics.median(r[key] for r in all_runs) for key in all_runs[0]}
        result[name] = {"cpu_s": round(median["cpu_s"], 3), "time_s": round(median["time_s"], 3), "memory_mb": round(median["memory_mb"], 1),
                        "steps": round(median["steps"]), "values": round(median["values"]), "maximum_c": round(median["maximum_c"], 4)}
    return result


def worse(now, before, keys, degrees=DEGREES):
    found = []
    for key in keys:
        share, amount = LIMITS[key]
        if now[key] > before[key] * (1 + share) and now[key] > before[key] + amount:
            found.append(f"{NAMES[key]} {before[key]:g} -> {now[key]:g} ({now[key] / before[key] - 1:+.0%})")
    if abs(now["maximum_c"] - before["maximum_c"]) > degrees:
        found.append(f"maximum {before['maximum_c']:g} -> {now['maximum_c']:g} °C")
    return found


def percent(new, old):
    return f"{new / old - 1:+.0%}".replace("-0%", "0%").replace("+0%", "0%")


def show(now, before):
    print(f"\n  {'Case':<26}{'Time [s]':>9}{'':>8}{'CPU [s]':>9}{'':>8}{'Memory [MB]':>13}{'':>8}{'Steps':>8}")
    for name, value in now.items():
        old = before.get(name)
        change = {k: percent(value[k], old[k]) if old else "new" for k in ("time_s", "cpu_s", "memory_mb")}
        print(f"  {name:<26}{value['time_s']:>9.2f}{change['time_s']:>8}{value['cpu_s']:>9.2f}{change['cpu_s']:>8}{value['memory_mb']:>13.0f}{change['memory_mb']:>8}{value['steps']:>8}")
    shared = [n for n in now if n in before]
    if shared:
        cpu = sum(now[n]["cpu_s"] for n in shared) / sum(before[n]["cpu_s"] for n in shared) - 1
        print(f"\n  All together: {cpu:+.1%} CPU time")


def tables():
    text, latex = [], []
    for file in sorted(RESULTS.glob("*.json")):
        data = json.loads(file.read_text("utf-8"))
        m, versions = data["machine"], data["versions"]
        text += [f"### {m['chip']}, {m['cores']} cores, {m['system']}", ""]
        shown = list(versions)[-3:][::-1]
        for version in shown:
            v = versions[version]
            text.append(f"- **{version}**: {v['date']}, commit `{v['commit']}`, median of {v['repeats']} runs.")
            text += [f"  - Accepted: {reason}" for reason in v["reasons"]]
        text += ["", "| Case | Values | " + " | ".join(f"{v} time [s] | {v} CPU [s] | {v} memory [MB] | {v} steps" for v in shown) + " |",
                 "|---|---:|" + "---:|" * 4 * len(shown)]
        for name, latest in versions[shown[0]]["cases"].items():
            row = [name, f"{latest['values']:,}"]
            for version in shown:
                c = versions[version]["cases"].get(name)
                row += [f"{c['time_s']:.2f}", f"{c['cpu_s']:.2f}", f"{c['memory_mb']:.0f}", f"{c['steps']:,}"] if c else [""] * 4
            text.append("| " + " | ".join(row) + " |")
        text.append("")
        v = versions[shown[0]]
        latex += [rf"\section{{{m['chip']}, {m['cores']} cores, {m['system']}}}",
                  f"HeatSim {shown[0]}, {v['date']}. Median of {v['repeats']} runs.", "", r"\begin{center}\small", r"\begin{tabular}{lrrrrr}", r"\toprule",
                  r"Case & Temperatures & Steps & Time [s] & CPU [s] & Memory [MB]\\\midrule",
                  *(f"{n} & {c['values']:,} & {c['steps']:,} & {c['time_s']:.2f} & {c['cpu_s']:.2f} & {c['memory_mb']:.0f}\\\\" for n, c in v["cases"].items()),
                  r"\bottomrule", r"\end{tabular}", r"\end{center}"]
    (ROOT / "guide/performance.tex").write_text("% Written by benchmarks/benchmark.py --save\n" + "\n".join(latex) + "\n", "utf-8")
    readme = HERE / "README.md"
    start, end = "<!-- results -->\n", "<!-- end -->"
    old = readme.read_text("utf-8")
    readme.write_text(old[:old.index(start) + len(start)] + "\n" + "\n".join(text) + "\n" + old[old.index(end):], "utf-8")


def main():
    options = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    options.add_argument("--save", action="store_true", help="save the values as the ones to beat")
    options.add_argument("--reason", help="why a worse value is acceptable")
    options.add_argument("--repeat", type=int, help="runs of each case (5 to compare, 10 to save)")
    options.add_argument("--case", action="append", help="only this case; repeat it for several")
    options.add_argument("--quick", action="store_true", help="one run; check only the steps and temperatures")
    o = options.parse_args()
    if sys.platform == "win32":
        raise SystemExit("The benchmark runs on macOS and Linux.")
    if not HEAT.exists():
        raise SystemExit("Build HeatSim first: bash run.sh --build-only")
    if o.save and (o.case or o.quick):
        raise SystemExit("Save all the cases together.")
    if o.reason and not o.save:
        raise SystemExit("--reason needs --save.")
    selected = cases()
    if o.case:
        unknown = set(o.case) - set(selected)
        if unknown:
            raise SystemExit(f"Unknown case: {', '.join(sorted(unknown))}. Choose from: {', '.join(selected)}")
        selected = {n: selected[n] for n in o.case}

    computer = machine()
    label = f"{computer['chip']}, {computer['cores']} cores, {computer['system']}"
    file = RESULTS / (re.sub(r"[^a-z0-9]+", "-", f"{computer['system']} {computer['chip']} {computer['cores']} cores".lower()).strip("-") + ".json")
    saved = json.loads(file.read_text("utf-8")) if file.exists() else {"machine": computer, "versions": {}}
    keys = ["cpu_s", "memory_mb", "steps"]
    version, before = "", {}
    if saved["versions"]:
        version, reference = list(saved["versions"].items())[-1]
        before = reference["cases"]
    degrees = DEGREES if before else DEGREES_ELSEWHERE
    quick = o.quick or not before and not o.save
    if quick:
        keys = ["steps"]
        # Steps and temperatures hardly depend on the computer, so any file serves.
        if not before:
            for other in sorted(RESULTS.glob("*.json")):
                version, reference = list(json.loads(other.read_text("utf-8"))["versions"].items())[-1]
                before = reference["cases"]
    repeats = 1 if quick else o.repeat or (10 if o.save else 5)
    print(f"  {label}")
    if quick and not o.quick:
        print("  No saved times for this computer. Checking steps and temperatures only.\n"
              "  Save them with: python3 benchmarks/benchmark.py --save")
    elif before:
        print(f"  Comparing with version {version}, median of {repeats} runs")

    now = measure(selected, repeats)
    problems = {n: w for n in now if n in before and (w := worse(now[n], before[n], keys, degrees))}
    if problems and not quick:
        # Another program can slow a run down. Only a repeated result counts.
        print("  Repeating the cases that got worse")
        again = measure({n: selected[n] for n in problems}, repeats)
        for name in problems:
            now[name]["cpu_s"] = min(now[name]["cpu_s"], again[name]["cpu_s"])
            now[name]["memory_mb"] = min(now[name]["memory_mb"], again[name]["memory_mb"])
        problems = {n: w for n in problems if (w := worse(now[n], before[n], keys))}
    if quick:
        print(f"  {sum(n in before for n in now)} of {len(now)} cases compared")
    else:
        show(now, before)
    for name, found in problems.items():
        print(f"  WORSE  {name}: {'; '.join(found)}")
    if problems and o.save and not o.reason and sys.stdin.isatty():
        o.reason = input("\n  Why is this acceptable? (empty to cancel) ").strip()
    if problems and not (o.save and o.reason):
        print("\n  Improve the change, or accept it and say why:\n"
              '  python3 benchmarks/benchmark.py --save --reason "..."', file=sys.stderr)
        return 1
    if o.save:
        current = re.search(r'^version = "(.+?)"', (ROOT / "core/Cargo.toml").read_text("utf-8"), re.M)[1]
        git = lambda *a: subprocess.run(["git", "-C", ROOT, *a], capture_output=True, text=True).stdout.strip()
        reasons = saved["versions"].pop(current, {}).get("reasons", [])
        if problems:
            reasons.append(f"{o.reason} ({'. '.join(f'{n}: ' + ', '.join(f) for n, f in problems.items())})")
        changed = git("status", "--porcelain", "--untracked-files=no", "--", "core", "app", "examples")
        saved["versions"][current] = {"date": datetime.date.today().isoformat(), "commit": git("rev-parse", "--short=7", "HEAD") + (" with changes" if changed else ""),
                                      "repeats": repeats, "reasons": reasons, "cases": now}
        RESULTS.mkdir(exist_ok=True)
        file.write_text(json.dumps(saved, indent=1, ensure_ascii=False) + "\n", "utf-8")
        tables()
        print(f"\n  Saved version {current} in {file.relative_to(ROOT)}")
    elif any(n in before for n in now):
        print("  Nothing got worse.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
