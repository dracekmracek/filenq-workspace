#!/usr/bin/env bash
# Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.
#
# Source this file (do not execute it):   source scripts/dev/env.sh
# Puts the project-local tools from scripts/dev/bootstrap-tools.sh on PATH for this shell only,
# disables vendor telemetry for them, and keeps their caches inside <repo>/.tools.

_filenq_env_dir="$(cd "$(dirname "${BASH_SOURCE[0]:-$0}")" && pwd)"
FILENQ_REPO_ROOT="$(cd "$_filenq_env_dir/../.." && pwd)"
export FILENQ_REPO_ROOT
export FILENQ_TOOLS="$FILENQ_REPO_ROOT/.tools"

export DOTNET_ROOT="$FILENQ_TOOLS/dotnet"
export DOTNET_CLI_HOME="$FILENQ_TOOLS/dotnet-home"
export NUGET_PACKAGES="$FILENQ_TOOLS/nuget-packages"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
# The Microsoft.Testing.Platform test runner (MSTest) ships an Application Insights telemetry extension and reads both variables.
export TESTINGPLATFORM_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1
export DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1
export POWERSHELL_TELEMETRY_OPTOUT=1
export POWERSHELL_UPDATECHECK=Off

case ":$PATH:" in
  *":$FILENQ_TOOLS/dotnet:"*) ;;
  *) export PATH="$FILENQ_TOOLS/dotnet:$FILENQ_TOOLS/pwsh:$FILENQ_TOOLS/bin:$PATH" ;;
esac

unset _filenq_env_dir
# Stable English diagnostics regardless of the developer machine locale.
export DOTNET_CLI_UI_LANGUAGE=en
export VSLANG=1033
