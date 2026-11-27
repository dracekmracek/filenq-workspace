#!/usr/bin/env bash
# Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.
#
# Local developer tool bootstrap for macOS (arm64) and Linux (x64).
#
# Installs PINNED, CHECKSUM-VERIFIED tools into <repo>/.tools (git-excluded).
# Needs no sudo and writes nothing outside the repository directory.
#
#   .tools/dotnet/dotnet     .NET SDK  - build/test the cross-platform FilenQ projects
#   .tools/pwsh/pwsh         PowerShell 7 - parse-check and run the CI helper scripts
#   .tools/bin/actionlint    GitHub Actions workflow linter
#   .tools/bin/shellcheck    shell linter; actionlint runs it on `run:` scripts when it is on PATH, and silently skips it when it is not
#   .tools/ftp-venv          Python packages of the FTP test server (target "ftp" only: it needs python3 on the path and builds pyftpdlib from its source archive)
#   .tools/ssh-venv          Python packages of the SSH test server that checks passwords and asks questions (target "ssh" only: it needs python3 on the path)
#
# The WinUI app itself (Files.App), the MSIX packaging and the C++ projects can NOT be
# built on macOS/Linux; they build only on Windows (see docs/WINDOWS_BUILD_AND_TEST.md).
#
# Usage:  scripts/dev/bootstrap-tools.sh [all|dotnet|pwsh|actionlint|shellcheck|ftp|ssh]
# Then:   source scripts/dev/env.sh

set -euo pipefail

ACTIONLINT_VERSION="1.7.12"
SHELLCHECK_VERSION="0.11.0"
PWSH_VERSION="7.7.0"
DOTNET_SDK_VERSION="10.0.404"

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
TOOLS="$REPO_ROOT/.tools"
DOWNLOADS="$TOOLS/.downloads"

case "$(uname -s)-$(uname -m)" in
  Darwin-arm64)
    ACTIONLINT_PLAT="darwin_arm64"; PWSH_PLAT="osx-arm64"; DOTNET_PLAT="osx-arm64"; SHELLCHECK_PLAT="darwin.aarch64"
    ACTIONLINT_SHA256="aba9ced2dee8d27fecca3dc7feb1a7f9a52caefa1eb46f3271ea66b6e0e6953f"
    SHELLCHECK_SHA256="56affdd8de5527894dca6dc3d7e0a99a873b0f004d7aabc30ae407d3f48b0a79"
    PWSH_SHA256="76449f078f30193fce9cdf6610b77fda14f4224cafcbdf230245ec0dab9ef10d"
    DOTNET_SHA512="1c9a13f625d0c08f08ef5a53597bababe3d2473527e98db2199210940c69dd5fc599a39a4d7c30ebf297ca2334a81b2f64b9bf05ff99585de9af4a5d85215e96"
    ;;
  Linux-x86_64)
    ACTIONLINT_PLAT="linux_amd64"; PWSH_PLAT="linux-x64"; DOTNET_PLAT="linux-x64"; SHELLCHECK_PLAT="linux.x86_64"
    ACTIONLINT_SHA256="8aca8db96f1b94770f1b0d72b6dddcb1ebb8123cb3712530b08cc387b349a3d8"
    SHELLCHECK_SHA256="8c3be12b05d5c177a04c29e3c78ce89ac86f1595681cab149b65b97c4e227198"
    PWSH_SHA256="c89d9c682d2c403dfe726f3df948e359675235a5bd6fab535776de69729ca0cb"
    DOTNET_SHA512="577d0eb17fec33d029104c5c63a1ab0accc3e28776274abef2218dbac5af18d2109b5406d26b31d76f5c245215e3ba0926a94c20246c672c41847c9e1eb1dc50"
    ;;
  *)
    echo "Unsupported platform '$(uname -s)-$(uname -m)'. Supported: macOS arm64, Linux x64." >&2
    exit 1
    ;;
esac

sha256_of() { if command -v sha256sum >/dev/null 2>&1; then sha256sum "$1" | cut -d' ' -f1; else shasum -a 256 "$1" | cut -d' ' -f1; fi; }
sha512_of() { if command -v sha512sum >/dev/null 2>&1; then sha512sum "$1" | cut -d' ' -f1; else shasum -a 512 "$1" | cut -d' ' -f1; fi; }

download_verified() { # url dest algo expected
  local url="$1" dest="$2" algo="$3" expected="$4" actual
  mkdir -p "$DOWNLOADS"
  if [ ! -f "$dest" ]; then
    echo "  downloading $url"
    curl --fail --location --silent --show-error --retry 3 --output "$dest.part" "$url"
    mv "$dest.part" "$dest"
  fi
  if [ "$algo" = "sha512" ]; then actual="$(sha512_of "$dest")"; else actual="$(sha256_of "$dest")"; fi
  if [ "$actual" != "$expected" ]; then
    echo "CHECKSUM MISMATCH for $dest" >&2
    echo "  expected $algo: $expected" >&2
    echo "  actual   $algo: $actual" >&2
    rm -f "$dest"
    exit 1
  fi
  echo "  $algo verified"
}

is_installed() { [ -f "$1/.installed-version" ] && [ "$(cat "$1/.installed-version")" = "$2" ]; }

install_actionlint() {
  local dir="$TOOLS/bin" archive="$DOWNLOADS/actionlint_${ACTIONLINT_VERSION}_${ACTIONLINT_PLAT}.tar.gz"
  if is_installed "$dir" "actionlint-$ACTIONLINT_VERSION" && [ -x "$dir/actionlint" ]; then echo "actionlint $ACTIONLINT_VERSION already installed"; return; fi
  echo "Installing actionlint $ACTIONLINT_VERSION"
  download_verified "https://github.com/rhysd/actionlint/releases/download/v${ACTIONLINT_VERSION}/actionlint_${ACTIONLINT_VERSION}_${ACTIONLINT_PLAT}.tar.gz" "$archive" sha256 "$ACTIONLINT_SHA256"
  mkdir -p "$dir"
  tar -xzf "$archive" -C "$dir" actionlint
  chmod +x "$dir/actionlint"
  echo "actionlint-$ACTIONLINT_VERSION" > "$dir/.installed-version"
}

install_shellcheck() {
  local dir="$TOOLS/bin" archive="$DOWNLOADS/shellcheck-v${SHELLCHECK_VERSION}.${SHELLCHECK_PLAT}.tar.xz"
  # actionlint shares this directory and its marker file, so shellcheck keeps a marker of its own.
  if [ -x "$dir/shellcheck" ] && [ "$(cat "$dir/.installed-shellcheck-version" 2>/dev/null || true)" = "shellcheck-$SHELLCHECK_VERSION" ]; then echo "shellcheck $SHELLCHECK_VERSION already installed"; return; fi
  echo "Installing shellcheck $SHELLCHECK_VERSION"
  # The digest comes from the GitHub release API (asset "digest" field), not from the downloaded file.
  download_verified "https://github.com/koalaman/shellcheck/releases/download/v${SHELLCHECK_VERSION}/shellcheck-v${SHELLCHECK_VERSION}.${SHELLCHECK_PLAT}.tar.xz" "$archive" sha256 "$SHELLCHECK_SHA256"
  mkdir -p "$dir"
  tar -xJf "$archive" -C "$dir" --strip-components=1 "shellcheck-v${SHELLCHECK_VERSION}/shellcheck"
  chmod +x "$dir/shellcheck"
  echo "shellcheck-$SHELLCHECK_VERSION" > "$dir/.installed-shellcheck-version"
}

install_pwsh() {
  local dir="$TOOLS/pwsh" archive="$DOWNLOADS/powershell-${PWSH_VERSION}-${PWSH_PLAT}.tar.gz"
  if is_installed "$dir" "pwsh-$PWSH_VERSION" && [ -x "$dir/pwsh" ]; then echo "PowerShell $PWSH_VERSION already installed"; return; fi
  echo "Installing PowerShell $PWSH_VERSION"
  download_verified "https://github.com/PowerShell/PowerShell/releases/download/v${PWSH_VERSION}/powershell-${PWSH_VERSION}-${PWSH_PLAT}.tar.gz" "$archive" sha256 "$PWSH_SHA256"
  rm -rf "$dir"; mkdir -p "$dir"
  tar -xzf "$archive" -C "$dir"
  chmod +x "$dir/pwsh"
  echo "pwsh-$PWSH_VERSION" > "$dir/.installed-version"
}

install_dotnet() {
  local dir="$TOOLS/dotnet" archive="$DOWNLOADS/dotnet-sdk-${DOTNET_SDK_VERSION}-${DOTNET_PLAT}.tar.gz"
  if is_installed "$dir" "dotnet-$DOTNET_SDK_VERSION" && [ -x "$dir/dotnet" ]; then echo ".NET SDK $DOTNET_SDK_VERSION already installed"; return; fi
  echo "Installing .NET SDK $DOTNET_SDK_VERSION"
  download_verified "https://builds.dotnet.microsoft.com/dotnet/Sdk/${DOTNET_SDK_VERSION}/dotnet-sdk-${DOTNET_SDK_VERSION}-${DOTNET_PLAT}.tar.gz" "$archive" sha512 "$DOTNET_SHA512"
  rm -rf "$dir"; mkdir -p "$dir"
  tar -xzf "$archive" -C "$dir"
  echo "dotnet-$DOTNET_SDK_VERSION" > "$dir/.installed-version"
}

# The packages and their hashes are in the requirements file that the Linux job of the CI workflow installs too, so that the tests run against the same server everywhere.
install_ftp_oracle() {
  local dir="$TOOLS/ftp-venv" requirements="$REPO_ROOT/filenq/tests/FilenQ.TestSupport/Oracles/ftp-oracle-requirements.txt" stamp
  stamp="$(sha256_of "$requirements")"
  if [ -x "$dir/bin/python" ] && [ "$(cat "$dir/.installed-requirements" 2>/dev/null || true)" = "$stamp" ]; then echo "FTP test server packages already installed"; return; fi
  command -v python3 >/dev/null 2>&1 || { echo "python3 is needed for the FTP test server and was not found on the path." >&2; exit 1; }
  echo "Installing the FTP test server packages (pinned, hash-checked)"
  rm -rf "$dir"
  python3 -m venv "$dir"
  "$dir/bin/pip" install --disable-pip-version-check --require-hashes --no-deps -r "$requirements"
  "$dir/bin/python" -c "import pyftpdlib, OpenSSL"
  echo "$stamp" > "$dir/.installed-requirements"
}

# The SSH test server (paramiko) that checks passwords and asks questions; its packages and their hashes are in the requirements file that the Linux job of the CI workflow installs too.
install_ssh_oracle() {
  local dir="$TOOLS/ssh-venv" requirements="$REPO_ROOT/filenq/tests/FilenQ.TestSupport/Oracles/ssh-oracle-requirements.txt" stamp
  stamp="$(sha256_of "$requirements")"
  if [ -x "$dir/bin/python" ] && [ "$(cat "$dir/.installed-requirements" 2>/dev/null || true)" = "$stamp" ]; then echo "SSH test server packages already installed"; return; fi
  command -v python3 >/dev/null 2>&1 || { echo "python3 is needed for the SSH test server and was not found on the path." >&2; exit 1; }
  echo "Installing the SSH test server packages (pinned, hash-checked)"
  rm -rf "$dir"
  python3 -m venv "$dir"
  "$dir/bin/pip" install --disable-pip-version-check --require-hashes --no-deps -r "$requirements"
  "$dir/bin/python" -c "import paramiko"
  echo "$stamp" > "$dir/.installed-requirements"
}

target="${1:-all}"
mkdir -p "$TOOLS"
case "$target" in
  all)        install_actionlint; install_shellcheck; install_pwsh; install_dotnet ;;
  actionlint) install_actionlint ;;
  shellcheck) install_shellcheck ;;
  pwsh)       install_pwsh ;;
  dotnet)     install_dotnet ;;
  ftp)        install_ftp_oracle ;;
  ssh)        install_ssh_oracle ;;
  *) echo "Usage: $0 [all|dotnet|pwsh|actionlint|shellcheck|ftp|ssh]" >&2; exit 2 ;;
esac

echo
echo "Done. Activate with:  source scripts/dev/env.sh"
