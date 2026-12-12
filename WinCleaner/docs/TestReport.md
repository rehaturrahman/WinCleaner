# WinCleaner test report

**Status: NOT TESTED. No .exe has been built. Do not treat this as a finished release.**

The code was written on a Linux machine with no .NET SDK, no permission to install one, and no Windows virtual machines.

## Run and passed
| Check | Result |
|---|---|
| Icon .ico contains 16, 24, 32, 48, 64, 128, 256 px | Passed (ImageMagick identify) |
| Icon looked at as rendered images, including small sizes (not in Windows) | Readable |
| Text search of src and tests for network APIs and URLs | Passed: no matches (static check only, not network monitoring) |
| Brace and parenthesis balance of C# files (not a compile) | Passed |

## Run and failed
None recorded. This means little, because the code has not been compiled.

## Not run
- Compiling the app or tests
- Unit tests (written in tests/Program.cs: path safety, junctions, scanning, locked files, settings, undo, finder, Firefox history, app allow-list)
- Building or launching WinCleaner.exe
- Windows 10 and Windows 11 clean VM tests, offline
- Every feature and every undo, before and after reboot
- Restore point creation and the failure message
- Icon in Explorer, taskbar, title bar and dialogs at 100-200% scaling; UI layout at those levels
- Network monitoring for connections
- Startup time, memory use, UI responsiveness

## How to finish testing
1. Build: install the .NET 10 SDK and run `build.ps1`, or push the folder to a GitHub repository and use the included workflow (it runs on Windows Server, which does not replace the Windows 10/11 tests).
2. In fresh Windows 10 and 11 VMs, take a snapshot and disconnect the network adapter.
3. For each switch: note the registry value and service start type, turn off, reboot, check, undo, reboot, compare.
4. Junk/browsers: add a bookmark and saved password, clean everything, confirm both remain (all three browsers).
5. Put a junction to a test folder inside %TEMP%; clean; confirm the target is untouched.
6. Startup, bloatware: disable/remove, reboot, undo, reboot.
7. SFC, DISM, network reset (check the static IP warning).
8. With the adapter connected but watched in Resource Monitor or Wireshark, use every page and filter for WinCleaner.exe.
9. Check scaling at 100, 125, 150, 175, 200%.

## Known limits and risks
- Turning off Windows Update may be reverted by Windows, and Home edition may ignore the policy value.
- Registry names for privacy switches, the Disk Cleanup handler for Windows.old, and the Win32 calls need checking on real Windows.
- "Restore point before system changes" covers services, privacy, startup, apps, repair, Update-file and Windows.old removal. It does not cover ordinary file deletion, and cannot bring back Windows.old.
- Read-only junk files are skipped.
- The .exe will be unsigned, so SmartScreen may warn.
- The self-contained .exe will be large (roughly 100 MB or more) and unpacks some native files to %TEMP%\.net on first run.
