"""Operator QA only. No path, PID or external process supplied by the caller."""
import contextlib
import subprocess
import sys
import time
import psutil

NORMAL = psutil.NORMAL_PRIORITY_CLASS
LOW = psutil.BELOW_NORMAL_PRIORITY_CLASS


class Lease:
    def __init__(self):
        self.child = subprocess.Popen([sys.executable, "-I", "-S", "-c", "import time;time.sleep(10)"],
                                      creationflags=subprocess.CREATE_NO_WINDOW | subprocess.NORMAL_PRIORITY_CLASS)
        self.target = psutil.Process(self.child.pid)
        self.birth = self.target.create_time()
        self.until = time.monotonic() + 3
        self.original = self.target.nice()
        self.owners = set()

    def alive(self):
        return self.child.poll() is None and self.target.is_running() and self.target.create_time() == self.birth

    def begin(self, owner):
        if not self.alive() or time.monotonic() >= self.until or self.original != NORMAL:
            return False
        if not self.owners:
            if self.target.nice() != self.original:
                return False
            self.target.nice(LOW)
        if self.target.nice() != LOW:
            return False
        self.owners.add(owner)
        return True

    def end(self, owner):
        if owner not in self.owners:
            return "inactive"
        self.owners.remove(owner)
        if self.owners:
            return "shared"
        if not self.alive():
            return "gone"
        if self.target.nice() != LOW:
            return "conflict"
        self.target.nice(self.original)
        return "restored" if self.target.nice() == self.original else "unknown"

    def close(self):
        if self.child.poll() is None:
            self.child.terminate()
        self.child.wait(timeout=3)


if __name__ == "__main__":
    with contextlib.closing(Lease()) as lease:
        assert lease.begin("a") and lease.begin("b")
        assert lease.end("a") == "shared" and lease.target.nice() == LOW
        assert lease.end("b") == "restored" and lease.end("b") == "inactive"
        print("PASS shared, restored, repeated")
        assert lease.begin("c")
        lease.target.nice(NORMAL)
        assert lease.end("c") == "conflict"
        print("PASS user change preserved")
        stamp = lease.birth
        lease.birth = stamp + 1
        assert not lease.begin("d")
        lease.birth = stamp
        print("PASS identity mismatch refused")
        assert lease.begin("e")
        lease.close()
        assert lease.end("e") == "gone"
        print("PASS child exited")
    with contextlib.closing(Lease()) as lease:
        lease.until = time.monotonic()
        assert not lease.begin("expired")
        print("PASS expired request refused")
