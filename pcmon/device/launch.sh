#!/bin/sh
# Brick Studio pak for NextUI (tg5040 / TrimUI Brick Pro)
cd "$(dirname "$0")"

# This runs for hours: use the low-power governor. NextUI's launcher restores it on exit.
[ -f "$SYSTEM_PATH/bin/governor.sh" ] && sh "$SYSTEM_PATH/bin/governor.sh" powersave

LOG="${LOGS_PATH:-.}/pcmon.txt"
./pcmon.elf ./fonts.bin > "$LOG" 2>&1
