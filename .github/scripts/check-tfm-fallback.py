#!/usr/bin/env python3
"""Fail if a NuGet package dropped our target framework and we silently fell back to its netstandard build.

For OS-specific APIs that netstandard build is often a stub that throws PlatformNotSupportedException at
runtime, which is how 2.339.0 shipped a broken ServiceController on Windows (#4929).

Usage: check-tfm-fallback.py <project.assets.json>...
"""
import json
import re
import sys

# Packages whose netstandard build was checked and is a full implementation, not a stub.
# Remove entries once the runner targets a framework these packages ship for.
ALLOWED = {
    "Microsoft.Bcl.Cryptography",
    "System.Formats.Asn1",
    "System.Security.Cryptography.Pkcs",
    "System.Security.Cryptography.ProtectedData",
    "System.Text.Encoding.CodePages",
    "System.Threading.Channels",
}


def net_version(tfm):
    m = re.fullmatch(r"net(\d+)\.(\d+)", tfm)
    return (int(m[1]), int(m[2])) if m else None


problems = {}
for path in sys.argv[1:]:
    with open(path) as f:
        assets = json.load(f)
    for target, packages in assets["targets"].items():
        ours = net_version(target.split("/")[0])
        if ours is None:
            continue
        for key, info in packages.items():
            if info.get("type") != "package" or key.split("/")[0] in ALLOWED:
                continue
            resolved = [p for p in list(info.get("runtime", {})) + list(info.get("runtimeTargets", {})) if p.endswith(".dll")]
            if not resolved or not all("/netstandard" in p for p in resolved):
                continue
            tfms = {t for f in assets["libraries"][key]["files"] for t in re.findall(r"(?:^|/)lib/(net\d+\.\d+)/", f)}
            versions = [net_version(t) for t in tfms]
            if any(v and v > ours for v in versions) and not any(v and v <= ours for v in versions):
                problems[key] = f"{key}: resolved {resolved[0]}, package ships {', '.join(sorted(tfms))}"

if problems:
    print("These packages no longer ship a build for our target framework, so we fell back to netstandard:")
    print("\n".join(f"  {problems[k]}" for k in sorted(problems)))
    print("Use a version that still targets it, or check the netstandard build works and add it to ALLOWED.")
    sys.exit(1)
print("OK: no netstandard fallbacks from dropped target frameworks")
