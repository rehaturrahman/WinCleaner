# WinCleaner user guide

For Windows 10 and 11, 64-bit. WinCleaner asks for administrator rights when it starts.
If you elevate with a *different* account's password, it cleans and changes that account, not yours.

## Before first use
This version has not been tested on Windows yet (see TestReport.md). Try it on a spare PC or virtual machine first.
Turn on System Protection for drive C: so restore points can be made.

## Pages
- **Junk cleaner**: *Preview* shows sizes. Tick items, then *Clean ticked*. *Remember my choice* saves your ticks.
  *Quick Clean* handles only temp files older than a day, thumbnails, shader cache, crash dumps, error reports and browser caches. It asks once before deleting.
  Recycle Bin, Update downloads and Windows.old are off by default. Removing Windows.old ends your ability to roll back.
- **Browsers**: cache, cookies and history for Chrome, Edge and Firefox. Close the browser first. Cookies and history are off by default. Passwords and bookmarks are never deleted.
- **Services** and **Privacy**: *Turn off* changes a setting, *Undo* puts back what you had, *Windows default* resets it. Restart or sign out to be sure it has applied. Windows updates can switch things back on.
- **Startup**: disable or enable programs, the same way Task Manager does. Scheduled tasks and Store-app startup items are not listed.
- **Bloatware**: removes listed optional apps for your account only. *Undo* works only while Windows keeps a local copy.
- **File finder**: lists large or identical files. It never deletes. Identical files can still each be needed.
- **Repair**: SFC, DISM (local files only) and network reset. The reset cannot be undone automatically; note any static IP or VPN settings first. A record of the old settings is saved.

## Privacy
WinCleaner contains no network code and keeps no cleaning log. It stores only these, in `%LOCALAPPDATA%\WinCleaner`:
`settings.json` (your ticks), `undo.json` (original values) and, if you reset the network, a copy of the previous network settings.
Windows tools and services that you start or restart may make their own connections.
Do not delete `undo.json` if you want to undo changes later. Undo your changes before removing the app.
