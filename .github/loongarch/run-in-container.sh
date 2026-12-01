#!/usr/bin/env bash
#
# Run build.sh inside the ABI's container image.
#
#   ./run-in-container.sh --abi abi1.0 [build.sh options...]
#
# Required on the host: docker (the user must be able to talk to the daemon).
# The repo is mounted at /repo and the build cache at /cache. Proxy variables
# (http_proxy / https_proxy / no_proxy) are forwarded when they are set, because
# the images themselves have no network configuration.
#
# CI uses the same build.sh, but the self-hosted runner already lives inside the
# ABI container, so CI calls build.sh directly instead of this wrapper.

set -euo pipefail

SCRIPT_DIR=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
REPO_ROOT=$(cd "$SCRIPT_DIR/../.." && pwd)
CACHE_DIR="${CACHE_DIR:-$HOME/.cache/actions-runner-loongarch}"

ABI=""
PASSTHRU=()
while [[ $# -gt 0 ]]; do
    case "$1" in
        --abi) ABI="${2:?}"; PASSTHRU+=("$1" "$2"); shift 2 ;;
        --cache) CACHE_DIR="${2:?}"; PASSTHRU+=("$1" "/cache"); shift 2 ;;
        *) PASSTHRU+=("$1"); shift ;;
    esac
done

[[ -n "$ABI" ]] || { echo "ERROR: --abi is required" >&2; exit 1; }
ENV_FILE="$SCRIPT_DIR/$ABI.env"
[[ -f "$ENV_FILE" ]] || { echo "ERROR: $ENV_FILE not found" >&2; exit 1; }

# shellcheck disable=SC1090
. "$ENV_FILE"

mkdir -p "$CACHE_DIR"/{dotnetsdk,downloads,nuget,assets,out}

proxy_args=()
for v in http_proxy https_proxy no_proxy HTTP_PROXY HTTPS_PROXY NO_PROXY; do
    if [[ -n "${!v:-}" ]]; then
        proxy_args+=(-e "$v")
    fi
done

# BUILDER_IMAGE can point at an image with the build dependencies already
# installed (see README); it lets a build skip the dnf step.
IMAGE="${BUILDER_IMAGE:-$CONTAINER_IMAGE}"
SKIP_DNF=0
[[ -n "${BUILDER_IMAGE:-}" ]] && SKIP_DNF=1

exec docker run --rm \
    -v "$REPO_ROOT:/repo" \
    -v "$CACHE_DIR:/cache" \
    -w /repo \
    -e SKIP_DNF="$SKIP_DNF" \
    "${proxy_args[@]}" \
    "$IMAGE" \
    bash -c '
        set -euo pipefail
        # libicu: the .NET SDK host aborts without it.
        # which: dev.sh uses it.
        # glibc-langpack-en: the Exec task sets LC_ALL=en_US.UTF-8 for its
        # children; without the locale, /bin/sh prints a warning that ends up
        # inside the captured `git rev-parse HEAD` output.
        if [ "${SKIP_DNF}" = "0" ]; then
            dnf install -y -q --setopt=skip_if_unavailable=1 \
                git tar patch findutils which libicu ca-certificates glibc-langpack-en \
                libatomic >/dev/null
        fi
        exec /repo/.github/loongarch/build.sh --cache /cache "$@"
    ' _build "${PASSTHRU[@]}"
