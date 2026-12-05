#!/usr/bin/env bash
# Prints what this machine can run (OS, RAM, GPU/VRAM) and which tools are installed.
# Paste the output back if you want help choosing a model size.
echo "== OS ==";  uname -sr
echo "== CPU ==";  (lscpu 2>/dev/null | grep -m1 'Model name') || sysctl -n machdep.cpu.brand_string 2>/dev/null || echo "unknown"
echo "== RAM =="
if [ -r /proc/meminfo ]; then awk '/MemTotal/ {printf "%.1f GB\n", $2/1024/1024}' /proc/meminfo
else sysctl -n hw.memsize 2>/dev/null | awk '{printf "%.1f GB (unified memory on Apple Silicon)\n", $1/1024/1024/1024}'; fi
echo "== GPU =="
if command -v nvidia-smi >/dev/null 2>&1; then nvidia-smi --query-gpu=name,memory.total --format=csv,noheader
else echo "no NVIDIA GPU found (Apple Silicon uses unified memory; AMD: check manually)"; fi
echo "== Tools =="
for t in dotnet docker ollama git python3; do
  if command -v "$t" >/dev/null 2>&1; then printf '%-8s %s\n' "$t" "$("$t" --version 2>&1 | head -1)"; else printf '%-8s MISSING\n' "$t"; fi
done
