"""Checks that Radiance hooks into the renderer and draws, also after failed first tries.

Needs a Debug build. Set RADIANCE_HOOKFAIL to the number of tries that shall fail before the game starts:

    $env:RADIANCE_HOOKFAIL = '2'
    pwsh -File Workspace/tools/session/session.ps1 -Build _wt-Radiance-x -Check <this file>
"""

import os
import subprocess
import sys
import time
from pathlib import Path

SLOT = os.environ["S1_SLOT"]
S1 = next(p / "Workspace" / "tools" / "bridge" / "s1.py" for p in Path(__file__).resolve().parents
          if (p / "Workspace" / "tools" / "bridge" / "s1.py").exists())
FAIL = int(os.environ.get("RADIANCE_HOOKFAIL") or 0)

results = []


def s1(*args):
    run = subprocess.run([sys.executable, str(S1), "--slot", SLOT, *args], capture_output=True, text=True,
                         encoding="utf-8", errors="replace")
    if run.returncode:
        print(f"s1 {args[0]} ended with {run.returncode}: {run.stderr.strip()}")
    return run.stdout


def log():
    return s1("log", "--grep", "[Radiance]", "-n", "1000")


def check(name, ok, seen=""):
    results.append(ok)
    print(f"{'PASS' if ok else 'FAIL'}  {name}  {seen}".rstrip())


# The slot keeps the player's own choice, which may be off, so the script picks a step itself.
print(s1("run", "lab", "options", "overall", "3"))
print(s1("time", "1200"))
deadline = time.time() + 90
text = log()
while "first run of 'grade'" not in text and time.time() < deadline:
    time.sleep(3)
    text = log()

print(text)
check("the hook is set once", text.count("hook on CapturePass.Execute at 0x") == 1)
check("the direct step is used", "using NativeHook" not in text)
check("all three passes ran", all(f"first run of '{n}'" in text for n in ("solid", "glass", "grade")))
check("failed tries are announced once", text.count("cannot hook into the game's renderer yet") == (1 if FAIL else 0))
if FAIL:
    check("the hook comes at the next try", f"hook set at try {FAIL + 1}, the effect is on" in text)
check("no error from the hook or a pass", not any(w in text for w in ("[ERROR]", "carrier: pass '", "the effect is off: ")))

state = s1("run", "lab", "state")
print(state)
check("the passes count runs", "NOT HOOKED" not in state and "FAILED" not in state and "ran 0x" not in state and "ran " in state)
# The same view with and without the effect, to be looked at.
time.sleep(10)
print("screenshot with the effect:", s1("shot").strip())
s1("run", "lab", "off")
time.sleep(3)
print("screenshot without it:", s1("shot").strip())
s1("run", "lab", "on")
print(f"{results.count(True)} of {len(results)} passed")
sys.exit(0 if all(results) else 1)
