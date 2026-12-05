#!/bin/sh
set -eu

DATA="${ANGELIC_DATA:-/data}"
MEMORY="${ANGELIC_MEMORY:-256M}"
LOG=/tmp/serial.log

CODE=""
for name in OVMF_CODE_4M.fd OVMF_CODE.fd; do
    [ -f "/usr/share/OVMF/$name" ] && { CODE="/usr/share/OVMF/$name"; break; }
done
VARS_TEMPLATE=""
for name in OVMF_VARS_4M.fd OVMF_VARS.fd; do
    [ -f "/usr/share/OVMF/$name" ] && { VARS_TEMPLATE="/usr/share/OVMF/$name"; break; }
done
[ -n "$CODE" ] && [ -n "$VARS_TEMPLATE" ] || { echo "firmware not found"; exit 1; }

mkdir -p "$DATA"
[ -f "$DATA/OVMF_VARS.fd" ] || cp "$VARS_TEMPLATE" "$DATA/OVMF_VARS.fd"
[ -f "$DATA/data.img" ] || truncate -s 1M "$DATA/data.img"

rm -rf /tmp/esp /tmp/qemu
cp -r /opt/angelic/esp /tmp/esp
mkdir -p /tmp/qemu
export TMPDIR=/tmp/qemu

: > "$LOG"
tail -n +1 -F "$LOG" 2> /dev/null &

exec qemu-system-x86_64 \
    -nodefaults \
    -display none \
    -vga none \
    -monitor none \
    -machine pc,smm=off \
    -accel tcg,tb-size=64 \
    -cpu max,+pku \
    -m "$MEMORY" \
    -drive if=pflash,format=raw,unit=0,file="$CODE",readonly=on \
    -drive if=pflash,format=raw,unit=1,file="$DATA/OVMF_VARS.fd" \
    -drive file=fat:rw:/tmp/esp,format=raw,if=ide,index=0,media=disk \
    -drive file="$DATA/data.img",format=raw,if=ide,index=1,media=disk \
    -device e1000,netdev=n0,romfile= \
    -netdev user,id=n0,hostfwd=tcp::5222-:5222 \
    -serial file:"$LOG"
