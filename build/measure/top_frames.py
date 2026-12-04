"""Summarises a dotnet-trace CPU sample (converted to speedscope) for critterstack#15.

dotnet-trace's dotnet-sampled-thread-time profile samples every managed thread about 100 times a second, blocked or not, and
marks a sample taken while the thread ran managed code with a CPU_TIME pseudo-frame. Busy time is those samples plus the
UNMANAGED_CODE_TIME samples taken inside SQLite (native work on a managed thread); the rest is waiting. Each remaining stack is then charged to an OWNER, the frame nearest the leaf that belongs to
critterstack (CritterStack.*) or Bobcat (Bobcat.*), else the nearest Wolverine / JasperFx / Fisher / ASP.NET frame, else the
runtime. Printed: the owner split, the top frames by inclusive and by self time, and the top critterstack and Bobcat
frames by inclusive time.

Usage: python3 top_frames.py trace.speedscope.json [top-n]
"""
import collections
import json
import sys


OWNERS = [
    ("critterstack", ("CritterStack.",)),
    ("Bobcat", ("Bobcat",)),
    ("Wolverine", ("Wolverine",)),
    ("JasperFx / Fisher", ("JasperFx", "Fisher", "Weasel")),
    ("ASP.NET / SignalR", ("Microsoft.AspNetCore", "Microsoft.Extensions")),
    ("SQLite", ("Microsoft.Data.Sqlite", "SQLitePCL")),
    ("System.Text.Json", ("System.Text.Json",)),
]


def module_of(name):
    return name.split("!", 1)[0] if "!" in name else ""


def method_of(name):
    return name.split("!", 1)[1] if "!" in name else name


def owner_of(stack, names):
    for group, prefixes in OWNERS[:2]:
        for frame in reversed(stack):
            if method_of(names[frame]).startswith(prefixes):
                return group
    for frame in reversed(stack):
        method = method_of(names[frame])
        for group, prefixes in OWNERS[2:]:
            if method.startswith(prefixes):
                return group
    return "runtime / other"


NATIVE_WORK = ("SQLitePCL", "Microsoft.Data.Sqlite")


def is_busy(stack, names):
    frames = [method_of(names[f]) for f in stack]
    if "CPU_TIME" in frames:
        return True
    return frames[-1] == "UNMANAGED_CODE_TIME" and any(f.startswith(NATIVE_WORK) for f in frames[-4:])


def stacks(profile):
    """(stack, weight) pairs from a sampled or evented speedscope profile."""
    if profile["type"] == "sampled":
        for stack, weight in zip(profile["samples"], profile["weights"]):
            yield stack, weight
        return
    current = []
    last = profile.get("startValue", 0)
    for event in profile["events"]:
        at = event["at"]
        if current and at > last:
            yield list(current), at - last
        last = at
        if event["type"] == "O":
            current.append(event["frame"])
        elif current:
            current.pop()


def main():
    path = sys.argv[1]
    top = int(sys.argv[2]) if len(sys.argv) > 2 else 25
    with open(path) as f:
        data = json.load(f)
    names = [frame["name"] for frame in data["shared"]["frames"]]

    total = busy = 0.0
    owners = collections.Counter()
    inclusive = collections.Counter()
    self_time = collections.Counter()
    for profile in data["profiles"]:
        for stack, weight in stacks(profile):
            total += weight
            if not stack or not is_busy(stack, names):
                continue
            busy += weight
            owners[owner_of(stack, names)] += weight
            self_time[method_of(names[next(f for f in reversed(stack) if method_of(names[f]) not in ("CPU_TIME", "UNMANAGED_CODE_TIME"))])] += weight
            for name in {method_of(names[f]) for f in stack} - {"Threads", "(Non-Activities)", "CPU_TIME", "UNMANAGED_CODE_TIME"}:
                inclusive[name] += weight

    if busy == 0:
        print("no busy samples")
        return
    print(f"sampled {total:.0f} ms of thread time, {busy:.0f} ms not waiting ({busy / total:.1%})\n")
    print("owner (nearest frame to the leaf)          share of busy time")
    for owner, weight in owners.most_common():
        print(f"  {owner:40} {weight / busy:6.1%}  {weight:10.0f} ms")

    def show(title, counter, keep=lambda n: True):
        print(f"\n{title}")
        for name, weight in [(n, w) for n, w in counter.most_common() if keep(n)][:top]:
            print(f"  {weight / busy:6.1%}  {name[:150]}")

    show("top frames by inclusive time", inclusive)
    show("top frames by self time", self_time)
    show("critterstack (CritterStack.*) frames by inclusive time", inclusive, lambda n: n.startswith("CritterStack."))
    show("Bobcat frames by inclusive time", inclusive, lambda n: n.startswith("Bobcat"))


if __name__ == "__main__":
    main()
