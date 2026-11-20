#!/usr/bin/env python3
"""Run the isolated SDK pinned to the installed Xcode version."""

import os
from pathlib import Path
import shutil
import subprocess
import sys

LAB = Path(__file__).resolve().parent
configured = os.environ.get('STARDUO_DOTNET_ROOT') or os.environ.get('DOTNET_ROOT')
executable = Path(configured) / 'dotnet' if configured else shutil.which('dotnet')
if not executable:
    raise SystemExit('Install the pinned .NET SDK or set STARDUO_DOTNET_ROOT.')
SDK = Path(executable).resolve().parent
environment = os.environ.copy()
environment.update({
    'DOTNET_ROOT': str(SDK),
    'DOTNET_GENERATE_ASPNET_CERTIFICATE': 'false',
    'DOTNET_CLI_TELEMETRY_OPTOUT': '1',
    'DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE': 'true',
})
raise SystemExit(subprocess.run([str(SDK / 'dotnet'), *sys.argv[1:]], env=environment, cwd=LAB).returncode)
