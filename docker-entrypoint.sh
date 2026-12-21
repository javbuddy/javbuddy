#!/usr/bin/busybox sh
# Applies UMASK (default 022, the usual behaviour) so the files and folders Javbuddy creates in the
# library get the modes the user asked for (UMASK=002 makes them group-writable), then replaces this
# shell with dotnet so dotnet is PID 1 and receives SIGTERM directly.
umask "${UMASK:-022}" || exit 1
exec dotnet Javbuddy.dll "$@"
