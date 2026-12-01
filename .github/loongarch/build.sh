#!/usr/bin/env bash
#
# Build an actions-runner package for LoongArch64 from an upstream
# actions/runner tag plus the LoongArch patch series in ./patches.
#
# Usage:
#   ./build.sh --abi abi1.0 [options]
#
# Options:
#   --abi abi1.0|abi2.0   ABI to build (required). Selects ./<abi>.env.
#   --version 2.338.2     Upstream actions/runner version (default: newest local
#                         upstream tag, i.e. the newest vX.Y.Z tag without suffix).
#   --cache DIR           Persistent cache for the .NET SDK, node tarballs and
#                         the NuGet package cache. Default: ~/.cache/actions-runner-loongarch
#   --out DIR             Where to put the final tarball + sha256. Default: <cache>/out
#   --sdk-tgz FILE        Use a local .NET SDK tarball instead of downloading SDK_URL.
#   --keep                Keep the scratch source tree (debugging).
#   --no-smoke            Skip the post-build smoke test.
#
# The script can run directly on a LoongArch host or inside the ABI container
# (./run-in-container.sh wraps that). It needs: bash, git, curl, tar, sha256sum.

set -euo pipefail

SCRIPT_DIR=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
REPO_ROOT=$(cd "$SCRIPT_DIR/../.." && pwd)

ABI=""
VERSION=""
CACHE_DIR="${CACHE_DIR:-$HOME/.cache/actions-runner-loongarch}"
OUT_DIR=""
SDK_TGZ=""
KEEP=0
SKIP_SMOKE=0

die() { echo "ERROR: $*" >&2; exit 1; }
log() { echo; echo "==> $*"; }

usage() {
    sed -n '2,26p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --abi)      ABI="${2:?}"; shift 2 ;;
        --version)  VERSION="${2:?}"; shift 2 ;;
        --cache)    CACHE_DIR="${2:?}"; shift 2 ;;
        --out)      OUT_DIR="${2:?}"; shift 2 ;;
        --sdk-tgz)  SDK_TGZ="${2:?}"; shift 2 ;;
        --keep)     KEEP=1; shift ;;
        --no-smoke) SKIP_SMOKE=1; shift ;;
        -h|--help)  usage; exit 0 ;;
        *)          die "unknown argument: $1 (see --help)" ;;
    esac
done

[[ -n "$ABI" ]] || die "--abi is required (abi1.0 or abi2.0)"

ENV_FILE="$SCRIPT_DIR/$ABI.env"
[[ -f "$ENV_FILE" ]] || die "unknown ABI '$ABI': $ENV_FILE not found"

# Keep the shell quiet: a missing en_US.UTF-8 locale makes /bin/sh print a
# warning that MSBuild's `git rev-parse HEAD` capture merges into the commit
# hash, which then breaks BuildConstants.cs.
export LANG=C LC_ALL=C

# Containers built from the Loongnix images have nss-systemd in nsswitch.conf
# but no systemd; tar's getpwuid() lookup then trips a glibc assertion and
# aborts the packaging step. Numeric owners avoid the lookup entirely.
export TAR_OPTIONS="${TAR_OPTIONS:-} --numeric-owner"

# Export everything from the env file so externals.sh sees NODE*_VERSION.
set -a
# shellcheck disable=SC1090
. "$ENV_FILE"
set +a

: "${NODE_URL:?NODE_URL missing in $ENV_FILE}"
: "${NODE20_VERSION:?NODE20_VERSION missing in $ENV_FILE}"
: "${SDK_VERSION:?SDK_VERSION missing in $ENV_FILE}"

# git refuses to read a repo owned by another uid (container runs as root).
git config --global --add safe.directory "$REPO_ROOT" 2>/dev/null || true

if [[ -z "$VERSION" ]]; then
    VERSION=$(git -C "$REPO_ROOT" tag -l 'v*' \
        | grep -E '^v[0-9]+\.[0-9]+\.[0-9]+$' \
        | sed 's/^v//' | sort -V | tail -1)
fi
[[ -n "$VERSION" ]] || die "could not determine upstream version; pass --version"

if ! git -C "$REPO_ROOT" rev-parse -q --verify "refs/tags/v$VERSION" >/dev/null; then
    log "fetching upstream tag v$VERSION"
    git -C "$REPO_ROOT" fetch --tags https://github.com/actions/runner.git \
        "refs/tags/v$VERSION:refs/tags/v$VERSION"
fi

WORK_DIR="$CACHE_DIR/work/$ABI-$VERSION"
OUT_DIR="${OUT_DIR:-$CACHE_DIR/out}"
mkdir -p "$CACHE_DIR"/{dotnetsdk,downloads,nuget,assets,out}

log "actions-runner v$VERSION / $ABI ($ABI_DESC)"
log "cache: $CACHE_DIR"
log "work : $WORK_DIR"

# ---------------------------------------------------------------- source tree
rm -rf "$WORK_DIR"
mkdir -p "$WORK_DIR"
git -C "$REPO_ROOT" archive --format=tar "v$VERSION" | tar -x -C "$WORK_DIR"

src_version=$(cat "$WORK_DIR/src/runnerversion")
[[ "$src_version" == "$VERSION" ]] \
    || die "tag v$VERSION contains runnerversion '$src_version'"

# ------------------------------------------------------------------- patches
shopt -s nullglob
patches=("$SCRIPT_DIR/patches/"*.patch)
[[ ${#patches[@]} -gt 0 ]] || die "no patches found in $SCRIPT_DIR/patches"

for p in "${patches[@]}"; do
    if ! (cd "$WORK_DIR" && git apply --check "$p") 2>/dev/null; then
        die "patch does not apply: $(basename "$p")
Upstream changed the same lines. Refresh that patch against v$VERSION, then retry.
Hint: cd $WORK_DIR && git apply --reject $(basename "$p")"
    fi
    (cd "$WORK_DIR" && git apply "$p")
    log "applied $(basename "$p")"
done

# src/dir.proj calls `git rev-parse HEAD` and `git update-index`, so the build
# tree must be a git repository even though it came from `git archive`.
git -C "$WORK_DIR" init -q
git -C "$WORK_DIR" -c user.name="loongarch-build" \
    -c user.email="loongarch-build@localhost" add -A
git -C "$WORK_DIR" -c user.name="loongarch-build" \
    -c user.email="loongarch-build@localhost" \
    commit -q -m "actions-runner v$VERSION + LoongArch patches ($ABI)"
BUILD_COMMIT=$(git -C "$WORK_DIR" rev-parse HEAD)

# ----------------------------------------------------------------- .NET SDK
# src/dev.sh and src/global.json pin the SDK shipped by upstream (8.0.4xx).
# LoongArch only has 8.0.1xx builds, so rewrite both to SDK_VERSION.
sed -i -E "s/^DOTNETSDK_VERSION=.*/DOTNETSDK_VERSION=\"${SDK_VERSION}\"/" "$WORK_DIR/src/dev.sh"
sed -i -E "s/\"version\"[[:space:]]*:[[:space:]]*\"[^\"]+\"/\"version\": \"${SDK_VERSION}\"/" "$WORK_DIR/src/global.json"
grep -q "DOTNETSDK_VERSION=\"$SDK_VERSION\"" "$WORK_DIR/src/dev.sh" \
    || die "failed to rewrite DOTNETSDK_VERSION in dev.sh"
grep -q "\"version\": \"$SDK_VERSION\"" "$WORK_DIR/src/global.json" \
    || die "failed to rewrite global.json"

# The two ABIs ship different 8.0.134 binaries, so the cache is keyed by ABI.
SDK_DIR="$CACHE_DIR/dotnetsdk/$ABI/$SDK_VERSION"
if [[ ! -x "$SDK_DIR/dotnet" ]]; then
    mkdir -p "$SDK_DIR"
    if [[ -n "$SDK_TGZ" ]]; then
        SDK_SRC="$SDK_TGZ"
        [[ -f "$SDK_SRC" ]] || die "SDK tarball not found: $SDK_SRC"
    else
        SDK_SRC="$CACHE_DIR/assets/$(basename "$SDK_URL")"
        if [[ ! -f "$SDK_SRC" ]]; then
            log "downloading $SDK_URL"
            curl -fSL --retry 3 --retry-all-errors -o "$SDK_SRC.part" "$SDK_URL"
            mv "$SDK_SRC.part" "$SDK_SRC"
        fi
    fi
    if [[ -n "${SDK_SHA256:-}" ]]; then
        echo "$SDK_SHA256  $SDK_SRC" | sha256sum -c - \
            || die "SDK checksum mismatch: $SDK_SRC"
    fi
    log "extracting .NET SDK $SDK_VERSION"
    tar -xzf "$SDK_SRC" -C "$SDK_DIR"
    # dev.sh skips the download only when this marker exists; without it the
    # build calls dotnet-install.sh, which has no LoongArch build and fails.
    touch "$SDK_DIR/.$SDK_VERSION"
fi

# dev.sh resolves these relative to src/, so point them at the persistent cache.
mkdir -p "$CACHE_DIR/dotnetsdk/$ABI"
ln -sfn "$CACHE_DIR/dotnetsdk/$ABI" "$WORK_DIR/_dotnetsdk"
ln -sfn "$CACHE_DIR/downloads" "$WORK_DIR/_downloads"
export NUGET_PACKAGES="${NUGET_PACKAGES:-$CACHE_DIR/nuget}"
mkdir -p "$NUGET_PACKAGES"

log "dotnet: $("$SDK_DIR/dotnet" --version)"

# ------------------------------------------------------------------ node.js
# externals.sh would download these itself, but its curl has no timeout, so a
# stalled transfer hangs the build forever. Fetch into the same cache layout it
# expects, with resume and a stall detector.
fetch_cached() {
    local url="$1"
    local rel="${url#*://}"
    local dest="$CACHE_DIR/downloads/netcore2x/$rel"
    valid_tgz() { tar -tzf "$1" >/dev/null 2>&1; }
    if [[ -f "$dest" ]] && valid_tgz "$dest"; then
        log "cached $(basename "$dest")"
        return 0
    fi
    mkdir -p "$(dirname "$dest")"
    # --retry-all-errors only exists in curl >= 7.71 (Loongnix 8 ships 7.61).
    local opts=(-fSL --retry 2 --connect-timeout 20 --speed-limit 1024 --speed-time 60)
    if [[ "$(printf '%s\n' "7.71.0" "$(curl --version | awk 'NR==1{print $2}')" \
            | sort -V | head -n1)" == "7.71.0" ]]; then
        opts+=(--retry-all-errors)
    fi
    local attempt
    for attempt in 1 2 3 4 5; do
        if [[ -s "$dest" ]] && curl "${opts[@]}" -C - -o "$dest" "$url" \
                && valid_tgz "$dest"; then
            return 0
        fi
        rm -f "$dest"
        if curl "${opts[@]}" -o "$dest" "$url" && valid_tgz "$dest"; then
            return 0
        fi
        log "download attempt $attempt failed: $(basename "$dest")"
        sleep 5
    done
    die "failed to download $url"
}

fetch_cached "$NODE_URL/v${NODE20_VERSION}/node-v${NODE20_VERSION}-linux-loong64.tar.gz"
if [[ -n "$NODE24_VERSION" ]]; then
    fetch_cached "$NODE_URL/v${NODE24_VERSION}/node-v${NODE24_VERSION}-linux-loong64.tar.gz"
fi

# --------------------------------------------------------------------- build
export LOONGARCH_NODE_URL="$NODE_URL"
export NODE20_VERSION
export NODE24_VERSION="${NODE24_VERSION:-}"

(
    cd "$WORK_DIR/src"
    ./dev.sh layout Release linux-loongarch64
    ./dev.sh package Release linux-loongarch64
)

PKG_SRC="$WORK_DIR/_package/actions-runner-linux-loongarch64-$VERSION.tar.gz"
[[ -f "$PKG_SRC" ]] || die "package not produced: $PKG_SRC"

mkdir -p "$OUT_DIR"
PKG_NAME="actions-runner-linux-loongarch64-$VERSION-$ABI.tar.gz"
cp "$PKG_SRC" "$OUT_DIR/$PKG_NAME"
(
    cd "$OUT_DIR"
    sha256sum "$PKG_NAME" > "$PKG_NAME.sha256"
)

# --------------------------------------------------------------------- smoke
if [[ $SKIP_SMOKE -eq 0 ]]; then
    log "smoke test"
    smoke_dir=$(mktemp -d)
    tar -xzf "$OUT_DIR/$PKG_NAME" -C "$smoke_dir"
    "$smoke_dir/bin/Runner.Listener" --version || die "Runner.Listener --version failed"
    "$smoke_dir/externals/node20/bin/node" -v || die "node20 failed to run"
    if [[ -d "$smoke_dir/externals/node24" ]]; then
        "$smoke_dir/externals/node24/bin/node" -v || die "node24 failed to run"
    elif [[ -n "$NODE24_VERSION" ]]; then
        die "NODE24_VERSION is set but externals/node24 is missing"
    else
        echo "node24: not shipped (node20-only build)"
    fi
    rm -rf "$smoke_dir"
fi

# ---------------------------------------------------------------- provenance
PROV="$OUT_DIR/$PKG_NAME.provenance.txt"
{
    echo "runner_version: $VERSION"
    echo "abi: $ABI"
    echo "abi_desc: $ABI_DESC"
    echo "flavor: $FLAVOR"
    echo "container_image: $CONTAINER_IMAGE"
    echo "sdk_version: $SDK_VERSION"
    echo "sdk_sha256: ${SDK_SHA256:-unknown}"
    echo "node_url: $NODE_URL"
    echo "node20_version: $NODE20_VERSION"
    echo "node24_version: ${NODE24_VERSION:-<none>}"
    echo "upstream_tag: v$VERSION"
    echo "build_commit: $BUILD_COMMIT"
    echo "patch_sha256:"
    for p in "${patches[@]}"; do
        echo "  $(sha256sum "$p" | cut -d' ' -f1)  $(basename "$p")"
    done
    echo "built_at: $(date -u +%Y-%m-%dT%H:%M:%SZ)"
} > "$PROV"

if [[ $KEEP -eq 0 ]]; then
    rm -rf "$WORK_DIR"
fi

log "done"
echo "$OUT_DIR/$PKG_NAME"
echo "$OUT_DIR/$PKG_NAME.sha256"
echo "$PROV"
