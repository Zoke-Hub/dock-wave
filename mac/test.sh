#!/bin/bash
# Runs the tests in Tests/ (no Xcode needed).
set -euo pipefail
cd "$(dirname "$0")"
mkdir -p .build
swiftc Tests/main.swift Sources/DockPulse/{UpdateRules,Palette,Settings}.swift -o .build/dockwave-tests
.build/dockwave-tests
