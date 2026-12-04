"""Totals a `dotnet-gcdump report` by type (critterstack#15): the report prints one line per type and size bucket with the
size of ONE object and the count, so the heap's big consumers only show once multiplied out. Prints the top types by
total bytes and the share by owner (critterstack, Bobcat, Fisher/JasperFx, Wolverine, runtime).

Usage: python3 gcdump_top.py report.txt [top-n]
"""
import collections
import re
import sys

LINE = re.compile(r"^\s*([\d,]+)\s+([\d,]+)\s+(.+?)\s+\[(.+)\]\s*$")
BUCKET = re.compile(r"\s+\(Bytes > [^)]+\)")


def main():
    top = int(sys.argv[2]) if len(sys.argv) > 2 else 30
    totals = collections.Counter()
    counts = collections.Counter()
    heap = None
    for line in open(sys.argv[1]):
        if "GC Heap bytes" in line:
            heap = int(line.split()[0].replace(",", ""))
        match = LINE.match(line)
        if not match:
            continue
        size, count, name, assembly = match.groups()
        name = BUCKET.sub("", name)
        totals[(name, assembly)] += int(size.replace(",", "")) * int(count.replace(",", ""))
        counts[(name, assembly)] += int(count.replace(",", ""))

    total = sum(totals.values())
    print(f"GC heap {heap / 1048576 if heap else total / 1048576:.0f} MB live (after the full GC a gcdump forces)\n")
    owners = collections.Counter()
    for (name, assembly), size in totals.items():
        text = name + " " + assembly
        owner = ("critterstack" if "CritterStack." in text else "Bobcat" if "Bobcat" in text
                 else "Fisher / JasperFx" if ("Fisher" in text or "JasperFx" in text) else "Wolverine" if "Wolverine" in text
                 else "runtime / framework")
        owners[owner] += size
    print("by owner (type or its assembly)")
    for owner, size in owners.most_common():
        print(f"  {owner:24} {size / 1048576:8.1f} MB  {size / total:6.1%}")
    print("\ntop types by total bytes")
    for (name, assembly), size in totals.most_common(top):
        print(f"  {size / 1048576:8.1f} MB  {counts[(name, assembly)]:>10,}  {name[:110]}  [{assembly}]")


if __name__ == "__main__":
    main()
