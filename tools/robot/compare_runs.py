"""Compares robot runs with the baseline, tour by tour and step by step.

  python tools/robot/compare_runs.py LABEL [TOUR ...]     compare logs/robot/TOUR.LABEL.log with TOUR.base*.log
  python tools/robot/compare_runs.py --noise              list what the baseline runs disagree about

What is compared: every spoken line in order, attached hooks, warnings and errors, audit results.
Left out: MelonLoader's own network messages, and items picked up by chance while walking.
A step whose baseline runs are all alike must be exactly alike. In the other steps (walking people,
distances) numbers are ignored, and a line counts as a difference when no baseline run ever had it,
or when every baseline run had it and it is gone. Exit code 0 = no difference, 1 = differences,
2 = something could not be compared (never treat that as passed).
"""
import re
import sys
from pathlib import Path

LOGS = Path(__file__).resolve().parents[2] / "logs" / "robot"
TIME = re.compile(r"^\[\d\d:\d\d:\d\d\.\d+\] ?")
PREFIX = "[SO2RAccess] "
HOOK = re.compile(r"hook attached|patch(es)? applied|hook applied|initialized\.$", re.I)
PROBLEM = re.compile(r"\b(error|warning|exception|failed)\b", re.I)
AUDIT = re.compile(r"audit", re.I)
# MelonLoader's own web request at the start, not the mod; the runner now switches it off.
LOADER_NETWORK = re.compile(r"^\[Il2CppAssemblyGenerator\]|^--->? .*(HttpRequestException|inner exception)|melonloader\.com|^---> System\.|^at System\.Net\.")
# Walking picks up random items ("Ruby x1"); which ones is luck.
PICKUP = re.compile(r"^[^.:,]+ x\d+$")
# Times and frame dependent values inside otherwise fixed lines.
MILLISECONDS = re.compile(r"\b\d+([.,]\d+)? ?ms\b")
NUMBER = re.compile(r"\d+(?:[.,]\d+)?")


def read(path):
    """Returns (steps, result): steps = list of (title, spoken lines, other lines)."""
    steps, result = [("start", [], [])], None
    for raw in path.read_text(encoding="utf-8", errors="replace").splitlines():
        line = TIME.sub("", raw).replace(PREFIX, "").strip()
        if line.startswith("[ROBOT] "):
            text = line[8:]
            if text.startswith("STEP "):
                steps.append((text, [], []))
            elif text.startswith("RESULT "):
                result = text[7:]
            elif text.startswith("blocked ") and "for this run" not in text:
                steps[-1][2].append(text)
            continue
        if LOADER_NETWORK.search(line):
            continue
        if line.startswith("[SR] "):
            if not (steps[-1][0].split(": ")[-1].startswith("wait-") and PICKUP.match(line[5:])):
                steps[-1][1].append(line[5:])
        elif HOOK.search(line) or PROBLEM.search(line) or AUDIT.search(line):
            steps[-1][2].append(MILLISECONDS.sub("# ms", line))
    return steps, result


def masked(line):
    return NUMBER.sub("#", line)


def step_differences(name, bases, new):
    """bases: list of line lists; new: line list."""
    if all(b == bases[0] for b in bases):
        if new == bases[0]:
            return []
        gone = [l for l in bases[0] if l not in new]
        extra = [l for l in new if l not in bases[0]]
        if not gone and not extra:
            return [f"{name}: same lines, other order or count ({len(bases[0])} -> {len(new)})"]
        return [f"{name}: missing: {l}" for l in gone] + [f"{name}: new: {l}" for l in extra]
    seen = {masked(l) for b in bases for l in b}
    always = set.intersection(*({masked(l) for l in b} for b in bases))
    have = {masked(l) for l in new}
    return ([f"{name}: missing (unsteady step): {l}" for l in sorted(always - have)]
            + [f"{name}: new (unsteady step): {l}" for l in new if masked(l) not in seen])


def baselines(tour):
    return sorted(LOGS.glob(f"{tour}.base*.log"))


def compare(tour, label):
    path = LOGS / f"{tour}.{label}.log"
    base_paths = baselines(tour)
    if len(base_paths) < 2 or not path.exists():
        return 2, [f"cannot compare: {len(base_paths)} baseline runs, new log {'found' if path.exists() else 'missing'}"]
    new, result = read(path)
    bases = [read(p)[0] for p in base_paths]
    if any(run[1] != "passed" for run in map(read, base_paths)):
        return 2, ["cannot compare: a baseline run did not pass"]
    titles = [step[0] for step in bases[0]]
    if [step[0] for step in new] != titles[:len(new)]:
        return 2, [f"the tour has other steps than the baseline; result of the new run: {result}"]
    out = []
    if result != "passed":
        # Still compare the steps it reached: the first difference is usually the cause.
        out.append(f"the run did not pass: {result or 'no result, crashed or frozen'}; steps reached: {len(new)} of {len(titles)}")
    elif len(new) != len(titles):
        return 2, ["the run passed with fewer steps than the baseline"]
    for i, (title, spoken, other) in enumerate(new):
        out += step_differences(title, [b[i][1] for b in bases], spoken)
        out += step_differences(title + " [log]", [sorted(b[i][2]) for b in bases], sorted(other))
    return (1 if out else 0), out


def noise():
    for tour in sorted({p.name.split(".")[0] for p in LOGS.glob("*.base*.log")}):
        runs = [read(p) for p in baselines(tour)]
        bases = [r[0] for r in runs]
        if any(r[1] != "passed" for r in runs) or len({len(b) for b in bases}) != 1:
            print(f"{tour}: baseline runs did not all pass: {[r[1] for r in runs]}")
            continue
        unsteady = []
        for i in range(len(bases[0])):
            for part, what in ((1, "speech"), (2, "log")):
                lists = [b[i][part] if part == 1 else sorted(b[i][part]) for b in bases]
                if any(l != lists[0] for l in lists):
                    odd = sorted({l for x in lists for l in x if not all(l in y for y in lists)})
                    unsteady.append(f"   {bases[0][i][0]} ({what}): {odd[:3] or 'order or count only'}")
        print(f"{tour}: {len(bases)} runs, {len(bases[0])} steps, {len(unsteady)} unsteady")
        print("\n".join(l[:300] for l in unsteady), end="\n" if unsteady else "")


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    if len(sys.argv) < 2:
        sys.exit(__doc__)
    if sys.argv[1] == "--noise":
        return noise()
    label = sys.argv[1]
    tours = sys.argv[2:] or sorted(p.name.split(".")[0] for p in LOGS.glob(f"*.{label}.log"))
    worst = 0 if tours else 2
    for tour in tours:
        code, lines = compare(tour, label)
        worst = max(worst, code)
        print(f"{tour}: {('same as the baseline', 'DIFFERENT', 'NOT COMPARED')[code]}")
        for line in lines[:40]:
            print("   " + line[:400])
        if len(lines) > 40:
            print(f"   ... and {len(lines) - 40} more")
    sys.exit(worst)


if __name__ == "__main__":
    main()
