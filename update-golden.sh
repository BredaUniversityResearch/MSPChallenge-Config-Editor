#!/usr/bin/env bash
# Rebuilds tests/golden.zip: the six pinned configs of MSPChallenge-Server plus the output that the config tools make
# from them (normalized, split, final). Run it from Git Bash, WSL or Linux. Needs: git, php 8.4, composer, and zip or
# python or tar.
#
#   ./update-golden.sh                       config tools in ../MSPChallenge-Config-Tools (asks when it is not there)
#   ./update-golden.sh /path/to/config-tools the same, with the folder as argument
#   ./update-golden.sh --tools-dir /path     the same
#   ./update-golden.sh --keep-temp           keep the work folder (to look at the output)
set -euo pipefail

SERVER_URL="https://github.com/BredaUniversityResearch/MSPChallenge-Server.git"
SERVER_COMMIT="d6e5d75195ac4bf25d10ef7cb4342659fa2d22a8"
CONFIGS=(Baltic_Sea_basic Eastern_Med_Sea_basic North_Sea_OR_ELSE_basic North_Sea_basic
         Northern_Mozambique_Channel_basic Western_Baltic_Sea_basic)
# SHA-256 of <name>_1.json at SERVER_COMMIT (the pinned originals)
SUMS="45e6bc1ea2062d86781c4da4b1b583c5bb4957d12eb5a5a2981df1b36737f10a  golden/src/Baltic_Sea_basic/Baltic_Sea_basic_1.json
05f6f2ee025ba7c8b42dd650d5f36a0edc49aafac08e46d6329b7327242882d8  golden/src/Eastern_Med_Sea_basic/Eastern_Med_Sea_basic_1.json
aa754b66d90b59452a4a74d2100fb7c74a83cb6d10e7edb5f15d4d2788ebebfd  golden/src/North_Sea_OR_ELSE_basic/North_Sea_OR_ELSE_basic_1.json
f7b454fb577e8cb1af034fb525cca2d05948f2f0b0f164b01602569c63c7ef61  golden/src/North_Sea_basic/North_Sea_basic_1.json
bda53713739c615ef5db07d833d8c90a72ba51c3f8480ba805c59302a8f088d2  golden/src/Northern_Mozambique_Channel_basic/Northern_Mozambique_Channel_basic_1.json
e1d71fadd9e54d189aa360618c726db4db1de2b53837d51840ec09ee436345f4  golden/src/Western_Baltic_Sea_basic/Western_Baltic_Sea_basic_1.json"

# git without the variables that an IDE or a hook can set (GIT_DIR would make git use another repository)
g() { env -u GIT_DIR -u GIT_WORK_TREE -u GIT_INDEX_FILE -u GIT_COMMON_DIR git -c safe.directory='*' "$@"; }
die() { echo "ERROR: $*" >&2; exit 1; }
step() { echo; echo "== $*"; }

REPO="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
TOOLS="$REPO/../MSPChallenge-Config-Tools"
KEEP=0
while [ $# -gt 0 ]; do
  case "$1" in
    --tools-dir) [ $# -ge 2 ] || die "--tools-dir needs a folder"; TOOLS="$2"; shift 2 ;;
    --keep-temp) KEEP=1; shift ;;
    -h|--help) sed -n '2,10p' "$0"; exit 0 ;;
    -*) die "unknown option $1" ;;
    *) TOOLS="$1"; shift ;;
  esac
done

if [ ! -f "$TOOLS/bin/config-tools" ]; then
  echo "The config tools were not found in: $TOOLS"
  if [ -t 0 ]; then
    read -r -p "Path of the MSPChallenge-Config-Tools folder: " TOOLS
    TOOLS="${TOOLS//\\//}"
  fi
  [ -f "$TOOLS/bin/config-tools" ] || die "no bin/config-tools in '$TOOLS'. Pass the folder: ./update-golden.sh /path/to/MSPChallenge-Config-Tools"
fi
TOOLS="$(cd "$TOOLS" && pwd)"
# Git Bash path (/d/x) for bash, Windows path (D:/x) for the programs that are not part of Git Bash (php)
if command -v cygpath >/dev/null; then WTOOLS="$(cygpath -m "$TOOLS")"; else WTOOLS="$TOOLS"; fi

for c in git php; do command -v "$c" >/dev/null || die "$c is not installed"; done
php -r 'exit(PHP_VERSION_ID >= 80400 ? 0 : 1);' || die "PHP 8.4 or newer is needed (found $(php -r 'echo PHP_VERSION;'))"
if command -v sha256sum >/dev/null; then SHA=(sha256sum -c -); elif command -v shasum >/dev/null; then SHA=(shasum -a 256 -c -);
else die "sha256sum or shasum is needed"; fi

rm -f "$REPO/.golden-git-error.txt"
TOOLS_VERSION="$(g -C "$WTOOLS" describe --tags --always 2>"$REPO/.golden-git-error.txt" || echo unknown)"
if [ "$TOOLS_VERSION" = unknown ]; then
  echo "WARNING: git cannot read the version of the config tools folder. Its message:"; sed 's/^/  /' "$REPO/.golden-git-error.txt"
elif ! g -C "$WTOOLS" diff --quiet 2>/dev/null; then
  echo "WARNING: the config tools folder differs from its commit ($TOOLS_VERSION + changes; line endings count too)"
fi
echo "Config tools: $TOOLS ($TOOLS_VERSION)  [php path: $WTOOLS]"

if [ ! -f "$TOOLS/vendor/autoload.php" ]; then
  step "composer install (the config tools have no vendor folder yet)"
  command -v composer >/dev/null || die "composer is not installed"
  (cd "$TOOLS" && composer install --no-dev --no-interaction)
fi

# a folder inside the repo, not /tmp: on Windows (Git Bash, an admin IDE) /tmp can be cleaned or not writable
WORK="$REPO/.golden-work"
chmod -R u+w "$WORK" 2>/dev/null || true # the read-only git files
rm -rf "$WORK"
[ ! -e "$WORK" ] || die "cannot remove $WORK: delete that folder by hand and run again"
mkdir -p "$WORK"
cleanup() { rm -f "$REPO/.golden-git-error.txt"; if [ "$KEEP" = 1 ]; then echo "Work folder kept: $WORK"; else chmod -R u+w "$WORK" 2>/dev/null || true; rm -rf "$WORK"; fi; }
trap cleanup EXIT

step "Originals: MSPChallenge-Server at ${SERVER_COMMIT:0:8} (only the six files are downloaded)"
SRV="$WORK/server"
mkdir -p "$SRV"
g -C "$SRV" init -q
# no checkout: a depth-1 fetch without file contents, then "git show" for the six files (bytes as stored, no CRLF changes)
g -C "$SRV" fetch -q --depth 1 --filter=blob:none "$SERVER_URL" "$SERVER_COMMIT"
TREE="$(g -C "$SRV" ls-tree -r --name-only FETCH_HEAD ServerManager/configfiles)"

mkdir -p "$WORK/golden/src"
for n in "${CONFIGS[@]}"; do
  f="$(printf '%s\n' "$TREE" | grep -E "/${n}_1\.json$" | head -n 1 || true)"
  [ -n "$f" ] || die "${n}_1.json was not found in ServerManager/configfiles at $SERVER_COMMIT"
  mkdir -p "$WORK/golden/src/$n"
  g -C "$SRV" show "FETCH_HEAD:$f" > "$WORK/golden/src/$n/${n}_1.json"
done
(cd "$WORK" && echo "$SUMS" | "${SHA[@]}" >/dev/null) || die "the originals do not match the pinned SHA-256 values"
echo "six originals, checksums match"

step "Config tools pipeline"
T=(php "$WTOOLS/bin/config-tools")
cd "$WORK"
"${T[@]}" app:config:validate  --dir golden/src
"${T[@]}" app:config:normalize --dir golden/src --output-dir golden/normalized
"${T[@]}" app:config:split     --dir golden/normalized --original-dir golden/src --output-dir golden/split --force
"${T[@]}" app:config:merge-all --dir golden/split --output-dir golden/final
"${T[@]}" app:config:verify    --dir golden/split --original-dir golden/src
printf '%s\n' "$TOOLS_VERSION" > golden/VERSION.txt

step "Zip"
OUT="$REPO/tests/golden.zip"
rm -f "$WORK/golden.zip"
# the first tool that works: zip, python (tested: the Windows Store "python" stub fails), Windows' own tar.exe, PowerShell.
# Not GNU tar: it cannot write zip files.
PY=""
for c in python3 python; do
  if command -v "$c" >/dev/null && "$c" -c 'import zipfile' >/dev/null 2>&1; then PY="$c"; break; fi
done
WTAR=""
for c in /c/Windows/System32/tar.exe "$SYSTEMROOT/System32/tar.exe"; do [ -x "$c" ] && { WTAR="$c"; break; }; done
if command -v zip >/dev/null; then zip -q -r -X "$WORK/golden.zip" golden
elif [ -n "$PY" ]; then
  "$PY" - <<'PYEND'
import os, zipfile
with zipfile.ZipFile("golden.zip", "w", zipfile.ZIP_DEFLATED) as z:
    for root, _, files in os.walk("golden"):
        for f in sorted(files):
            p = os.path.join(root, f).replace(os.sep, "/")
            z.write(p, p)
PYEND
elif [ -n "$WTAR" ]; then "$WTAR" -a -cf golden.zip golden
elif command -v powershell.exe >/dev/null; then
  powershell.exe -NoProfile -Command "Add-Type -AssemblyName System.IO.Compression.FileSystem; [IO.Compression.ZipFile]::CreateFromDirectory((Resolve-Path golden).Path, (Join-Path (Get-Location) 'golden.zip'), 'Optimal', \$true)"
else die "no way to make a zip file: install zip or python, or use Windows 10 or newer (tar.exe, PowerShell)"; fi
[ "$(head -c 2 "$WORK/golden.zip")" = "PK" ] || die "the result is not a zip file (tool problem); nothing was written to tests/"
mkdir -p "$REPO/tests"
cp "$WORK/golden.zip" "$OUT"
rm -rf "$REPO/tests/golden"   # the test runner extracts the new zip on its next run
echo "Written: $OUT ($(du -h "$OUT" | cut -f1)), tools $TOOLS_VERSION"
echo "Check:   cd tests/MspConfig.Core.Tests && dotnet run -- golden"
