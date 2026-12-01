"""Samples one process once a second for N seconds (critterstack#15), macOS only.

Prints CSV: elapsed seconds, physical footprint MB, resident MB, CPU % over the last second (100 = one core). Physical
footprint is what Activity Monitor calls Memory and what the kernel charges the process (compressed and swapped pages
included), read with proc_pid_rusage, so it does not fall when the system compresses a runaway the way resident size does.
"""
import ctypes
import sys
import time

libc = ctypes.CDLL("/usr/lib/libSystem.dylib")


class RusageInfoV2(ctypes.Structure):
    _fields_ = [
        ("uuid", ctypes.c_uint8 * 16),
        ("user_time", ctypes.c_uint64),
        ("system_time", ctypes.c_uint64),
        ("pkg_idle_wkups", ctypes.c_uint64),
        ("interrupt_wkups", ctypes.c_uint64),
        ("pageins", ctypes.c_uint64),
        ("wired_size", ctypes.c_uint64),
        ("resident_size", ctypes.c_uint64),
        ("phys_footprint", ctypes.c_uint64),
        ("proc_start_abstime", ctypes.c_uint64),
        ("proc_exit_abstime", ctypes.c_uint64),
        ("child_user_time", ctypes.c_uint64),
        ("child_system_time", ctypes.c_uint64),
        ("child_pkg_idle_wkups", ctypes.c_uint64),
        ("child_interrupt_wkups", ctypes.c_uint64),
        ("child_pageins", ctypes.c_uint64),
        ("child_elapsed_abstime", ctypes.c_uint64),
        ("diskio_bytesread", ctypes.c_uint64),
        ("diskio_byteswritten", ctypes.c_uint64),
    ]


class Timebase(ctypes.Structure):
    _fields_ = [("numer", ctypes.c_uint32), ("denom", ctypes.c_uint32)]


timebase = Timebase()
libc.mach_timebase_info(ctypes.byref(timebase))


def read(pid):
    info = RusageInfoV2()
    if libc.proc_pid_rusage(pid, 2, ctypes.byref(info)) != 0:
        return None
    cpu_ns = (info.user_time + info.system_time) * timebase.numer / timebase.denom
    return cpu_ns, info.phys_footprint, info.resident_size


def main():
    pid, seconds = int(sys.argv[1]), int(sys.argv[2])
    print("seconds,footprint_mb,resident_mb,cpu_percent")
    start = time.time()
    last = read(pid)
    last_at = start
    while time.time() - start < seconds:
        time.sleep(1)
        now = read(pid)
        if now is None:
            break
        at = time.time()
        cpu = (now[0] - last[0]) / ((at - last_at) * 1e9) * 100
        print(f"{at - start:.0f},{now[1] / 1048576:.0f},{now[2] / 1048576:.0f},{cpu:.0f}", flush=True)
        last, last_at = now, at


if __name__ == "__main__":
    main()
