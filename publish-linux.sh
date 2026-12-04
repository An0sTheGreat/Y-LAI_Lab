#!/usr/bin/env bash
# The interim Linux console host (launcher/AgentOrchestrator.Host): one self-contained file, dist-linux/y-lai-lab-host.
set -euo pipefail
cd "$(dirname "$0")"
dotnet publish launcher/AgentOrchestrator.Host -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true -o dist-linux
