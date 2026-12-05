#!/bin/sh
# Called by the PC agent (-AutoLaunch). Opens the display the same way NextUI opens a pak:
# it writes /tmp/next and makes the menu process end, so NextUI's own launcher loop runs the pak.
# Only when the menu is idle: never while a game or another tool is running.
#
# IMPORTANT: nextui.elf treats SIGTERM/SIGINT as "power off" (it creates /tmp/poweroff, removes
# /tmp/nextui_exec and sets brightness to 0), so the device would shut down when the pak exits.
# SIGKILL skips that handler. Afterwards we still verify that no power-off was scheduled.
PAK="$(cd "$(dirname "$0")" && pwd)"

if pidof pcmon.elf > /dev/null; then echo running; exit 0; fi
if ! pidof nextui.elf > /dev/null || [ -f /tmp/next ]; then echo busy; exit 0; fi
if pidof minarch.elf > /dev/null; then echo busy; exit 0; fi
if [ -f /tmp/poweroff ] || [ -f /tmp/reboot ] || [ ! -f /tmp/nextui_exec ]; then echo busy; exit 0; fi

echo "'$PAK/launch.sh'" > /tmp/next
killall -9 nextui.elf
sleep 1
if [ -f /tmp/poweroff ] || [ ! -f /tmp/nextui_exec ]; then
	# should never happen with SIGKILL; undo it so exiting the pak cannot power the device off
	rm -f /tmp/poweroff
	touch /tmp/nextui_exec
	echo launched-repaired
	exit 0
fi
echo launched
