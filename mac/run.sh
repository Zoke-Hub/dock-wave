#!/bin/bash
# Quits a running copy, then opens the freshly built app.
cd "$(dirname "$0")"
pkill -x DockPulse 2>/dev/null; sleep 0.5
open "build/Dock Wave.app"
