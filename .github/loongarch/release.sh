#!/usr/bin/env bash
#
# Create the LoongArch release for an already-built version.
#
#   GITHUB_TOKEN=... ./release.sh --version 2.338.2 [--draft true|false]
#
# Expected environment:
#   GITHUB_REPOSITORY   owner/repo (set by Actions)
#   GITHUB_TOKEN        token with contents:write
#   CACHE_DIR           same value as build.sh used (default ~/.cache/actions-runner-loongarch)
#   SRC_REPO            path to a clone that contains the upstream tag v<version>
#                       (defaults to this checkout)
#
# Behaviour:
#   * refuses to overwrite an existing tag or release,
#   * builds a snapshot commit = upstream tag + LoongArch patches, tags it
#     v<version>-loongarch64 and pushes the tag (no branch),
#   * creates a draft release and uploads every
#     actions-runner-linux-loongarch64-<version>-abi*.tar.gz from <cache>/out,
#     together with its .sha256 and .provenance.txt,
#   * a single tag/release carries both ABI assets because both ABIs are built
#     from the same patched tree. If an ABI ever needs its own code changes,
#     pass --tag-suffix -abi1.0 and release that ABI separately.

set -euo pipefail

SCRIPT_DIR=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
REPO_ROOT=$(cd "$SCRIPT_DIR/../.." && pwd)

VERSION=""
DRAFT="true"
TAG_SUFFIX=""

while [[ $# -gt 0 ]]; do
    case "$1" in
        --version)    VERSION="${2:?}"; shift 2 ;;
        --draft)      DRAFT="${2:?}"; shift 2 ;;
        --tag-suffix) TAG_SUFFIX="${2:?}"; shift 2 ;;
        -h|--help)    sed -n '2,27p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'; exit 0 ;;
        *)            echo "ERROR: unknown argument $1" >&2; exit 1 ;;
    esac
done

[[ -n "$VERSION" ]] || { echo "ERROR: --version is required" >&2; exit 1; }
[[ -n "${GITHUB_TOKEN:-}" ]] || { echo "ERROR: GITHUB_TOKEN is required" >&2; exit 1; }

REPO="${GITHUB_REPOSITORY:-chenguohui/runner}"
CACHE_DIR="${CACHE_DIR:-$HOME/.cache/actions-runner-loongarch}"
SRC_REPO="${SRC_REPO:-$REPO_ROOT}"
TAG="v${VERSION}-loongarch64${TAG_SUFFIX}"
OUT_DIR="$CACHE_DIR/out"
API="https://api.github.com/repos/$REPO"
UPLOAD="https://uploads.github.com/repos/$REPO"

log() { echo "==> $*"; }
die() { echo "ERROR: $*" >&2; exit 1; }

api() {
    curl -fsSL -H "Authorization: Bearer $GITHUB_TOKEN" \
        -H "Accept: application/vnd.github+json" "$@"
}

shopt -s nullglob
assets=("$OUT_DIR"/actions-runner-linux-loongarch64-"$VERSION"-abi*.tar.gz)
[[ ${#assets[@]} -gt 0 ]] || die "no packages in $OUT_DIR for version $VERSION"
if [[ -z "$TAG_SUFFIX" && ${#assets[@]} -ne 2 ]]; then
    die "expected both ABI assets under one tag, found ${#assets[@]}"
fi
for a in "${assets[@]}"; do
    [[ -f "$a.sha256" ]] || die "missing sha256 for $a"
done

# --------------------------------------------------------------- tag / commit
if api "$API/git/ref/tags/$TAG" >/dev/null 2>&1; then
    die "tag $TAG already exists (delete it first if you really want to rebuild)"
fi

git config --global --add safe.directory "$SRC_REPO" 2>/dev/null || true
if ! git -C "$SRC_REPO" rev-parse -q --verify "refs/tags/v$VERSION" >/dev/null; then
    git -C "$SRC_REPO" fetch --tags https://github.com/actions/runner.git \
        "refs/tags/v$VERSION:refs/tags/v$VERSION"
fi

log "building snapshot commit for $TAG"
git -C "$SRC_REPO" checkout -q -B loongarch-release "v$VERSION"
for p in "$SCRIPT_DIR/patches/"*.patch; do
    (cd "$SRC_REPO" && git apply "$p") || die "patch failed: $(basename "$p")"
done
git -C "$SRC_REPO" -c user.name="loongarch-bot" \
    -c user.email="loongarch-bot@users.noreply.github.com" \
    commit -q -am "Release linux-loongarch64 runner (${TAG})"
git -C "$SRC_REPO" tag -a "$TAG" -m "LoongArch64 build of actions-runner $VERSION"

log "pushing $TAG"
git -C "$SRC_REPO" push -q "https://x-access-token:${GITHUB_TOKEN}@github.com/${REPO}.git" \
    "refs/tags/$TAG"

# ------------------------------------------------------------------- release
body_file=$(mktemp)
{
    echo "LoongArch64 builds of \`actions/runner\` v$VERSION."
    echo
    echo "| ABI | package |"
    echo "| --- | --- |"
    for a in "${assets[@]}"; do
        abi=$(basename "$a" | sed -E 's/.*-(abi[0-9.]+)\.tar\.gz/\1/')
        echo "| $abi | \`$(basename "$a")\` |"
    done
    echo
    for a in "${assets[@]}"; do
        echo "### $(basename "$a")"
        echo '```'
        cat "$a.sha256"
        [[ -f "$a.provenance.txt" ]] && cat "$a.provenance.txt"
        echo '```'
        echo
    done
    echo "Built from the upstream tag \`v$VERSION\` plus the patch series in"
    echo "\`.github/loongarch/patches\`; see \`.github/loongarch/README.md\`."
} > "$body_file"

log "creating release $TAG (draft=$DRAFT)"
release_json=$(api -X POST "$API/releases" \
    -H "Content-Type: application/json" \
    -d "$(jq -Rn --arg tag "$TAG" --arg name "$TAG" --arg body "$(cat "$body_file")" \
        --argjson draft "$DRAFT" \
        '{tag_name:$tag, name:$name, body:$body, draft:$draft, prerelease:false}')")

release_id=$(printf '%s' "$release_json" | sed -n 's/.*"id": *\([0-9]*\).*/\1/p' | head -1)
[[ -n "$release_id" ]] || die "could not parse release id from response"

for a in "${assets[@]}"; do
    for f in "$a" "$a.sha256" "$a.provenance.txt"; do
        [[ -f "$f" ]] || continue
        name=$(basename "$f")
        log "uploading $name"
        curl -fsSL -X POST \
            -H "Authorization: Bearer $GITHUB_TOKEN" \
            -H "Content-Type: application/octet-stream" \
            --data-binary "@$f" \
            "$UPLOAD/releases/$release_id/assets?name=$name" >/dev/null
    done
done

log "done: https://github.com/$REPO/releases/tag/$TAG"
