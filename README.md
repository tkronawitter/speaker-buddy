# <img src="assets/logo/speaker-buddy.svg" alt="Speaker Buddy logo" width="48" align="absmiddle"> Speaker Buddy

[![ci](https://github.com/tkronawitter/speaker-buddy/actions/workflows/ci.yml/badge.svg)](https://github.com/tkronawitter/speaker-buddy/actions/workflows/ci.yml)
[![codecov](https://codecov.io/gh/tkronawitter/speaker-buddy/graph/badge.svg)](https://codecov.io/gh/tkronawitter/speaker-buddy)
[![release](https://img.shields.io/github/v/release/tkronawitter/speaker-buddy?include_prereleases&sort=semver)](https://github.com/tkronawitter/speaker-buddy/releases)
[![license](https://img.shields.io/github/license/tkronawitter/speaker-buddy)](LICENSE)
[![OpenSSF Scorecard](https://api.scorecard.dev/projects/github.com/tkronawitter/speaker-buddy/badge)](https://scorecard.dev/viewer/?uri=github.com/tkronawitter/speaker-buddy)
[![OpenSSF Best Practices](https://www.bestpractices.dev/projects/18068/badge)](https://www.bestpractices.dev/projects/18068)

A small timer on the lectern that shows how long you have been talking and colours its screen by
how the talk is going against time marks in your PowerPoint speaker notes: green on plan, red when
you are ahead (talk slower), purple when you are behind (talk faster). Past the planned length it
blinks orange.

Needs: a Windows laptop with PowerPoint, and a
[Waveshare ESP32-S3-Touch-AMOLED-1.8](https://www.waveshare.com/esp32-s3-touch-amoled-1.8.htm)
board with a USB-C cable.

**Status:** pre-1.0 (v0.x). Usable; behaviour and the serial protocol may still change.

## How it works

You put a line such as `## 10:00` into the speaker notes of a slide: you want to reach that slide
ten minutes into the talk. During the slide show, the laptop program reads PowerPoint (it only
reads, it never changes the deck), compares the time at which each marked slide comes up with its
mark, and sends the colour to the timer over USB once per second.

The laptop program can also start the clock for you: at a start time from the notes or the tray
menu, or else at the first slide change of the show. It does so only while the timer stands
untouched at 00:00, see "During the talk".

The tray menu also sets how bright the timer's screen is (not in v0.3.0). The timer keeps that
value, also over a power cut, see "Laptop program".

The timer owns the clock. If the laptop program stops, the timer keeps counting on its own, with a
"disconnected" symbol and without colours, so the talk never depends on the laptop program. The
USB cable is also the timer's only power: unplugged, it switches off. The timer keeps its time in
its flash memory (saved every 10 seconds while the clock runs), so after plugging it back in it
shows the saved time, paused, with "restored" in the top left corner, at most 10 seconds behind.
Tap to go on from there; hold for 1 second to reset to 00:00. If you do nothing for 3 minutes
after the timer started, it drops the restored time and shows 00:00. A talk that has ended (the
slide show ended) or a reset leaves nothing saved, so the timer then starts at 00:00, stopped.
The same holds for a power cut in the first 10 seconds after the clock started: the saved time is
under a second, so the timer comes back at 00:00, stopped, without "restored", as if just switched
on.

## Hardware

- [Waveshare ESP32-S3-Touch-AMOLED-1.8](https://www.waveshare.com/esp32-s3-touch-amoled-1.8.htm),
  368 x 448 AMOLED with touch, used in landscape
- A USB-C cable to the presenting laptop

## Install on the presenting laptop

1. Download `speaker-buddy-setup-<tag>.exe` (for example `speaker-buddy-setup-v0.3.0.exe`) and
   `SHA256SUMS` from the [latest release](https://github.com/tkronawitter/speaker-buddy/releases).
   The setup is about 47 MB, needs no .NET installation and no admin rights.
2. Check the download in PowerShell; the hash must match the line for the setup in `SHA256SUMS`:

   ```powershell
   Get-FileHash .\speaker-buddy-setup-<tag>.exe -Algorithm SHA256
   ```

3. Run the setup. It is not code-signed: if SmartScreen warns, choose "More info", then "Run
   anyway". If Smart App Control is switched on, expect it to block the setup; then turn Smart App
   Control off. The setup asks nothing about a folder: the program goes to
   `%LOCALAPPDATA%\Programs\Speaker Buddy`. It adds the Start menu shortcuts "Speaker Buddy" and
   "Speaker Buddy (no auto-start)", an optional desktop shortcut (unchecked) and an entry in
   "Installed apps". The last page offers to start the program; its icon sits at the right end of
   the taskbar, perhaps behind the small arrow (^).
4. Plug in the timer and run the colour test once, from the install folder:

   ```powershell
   & "$env:LOCALAPPDATA\Programs\Speaker Buddy\speaker-buddy.exe" --demo | Out-Host
   ```

   Close the tray program first ("Quit" in its menu, in v0.3.0 "Stop and release port"): only one
   program can use the timer's port at a time. The test also sets a talk length of one minute, so a
   running clock turns orange after 1:00. Stop the test with Ctrl+C.

If the laptop starts the clock when it should not, on stage first quit the running program (tray
menu, "Quit"), then open the shortcut "Speaker Buddy (no auto-start)": it starts
`speaker-buddy.exe --no-auto-start`, without typing. While the program still runs, the shortcut only
shows the message "Speaker Buddy is already running" after about 5 seconds. In v0.3.0 the menu entry
is "Stop and release port", and while the program still runs the shortcut does nothing and shows no
message.

The release also holds `speaker-buddy.exe` on its own: the same file the setup installs, one file
without an installer. Check it against `SHA256SUMS` the same way, run `Unblock-File` on it after the
download, and start it once by hand (SmartScreen and Smart App Control act as for the setup).
Without the setup there are no shortcuts and no uninstaller; see "Uninstall" for removing it.

If you used the bare `speaker-buddy.exe` before, quit it first ("Quit" in its tray menu, in v0.3.0
and older "Stop and release port"), then delete that exe and the shortcuts you made for it, then run
the setup. If an old bare exe starts first, it holds the program's tray lock and the installed one
does not start: it says "Speaker Buddy is already running" (v0.3.0: exits without a message), and
the log gets "already running, exit". An old bare exe started second exits without a message. Your
logs, rehearsal files and settings (not in v0.3.0) in `%LOCALAPPDATA%\speaker-buddy` stay; the bare
exe and the installed program share that folder.

### Upgrade

Run the newer setup over the old one. The program is replaced; the logs, rehearsal files and settings
(not in v0.3.0) stay.
If the program runs from the install folder, the setup lists it and asks before it stops it; the
question says that the timer keeps counting, but without colours. During a talk, choose No. After
a yes it stops the program, which can take up to 30 seconds, installs, then starts the program again
with the options it had (for example `--no-auto-start`). After a no nothing is changed. A copy that
runs from another folder is not stopped; the setup only tells you about it. Installing an older
setup over a newer version works too, after a warning; No there keeps the newer version.

Stopping the program releases the timer's serial port: a timer on stage loses its laptop connection
until the program runs again. Upgrade before the talk, not during it.

For an unattended run, `speaker-buddy-setup-<tag>.exe /VERYSILENT /STOPRUNNING` stops a running
program without asking. Without `/STOPRUNNING` the setup asks (a silent setup with
`/SUPPRESSMSGBOXES` answers no): then nothing is changed and the setup ends with exit code 7.

### Uninstall

Settings > Apps > Installed apps > Speaker Buddy > Uninstall. The uninstaller asks whether to
remove the program completely, says that this also deletes the settings (not in v0.3.0), logs and
rehearsal files and how to open their folder. Copy `%LOCALAPPDATA%\speaker-buddy` first if you want
to keep them. If the
program runs, the uninstaller then lists every running copy, from any folder, and asks before it
stops them, which can take up to 30 seconds; a no keeps the program installed and running, ends the
uninstall with exit code 1 and removes nothing. After a yes it removes the program, its
shortcuts and `%LOCALAPPDATA%\speaker-buddy` with all settings, logs and rehearsal files. A shortcut
you made
by hand and a bare exe you downloaded stay. The uninstaller refuses to run if the install folder
lies in or around `%LOCALAPPDATA%\speaker-buddy`.

The uninstaller takes the same switches: `/VERYSILENT /STOPRUNNING` removes it without asking.

To remove the bare exe by hand: delete the exe and its shortcuts, then
`%LOCALAPPDATA%\speaker-buddy`.

### Flash the timer

To put a release firmware on the board, flash `speaker_buddy-merged.bin` with esptool 5 or
later (older versions spell the command `write_flash`):

```sh
esptool --chip esp32s3 write-flash 0x0 speaker_buddy-merged.bin
```

Flashing the merged image erases the saved time (it is `0xFF` across the storage area), so the
timer starts at 00:00 afterwards. Flashing the single parts listed in `flash_args` (`0x0`,
`0x8000`, `0x10000`) should keep it; that is not tested on the board. The same holds for the screen
brightness set from the tray menu (not in v0.3.0): after flashing the merged image it is 80 % again.

## How to set marks

A mark says "this is where I want to be when this slide comes up". It is not a schedule for every
slide. Put marks on the few slides where you can talk a little more or a little less: a demo you
can shorten, an example you can skip, a story you can stretch. Those are the places where you can
win time back or spend time you have, so those are the places where you want to know how you are
doing.

Each mark stands on its own. When you reach a marked slide, the timer compares the elapsed time
with that mark only; what earlier marks said does not matter any more. If you were behind at
10:00 and are on time at 20:00, the slide at 20:00 is green.

- Write the mark on its own line in the speaker notes: `## 10:00`, two hashes, a space, then
  minutes (0 to 99) and seconds
- One mark per slide counts, the first one in its notes. One mark every few minutes is enough; put
  the last one close to the end of the talk
- Marks on hidden slides are ignored
- Tell the timer how long the talk is with a line `## session length 45:00` in the notes of any
  visible slide; if there are several, the first counts. Without it, the highest mark counts as the
  length if it is at least 5:00, else the default talk length from the settings file (not in v0.3.0,
  see "Settings"), if you set one. `--length` when starting the program overrides all of these
- To have the clock start at a set time, add `## session start 14:30` (24 hours, `H:MM` or
  `HH:MM`) to the notes of any visible slide; if there are several, the first counts. Without it
  and without a start time picked in the tray, the first slide change starts the clock, see
  "During the talk"
- Green means within the tolerance of the mark: the talk length divided by 45, at least 0:45. A
  45-minute talk allows 1:00 either way, a 60-minute talk 1:20. The settings file can fix the
  tolerance instead and can replace green, red and purple, which are the default colours (not in
  v0.3.0, see "Settings")

Check a deck before the talk:

```powershell
.\speaker-buddy.exe --check deck.pptx | Out-Host
```

It lists the marks per slide, the talk length, the tolerance and how the clock starts, and reports
lines that look like marks but are not (such as `## 10:75`, `##10:00` or `## 10.00`), marks on
hidden slides, marks that go backwards, and session length or session start lines that look wrong
(such as `## session lenght 60:00` or `## session start 25:00`), sit on hidden slides or appear
more than once. It needs no PowerPoint. Exit code 0 means no problems, 1 means problems were reported,
2 means the deck could not be read or the options were wrong.

`--check` also uses the settings file (not in v0.3.0): it says when the talk length or the tolerance
comes from it, and lists under "Settings" what in the file is not used. That list does not change the
exit code, which is about the deck only.

## During the talk

Start the laptop program before the talk; it sits in the notification area and waits for the
slide show.

Before the talk:

- Check that the timer shows 00:00 and stands still
- Ending the slide show does not stop the clock. A backstage click-through that started the clock
  keeps it running into the talk, and after it the laptop does not start the clock for 30 minutes
  (see below). Run click-throughs with `--no-auto-start`, or reset the timer and tap at the start
  of the talk

The clock starts in one of three ways:

- At the start time, while the slide show runs: the `## session start` line in the notes, or a
  time picked in the tray menu under "Start time" (the tray time wins)
- Without a start time, at the first slide change of the show, away from its first visible slide
- When you tap the screen

A start time falls back to the first slide change, as long as the show is still on its first
visible slide, if it was:

- missed by a minute or more
- reached while no timer was connected

A start time more than 12 hours past counts as the next day's: until then neither the time nor a
slide change starts the clock (rehearsing at 22:00 a deck with `## session start 9:00`, for
example).

The laptop starts the clock only if the timer shows 00:00, stopped, and has not been touched since
it was switched on or last reset to 00:00. If the timer showed "restored" and dropped that time
after 3 minutes, that counts as a reset. The timer then shows the label "auto start" in the top
left corner until you touch it or the clock reads 05:00 (in v0.3.0 only until you touch it).

Once the clock has run during or after a slide show, the laptop does not start it again, for any
deck, until 30 minutes have passed with no slide show running and the clock stopped, or until you
pick or clear a start time in the tray. So a power cut or a cable pull in a demo break of up to 30
minutes does not start the clock in the middle of the talk, as long as the laptop program keeps
running. A different deck shown within these 30 minutes is not started by the laptop either; tap.
Example: a click-through ends at 13:50 and you reset the timer at 13:55. A talk at 14:10 is within
the 30 minutes, so the laptop does not start the clock. Tap, or pick the start time in the tray
after the reset.

After a break in the slide show, go on with Shift+F5 (from the current slide). On purpose, a show
resumed on a later slide does not start the clock.

On the timer:

- Tap the screen to start the clock
- Hold for 1 second to pause it; tap to go on
- Hold for 1 second while paused to reset it to 00:00

If the laptop started the clock when you did not want it to:

- Right now: hold to pause, hold again to reset to 00:00, tap when your talk starts
- To have the laptop start the clock again sooner than 30 minutes: reset the timer to 00:00, then
  pick the start time in the tray

After a power cut the timer comes back paused with the label "restored" in the top left corner; a
tap or a hold removes the label, see "How it works". Pulling the cable and plugging it back in is a
power cut, however short. After a watchdog, crash or USB reset a running clock runs on; a clock the
laptop started loses its "auto start" label.

When the clock is not running (at 00:00 or paused, also paused in overtime) and nobody has touched
the timer or changed anything from the laptop for 5 minutes, the screen goes black with the logo
ring drifting slowly and the brightness turned down to 20 %, whatever brightness is set. The time,
the colours, the "restored" label and the USB symbol are hidden while it shows and come back
unchanged. A touch only wakes the timer: it does not start, pause or reset the clock, so tap again
to start. The laptop wakes it with a start line, a new length (`--length`), a change of colour or
deviation or a new brightness from the tray menu (not in v0.3.0); it does not wake for the laptop
sending the same state every second. The screen saver never comes on while the clock runs, nor
during the startup screen.

Timer firmware up to v0.1.1 cannot be started by the laptop; tap as before. The log says "timer
firmware without auto-start, tap to start the clock".

| Screen | Meaning |
| --- | --- |
| Logo, "Speaker Buddy" and the version | Startup screen, about 2 seconds or until you tap |
| Black, with a dim logo ring drifting slowly | Screen saver: the clock has not run for 5 minutes; touch the screen to wake it |
| Black | No slide show, or no mark reached yet. When a show that ran past its length ends, the orange stops and the clock keeps counting; with `--length` the timer stays orange past that length |
| Green, no deviation | On plan |
| Red, with a deviation such as `-0:45` | Ahead: talk slower |
| Purple, with a deviation such as `+1:30` | Behind: talk faster |
| Orange, blinking | Over the planned length |
| USB symbol with an X | No data from the laptop for 3 seconds; the clock keeps counting |
| "restored" top left | The time was saved before a power cut or a restart and is shown paused; tap to go on, hold to reset |
| "auto start" top left | The laptop started the clock; the label goes at the first touch or at 05:00 (v0.3.0: only at a touch) |

Without the laptop the timer switches to blinking orange at 60:00.

## If something goes wrong

- **The setup or the uninstaller says it cannot stop Speaker Buddy:** close the program ("Quit" in
  its tray menu, in v0.3.0 "Stop and release port"; for a console run such as `--demo`, close its
  window) and run it again. If that does not help, restart the laptop and try again. The log of the
  run says "Running copies could not be stopped". Setup and uninstaller write a log to the `%TEMP%`
  folder; the setup log is named `Setup Log <date> #<n>.txt`, and `/LOG="file"` writes it to `file`
  instead
- **The setup refuses to install:** the install folder lies in or around
  `%LOCALAPPDATA%\speaker-buddy`, which the uninstaller deletes, or a running copy was not stopped
  (you answered no, or `/SUPPRESSMSGBOXES` answered for you). Both end with exit code 7
- **The installed program says "Speaker Buddy is already running", but you see no icon of it:** a
  copy from another folder (for example the old bare exe) runs and holds the tray lock ("already
  running, exit" in the log). Quit that copy first ("Quit" in its tray menu, in v0.3.0 and older
  "Stop and release port"). v0.3.0 shows no message: the installed program just exits about 5
  seconds after its start
- **The program log says "stopped by the installer (forced, process N)":** the program did not
  end within about 22 seconds of the stop request, so the installer ended it by force and the last
  log lines of that run may be missing. A stop on request logs "stop requested from outside
  (installer or uninstaller)", see "Laptop program". The uninstaller writes "stopped by the
  uninstaller (forced, process N)" and then deletes the log with the rest
- **USB symbol with an X:** the laptop program has stopped or the cable is loose. The clock keeps
  counting; start the program again, it finds the timer on its own
- **"Timer brightness" offers no steps (not in v0.3.0):** the menu entry says why. "(no timer
  connected)": check the USB cable. "(needs a timer firmware update)": the timer's firmware is too
  old, see "Flash the timer"; the firmware of v0.3.0 and older cannot set the brightness. If a pick
  does not arrive, the check mark stays on the old value and the log says "brightness N% not
  confirmed by the timer"; pick it again
- **Colours do not match your notes after editing them:** the program reads the notes when the
  slide show starts. End the show and start it again
- **A setting has no effect (not in v0.3.0):** if "Open settings" in the tray menu names a line or
  says "file cannot be read", "Open log" says why. If it says neither, end the slide show and start
  it again: a change applies from the next start of a show
- **The program misbehaves:** right-click its tray icon and choose "Quit" (in v0.3.0 the entry is
  "Stop and release port"). The timer keeps counting, without colours; PowerPoint is not affected
- **The screen freezes, goes black and shows the saved time:** the timer's watchdog restarted it
  about 5 seconds after its display or its USB task hung. The clock runs on from the restart, the
  laptop program reconnects on its own and the colours return with its next line. After three
  such restarts in a row the watchdog stops restarting the timer until the next power-on
- **Black screen, no colours, though PowerPoint is running:** the laptop program could not read
  PowerPoint for more than 5 seconds (PowerPoint busy, for example with a video or a dialog). It
  sends neutral until PowerPoint answers again, then the colours return. The log says "PowerPoint
  data stale since ..." and "PowerPoint data back after N s, colours on again". The tray menu says
  "Colours off until PowerPoint answers", or "PowerPoint not responding: check for an open dialog"
  while no show is followed (not in v0.3.0)
- **You saved the deck during the talk (Save As, or the first AutoSave of a cloud deck):** the
  program keeps following the show and the marks stay. If the deck is renamed, the log says "slide
  show of X is now Y". While PowerPoint takes the show out of its list for a few seconds, the log
  says "slide show of X not listed, waiting up to 20 s", the colours go neutral after 5 seconds
  and come back with "slide show of X back after N s". If the show does not come back within 20
  seconds, the program treats it as ended ("slide show of X ended"). Esc ends the show at once
- **Colours are off for the rest of the talk after the cable was out:** the timer came back at
  00:00 after the clock had run for a while, so the program cannot tell where in the talk you are
  and shows neutral until the show ends. Log: "timer came back at 0 after a disconnect at t=N s,
  colours off until the show ends". A timer that comes back paused at its saved time stays neutral
  until you tap, then the colours go on. The tray menu says "Following the slide show: colours off
  until it ends" in the first case and "Paused after the reconnect: tap the timer to go on" in the
  second (not in v0.3.0)
- **The timer is silent for a few seconds:** after 3 seconds without a line the program shows
  "Timer connection lost: check the USB cable" (v0.3.0: "waiting for the timer") but keeps the port;
  the next line from the timer connects it again. After 30 seconds of silence, or when the port
  disappears, it opens the port again. Before the first connection the tray menu says "Waiting for
  the timer: check the USB cable"
- **The clock did not start by itself:** tap to start it. The log usually says why, for example
  "... clock not started by laptop: clock already used since the last 30 min without a show",
  "start time 14:30 already past" or "no clock start on a slide change in this show: not on the
  first visible slide". While the timer is at 00:00, the first line under "Start time" in the tray
  menu can say so too: "Tap the timer to start the clock" or "14:30 passed: first slide change
  starts it" (not in v0.3.0)
- **The clock started too early, for example during a backstage click-through:** hold 1 second to
  pause, hold again to reset to 00:00, then tap when your talk starts. Ending the slide show does
  not stop the clock
- **The laptop keeps starting the clock when it should not:** quit the program ("Quit"), start it
  again with `--no-auto-start` (the second shortcut, see "Install on the presenting laptop"), then
  tap when your talk starts. In v0.3.0 the menu entry is "Stop and release port", and while the
  program still runs the second shortcut does nothing and shows no message
- **Log:** "Open log" in the tray menu, or `%LOCALAPPDATA%\speaker-buddy\logs`
- Keep a second timer running as a backup

## Laptop program

`speaker-buddy.exe` runs on Windows with PowerPoint. Started without options it sits in the
notification area, follows the slide show and drives the timer. While it waits for the timer, its
icon is a thin grey ring with three dots; with the timer connected it is the logo in colour.

The tray menu starts with two status lines, for the timer (for example "Timer connected") and the
slide show (for example "Following the slide show: 3 time marks"). Below them are "Start time",
"Timer brightness", "Open log", "Open settings" (see "Settings"), a line with the versions and the
port, and "Quit (timer keeps counting, colours stop)",
called "Quit" on this page. "Start time" first says what starts the clock, for example "Clock starts
at 14:30 (notes)", or why there is no such line. It offers the current hour and the next three in
5-minute steps (the current minute counts as past) and has "Clear start time", which reads "Use the
start time from the notes" when both the notes and the menu set one. With `--no-auto-start` the item
reads "Start time (auto-start off)" and has no submenu. The tooltip puts the same into one line, for
example "Speaker Buddy: timer connected, following the slide show, 3 time marks, clock starts at
14:30 (notes)".

"Timer brightness" (not in v0.3.0) sets the brightness of the timer's screen: 100, 80 (default), 60,
45 or 30 %. The timer changes it at once; the check mark shows the value the timer reports. The
timer saves it in its flash memory 3 seconds after the last change and keeps it over a restart or a
power cut; a power cut within these 3 seconds brings back the previous value. It needs a timer
firmware that knows the setting, which v0.3.0 and older do not; with older firmware the entry reads
"Timer brightness (needs a timer firmware update)".

v0.3.0 differs: no status or version lines, no "Timer brightness" or "Open settings", "Stop and
release port" instead of "Quit", the same icon in grey while it waits, "Clear" in "Start time", and
the port and start time in the tooltip.

The notes value shows as soon as a saved deck on a local drive (internal disk or USB stick) is the
deck in front in PowerPoint, before F5. For a deck with unsaved changes, a cloud deck (OneDrive,
SharePoint) or a deck on a network share it shows once the slide show runs. Before F5 the value is
only shown: nothing starts the clock until the slide show runs.

After "Quit" the program can be started again at once. If the port was not released in time, the log
says "stopped, port release pending"; the new instance then retries to open the port every second
until Windows lets go. A second start while the program runs shows the message "Speaker Buddy is
already running" after about 5 seconds, which says where to find the icon and how to start without
auto-start, and exits when you close it (v0.3.0: exits without a message). The log says "already
running, exit". A start with options the program does not understand writes "invalid arguments, not
started: ..." to the log.

The installer and the uninstaller first close an open "already running" message. They can stop a
running tray program the same way as "Quit" does: the log then says "stop requested from outside
(installer or uninstaller)". If the program
could not set up this stop signal at start, the log says "stop signal not available, the installer
cannot stop the program gently: ..."; the program runs as usual, and the installer ends it by force
if it has to stop it.

The program uses a serial port only after it has received a valid line from it. If another board
with the same USB ID is plugged in, it is skipped after 3 seconds and the next port is tried,
lowest COM number first; nothing is written to a port that has not proved to be the timer. The log
says "COMn sent no timer line within 3 s, not used". A close that hangs is given up after 2
seconds ("closing COMn hangs, abandoned after 2 s").

With more than one slide show running, the program follows one and stays with it: at its start
the first show it finds, later the first show that starts. When the followed show ends, every
show still running is ignored until it ends; a show started after that is followed, the same deck
again or another one. A second deck shown during the talk, for a demo for example, never changes
the marks or the length on the timer. The log names each ignored show.

At the start of a show the program reads the notes from the deck file if the deck is saved and is
a local file; the line "slide show of X started" then ends with "notes read from the file in N
ms". With unsaved changes, a cloud deck, or a file that cannot be read or does not match the show,
it reads them over PowerPoint, which is slower. The last two cases log "notes of X read over
PowerPoint, the file could not be read: ..." or "notes of X read over PowerPoint: the file has N
slides, the show M".

Before F5 the program looks at the deck in front once a second and reads its notes from the file
only when the deck, its saved state or the file changed. It logs "open deck X: session start H:MM
from the notes on slide N, read from the file in N ms" or "open deck X: no session start, read from
the file in N ms". A deck it does not read before F5 logs "open deck X: session start shown once
the slide show runs" with the reason: "(unsaved changes)", "(not saved on a local drive)", ", the
file could not be read: ..." or ": the file has N slides, PowerPoint M".

During the show the program reads PowerPoint several times a second. A read that takes 1 second
or more, but less than 5, is logged as "PowerPoint poll slow: 1-2 s" or "PowerPoint poll slow: 2-5
s"; repeats are folded into a count. When the followed show ends, or the program stops during it,
one line sums up its reads: "show polls: N, median X ms, p95 Y ms, slowest Z ms, failed F". Failed
reads include the time a show is missing from PowerPoint's list, for example during a cloud save.

With the setup, run the commands below from the install folder
(`%LOCALAPPDATA%\Programs\Speaker Buddy`) or use the Start menu shortcuts.

| Command (PowerShell) | Purpose |
| --- | --- |
| `.\speaker-buddy.exe` | Starts in the notification area |
| `.\speaker-buddy.exe --length 45` | Starts in the notification area with a fixed talk length, in minutes or `m:ss` |
| `.\speaker-buddy.exe --port COM4` | Uses this serial port instead of finding the timer by its USB ID; also works with `--demo` |
| `.\speaker-buddy.exe --no-auto-start` | Starts in the notification area; the laptop never starts the clock, tap to start it |
| `.\speaker-buddy.exe --rehearsal` | Starts in the notification area and writes a rehearsal log, see below |
| `.\speaker-buddy.exe --check deck.pptx` | Checks the marks of a deck, see "How to set marks" |
| `.\speaker-buddy.exe --demo` | Sends a colour test pattern to the timer, see also "Settings" |
| `.\speaker-buddy.exe --help` | Lists the options |

The program is a Windows application, so PowerShell does not wait for it. Append `| Out-Host` to
`--check`, `--demo` and `--help` to see their output before the prompt returns.

### Settings

Not in v0.3.0. "Open settings" in the tray menu, directly below "Open log", opens
`%LOCALAPPDATA%\speaker-buddy\settings.ini`. The first click creates the file, with every value
explained and commented out. Write one `name = value` per line; a line that starts with `#` is a
comment. To set a value, remove the `#` at the start of its line, change the value and save.

| Name | Default | Allowed |
| --- | --- | --- |
| `tolerance` | `auto`: talk length divided by 45, at least 0:45 | `auto`, or `0:10` to `5:00` (minutes:seconds) |
| `default talk length` | none | 5 to 999 minutes, such as `45` or `44:30`; counts if the notes give no length, see "How to set marks" |
| `colour on plan` | `#00A000` | `#RRGGBB` |
| `colour ahead` | `#C00000` | `#RRGGBB` |
| `colour behind` | `#8000A0` | `#RRGGBB` |

A change applies from the next start of a slide show, never during a running one. A line the program
does not understand is not used and the default applies. About 2 seconds after you save, the menu
entry says so, for example "Open settings (line 7 not used)" or "Open settings (3 lines not used)";
the log and `--check` give the reason.

A colour is refused if the timer's digits would be hard to read on it, or if two of the three
colours, or one of them and black, look too alike; a colour you set is also compared with the
defaults of those you did not set. Then all three default colours apply. The black
before the first mark cannot be changed. A colour near orange is allowed, but hard to tell from the
orange that blinks in overtime. To try your colours, quit the tray program and run `--demo`: it uses
them and says if it refuses one.

### Rehearsal log

With `--rehearsal` (it combines with `--length` and `--port`) the program writes one CSV file per
slide show into the log folder, `%LOCALAPPDATA%\speaker-buddy\logs`, named after the time of its
first row and the deck, for example `rehearsal-2026-10-25-143005-mytalk.csv`. The log names the file when
the first row is written. Each slide change adds a row, going back a slide too, once the timer has
reported its time:

```text
time,slide,mark_s,t_s,deviation_s,colour
14:30:05,1,,3,,neutral
14:32:05,2,60,123,63,purple
```

| Column | Meaning |
| --- | --- |
| `time` | Clock time of the slide change |
| `slide` | Slide number in the deck |
| `mark_s` | The slide's mark in seconds, empty if it has none |
| `t_s` | Elapsed time on the timer in seconds |
| `deviation_s` | The deviation line of the timer: seconds behind plan (positive, purple) or ahead (negative, red), empty when green or neutral |
| `colour` | `neutral`, `green`, `red` or `purple`, as the timer showed it; with own colours these names still stand for no colour, on plan, ahead and behind |

Times are in seconds so a spreadsheet can sort and subtract them. The file is standard CSV with a
comma as separator; Excel with German settings puts it into one column on a double-click, so import
it there with Data > From Text/CSV. A new show, or a new start of the program,
always starts a new file. The 30-day cleanup of the log folder leaves rehearsal files alone. Uninstalling Speaker Buddy
deletes the rehearsal files with the rest of the log folder; copy them first.

## Feedback and contributing

Report bugs and ideas in the [issue tracker](https://github.com/tkronawitter/speaker-buddy/issues).
[CONTRIBUTING.md](CONTRIBUTING.md) says how to propose a change and what a pull request needs. For
security problems see [SECURITY.md](SECURITY.md).

## For developers

### Repository layout

| Path | Content |
| --- | --- |
| `laptop/` | Laptop program, C# / .NET 10. `SpeakerBuddy.Core` holds the platform-neutral logic and its tests, `SpeakerBuddy.App` is the Windows program (`speaker-buddy.exe`) |
| `firmware/` | ESP-IDF firmware for the timer. `components/timer_core` holds the clock, protocol and display logic in plain C, with host tests in `test/host` |
| `docs/protocol.md` | The serial protocol between timer and laptop program |
| `installer/` | Inno Setup script of the per-user setup (`speaker-buddy.iss`) |
| `tools/` | `check-image.ps1` / `check-image.sh`, `check-test-count.ps1`, `check-coverage.ps1` (fails when line coverage is below its floor), `check-runtime-patch.ps1` (fails a release with an outdated .NET runtime), `check-version-map.ps1` (checks the file version each kind of tag maps to), `find-port.ps1` (prints the timer's COM port), `publish-laptop.ps1`, `sign.ps1`, `build-installer.ps1` (builds the setup), `test-installer.ps1` (installs, upgrades and uninstalls the setup on a CI runner), `make-icons.ps1` (builds the `.ico` files from the logo), `tnum-font.py` and `make-time-fonts.ps1` (regenerate the time fonts with tabular figures), `check-idf-pins.sh` (checks that all ESP-IDF pins agree), `update-firmware-lock.py` and its test (the pull request for newer firmware components) |
| `assets/logo/` | Logo as SVG masters and the app and tray icons |
| `.github/workflows/` | CI, release, firmware components and OpenSSF Scorecard workflows |

### Build and test the laptop logic

Requires the .NET 10 SDK in the version `global.json` pins: 10.0.404 or a later 10.0.4xx patch.

```sh
dotnet test laptop/SpeakerBuddy.sln
```

CI also fails when a test project ran fewer tests than a floor (`tools/check-test-count.ps1`, steps
"Test count" in `ci.yml`), so a run that discovers no tests cannot pass. The floors sit below the
current counts; lower one only in the commit that removes tests.

CI also fails when line coverage drops below a fixed floor (Core 95 %, App 87 %, the firmware logic
in `timer_core` 96 %; steps "Coverage floor" in `ci.yml`, `tools/check-coverage.ps1`); lower a floor
only in the commit that explains why. Generated code, `firmware/main` and the scripts are not
measured.

The NuGet packages are pinned, transitive ones included, in the `packages.lock.json` of each project.
After you change a `PackageReference`, run `dotnet restore laptop/SpeakerBuddy.sln` and commit the
updated lock files. CI and `publish-laptop.ps1` restore in locked mode and fail if a lock file does
not match its project. They also fail on a package with a known vulnerability (NU1901 to NU1904) or
if the vulnerability data cannot be reached (NU1900); for NU1900 in CI, run the job again first.
Package pruning is switched off in `laptop/Directory.Build.props`, so that Windows and Ubuntu
resolve the same packages and one lock file fits both. The vulnerability check therefore also covers
packages whose copy in the .NET framework is the one that ships.

### Build and flash the firmware

Requires ESP-IDF v6.1.1. The component versions are pinned in `firmware/dependencies.lock`. Test
the plain C logic on the host first; this needs CMake and a C compiler (Linux or WSL):

```sh
cmake -S firmware/test/host -B build-host
cmake --build build-host
ctest --test-dir build-host
```

Build the image from an ESP-IDF shell, check it, then flash it. `tools/find-port.ps1` prints the
board's COM port (found by its USB ID), so no port is hardwired. This step is for Windows and
PowerShell; in `sh`, pass the port by hand with `-p` or set `ESPPORT`:

```powershell
cd firmware
idf.py build
pwsh ../tools/check-image.ps1 build/speaker_buddy.elf
idf.py -p (pwsh ../tools/find-port.ps1) flash
```

Instead of `-p`, set the environment variable `ESPPORT` (`esptool` reads `ESPTOOL_PORT`). The
script exits 1 if no board is found and 2 if more than one is connected; then pass the port to
`idf.py -p` yourself.

`check-image` must exit 0 before every flash. It looks for `nm` in `IDF_TOOLS_PATH`,
`~/.espressif` and `~/esp/.espressif`; if none has it, it fails with "IMAGE NOT CHECKED". The firmware must contain no radio code: it fails
if the image or its linker map contains Wi-Fi, Bluetooth, over-the-air update or TinyUSB code.
It also fails an image that contains the bench hang (symbol `speaker_buddy_bench_hang`).

CI builds a second firmware as the artifact `firmware-bench`, with a version ending in `-bench`,
to test the watchdog on the board: the UI hangs once per power-on, 60 seconds after the clock
first runs, and the watchdog resets the board. Never flash it for a talk. `check-image --bench`
(`-Bench` in the PowerShell script) requires the hang instead of forbidding it. Flash only the CI
artifact for bench tests: a local build keeps its own `sdkconfig`.

### Publish and sign

```sh
pwsh tools/publish-laptop.ps1
pwsh tools/sign.ps1
pwsh tools/build-installer.ps1
```

`publish-laptop.ps1` writes one self-contained `laptop/publish/speaker-buddy.exe` (about 51 MB),
so the presenting laptop needs no .NET runtime. `sign.ps1` signs it with a code signing
certificate from `Cert:\CurrentUser\My` (found by subject, or pass `-Thumbprint`) and an RFC 3161
timestamp, then checks the signature. The certificate is self-signed for now: Windows shows the
signature as valid only on machines that trust it, and it is not expected to satisfy Smart App
Control. Copy the exe without a browser download, or run `Unblock-File` on it after copying.

`build-installer.ps1` builds `speaker-buddy-setup-<version>.exe` (about 47 MB) from that exe with
Inno Setup 7.1.1. It downloads the pinned installer, checks its SHA-256 and its signer before
running it and fails otherwise; there is no fallback to another Inno Setup version. On a machine
that has Inno Setup, `-Iscc <path>` uses it for a local build (only its version is checked; never
for a release). `sign.ps1 -Path` also takes the setup, and `build-installer.ps1 -SignTool`
signs the setup and its uninstaller; signing is not switched on yet.
### Releases

A release starts with an annotated tag on a commit of `main`, named `vX.Y.Z`, or `vX.Y.Z-rcN`
(also `-alphaN`, `-betaN`, each also with a dot before N) for a pre-release. The numbers have no
leading zeros and N is at most 99; the release run rejects any other name. Only repository admins
can create `v*` tags.

```sh
git fetch origin
git merge-base --is-ancestor 40071aa <commit>
git tag -a vX.Y.Z -m vX.Y.Z <commit>
git push origin vX.Y.Z
```

- The second command must exit with code 0. A commit older than `40071aa` carries the previous
  release workflow, without the checks and the approval described here
- A release candidate and its final release share one commit. Push the final tag only after the
  release run of the candidate has finished: `git describe` returns the newest annotated tag of a
  commit

The tag runs `.github/workflows/release.yml`:

1. It checks the tag name and that the tagged commit is on `main`
2. It builds the firmware, runs `check-image` on it, publishes the single-file exe and builds the
   setup from that exe. The setup is then installed silently on the runner, the installed exe must
   be byte for byte the published one, and after the uninstall the program folder, the entry in
   "Installed apps", the shortcuts and the data folder must be gone. Each build
   fails if its version differs from the tag. The exe's file version is a number `X.Y.Z.R` that
   rises with every release: R sorts alpha below beta below rc below the final release. Builds
   without a tag (CI) show `0.0.0.0`
3. It writes `SHA256SUMS`, attests the build provenance of every asset and creates a draft release
4. It waits for approval in the environment `release`. Check the assets and notes of the draft
   first, then approve; the release is then published. A tag without a hyphen is marked as the
   latest release, a tag with a hyphen becomes a pre-release. Before approving, replace the
   placeholder under "What changes / Upgrade" in the draft notes with a short summary and what an
   upgrade needs. The draft notes also list every pull
   request since the last final release, grouped into "Changes" and "Dependencies", for a
   release candidate as well as for the final release

If the run fails or times out while it creates the draft release, a draft with only part of the
assets can remain. Delete that draft, not the tag, before you run the job again.

Published releases are immutable: their assets and tag cannot change afterwards, and the tag name
of a deleted release cannot be used again. A mistake is fixed with a new version. This does not
apply to `v0.1.0` and the pre-releases before it.

The release workflow runs no tests; it relies on the CI checks of the pull request that brought
the commit to `main` (see "Branch rules"). The release notes say how to verify a download.
Firmware and laptop program report their version from `git describe`. The exe and the setup in a
release are not code-signed: the local signing key (see [Publish and sign](#publish-and-sign)) stays
on the machine it was created on, and signing of releases is not set up yet; see
[Code signing policy](#code-signing-policy).

### Dependency updates

Dependabot (`.github/dependabot.yml`) checks each week the GitHub Actions, the NuGet packages of
the laptop program, the .NET SDK pinned in `global.json` and the ESP-IDF image (new major versions
of the SDK and of ESP-IDF are ignored), and opens pull requests for updates. It reads the image from
`firmware/Dockerfile`, which is never built. Such a pull request fails CI on purpose until
`tools/check-idf-pins.sh` finds all ESP-IDF pins equal, and needs a board test before the merge.
From an image tag with two numbers Dependabot offers no patch releases; the script warns, look for
them by hand. The actions are pinned by commit SHA, which the
repository requires, and only actions from GitHub, `codecov/codecov-action` and
`ossf/scorecard-action` are allowed.
A version update waits until the release is a few days old (cooldown): 7 days for actions, NuGet
packages and the ESP-IDF image, 14 days for NuGet major versions, and Dependabot's default of 3 days
for the .NET SDK, because an SDK update is how a .NET runtime security fix reaches the program.
Security updates are not delayed.
`actions/attest` runs only in the release workflow and `actions/download-artifact` only there and in
`firmware-components.yml`, so pull request CI proves an update of neither.

Dependabot has no ecosystem for the ESP-IDF component manager, so the workflow
`firmware-components.yml` covers `firmware/dependencies.lock`. It runs on Tuesdays at 04:37 UTC,
resolves the lock within the version ranges and, once every new version is at least 7 days old,
opens one pull request from the branch `bot/firmware-components`. A person clicks "Approve workflows
to run" there, so that CI starts, and tests the firmware on the board before the merge. The workflow
needs the repository setting "Allow GitHub Actions to create and approve pull requests". It leaves
the branch alone once someone else has pushed to it. These stay manual: the exactly pinned board
package (the run only warns of a newer one), new or dropped components (the run fails) and new
ESP-IDF majors.

Dependabot does not cover Inno Setup either, which builds the setup: check it by hand once a month
and before a release. Its
version, download URL, SHA-256 and signer are pinned together in `tools/build-installer.ps1`. Move
the pin by hand, check the new download's hash and signer, and merge it only when the installer
checks in CI pass.

The `firmware-host` job of CI lints all workflows with actionlint 1.7.12 and zizmor 1.33.1; zizmor
runs offline, so without the checks that ask GitHub, and also reads `dependabot.yml`. Dependabot
does not move these two pins: change version and SHA-256 in `ci.yml` together, by hand. Exceptions
are in `.github/actionlint.yaml` and in inline comments.

Dependabot alerts and Dependabot security updates are switched on for the repository, so a
vulnerable dependency is reported and gets a pull request without waiting for the weekly run.
CodeQL default setup scans the GitHub Actions workflows, the C# code, the C code (without a build)
and the Python code (default query suite, weekly and on changes to `main`); it is not a required
check.

CI also runs on `main` every Monday at 04:23 UTC, so that a new advisory against a package fails a
run even when nothing changes. GitHub switches this schedule off after 60 days without activity in
the repository. The lock files and this check do not cover the .NET runtime that is built into the
exe; it follows the SDK in `global.json`. The release workflow checks it with
`tools/check-runtime-patch.ps1`: a release fails when the exe bundles a runtime older than the
newest .NET security release, when that .NET version is out of support, or when Microsoft's release
metadata cannot be read. Pull requests are not blocked by this check
([#171](https://github.com/tkronawitter/speaker-buddy/issues/171)).

The OpenSSF Scorecard workflow (`scorecard.yml`) runs weekly, on changes to `main` and on changes to
branch protection, and publishes the score behind the badge at the top of this page. It is not a
required check.

Private vulnerability reporting is switched on, so a finding can be reported through the
Security tab without a public issue. `SECURITY.md` describes the process and the supported
version.

Re-resolve the components within the ranges in `firmware/main/idf_component.yml` (for example
`lvgl/lvgl` `>=9.6.0,<10`), from an ESP-IDF v6.1.1 shell:

```sh
cd firmware
idf.py update-dependencies
git diff -- dependencies.lock
```

No diff means nothing to do. With a diff, build, run the host tests, check the image, test on the
board, then commit the new `dependencies.lock` and name the new versions in the commit message.
Commit the lock together with the update: CI and the release workflow fail when a build changes
`dependencies.lock` (step "Dependencies unchanged").

`idf.py update-dependencies` does not move the exact pins: ESP-IDF `==6.1.1` and the board
package `waveshare/esp32_s3_touch_amoled_1_8` `==2.0.3`. Look for newer versions on
[components.espressif.com](https://components.espressif.com) and in the
[ESP-IDF releases](https://github.com/espressif/esp-idf/releases). Raising a pin is a change to
`idf_component.yml` with its own board test. A new ESP-IDF version also moves the
`espressif/idf` image tag and digest in `firmware/Dockerfile` and in the workflows `ci.yml`,
`release.yml` and `firmware-components.yml`, the version in `dependencies.lock` and the versions
named in this README. `sh tools/check-idf-pins.sh` names each place that still differs.

### Branch rules

A ruleset protects `main`: no force push, no deletion, changes arrive through a pull request (no
approval required) that is merged by squash only, and the CI checks `laptop`, `laptop-app`,
`firmware-host` and `firmware-build` must pass before a pull request can be merged. The checks
are strict: the pull request branch must be up to date with `main`, so a branch that is behind
has to be updated before it can be merged. Nobody can
push to `main` directly; repository admins can only bypass the rules when merging a pull request.
CI runs on every pull request to `main`, including docs-only ones, so no bypass is needed to
merge. After a merge, CI runs on `main` only for changes under `laptop/`, `firmware/`, `installer/`
or `tools/`, to `ci.yml` itself, `global.json`, `.editorconfig` or `.gitattributes`, and once a week
(see "Dependency updates").

The head branch of a merged pull request is deleted automatically, so only `main` and the
branches of open pull requests exist. The repository wiki is switched off; documentation lives in
this repository.

A second ruleset, `release-tags`, protects every tag named `v*`: it cannot be deleted, moved or
overwritten, and nobody can bypass it. A third ruleset, `release-tag-creation`, lets only
repository admins create a `v*` tag. A wrong tag is fixed with a new tag, not by moving the old
one.

### Protocol

The timer and the laptop program talk in JSON lines over USB serial; see
[docs/protocol.md](docs/protocol.md).

## Code signing policy

The programs in a release, `speaker-buddy-setup-<tag>.exe` and `speaker-buddy.exe`, are not
code-signed yet. Signing them is planned; no certificate has been obtained so far. Until then,
Windows SmartScreen warns about both files. Before you run one, check it against
`SHA256SUMS` (see [Install on the presenting laptop](#install-on-the-presenting-laptop), step 2).
The notes of each release also show how to check with the GitHub CLI that the file was built by
this repository's release workflow from that tag.

### Team roles

| Role | Who |
| --- | --- |
| Committers and reviewers | [The repository owner](https://github.com/tkronawitter). Every change reaches `main` through a pull request on which CI runs (see [Branch rules](#branch-rules)). The owner reviews changes proposed by anyone else before the merge |
| Approvers | [The repository owner](https://github.com/tkronawitter). Every release waits for the owner's approval as required reviewer of the GitHub environment `release` before it is published (see [Releases](#releases)) |

All team members use multi-factor authentication for GitHub.

### What gets signed

Once signing is set up, only files that the release workflow (`.github/workflows/release.yml`)
builds on GitHub-hosted runners from a `v*` tag on a commit of `main` will be signed for a
release, and no file built on a developer machine. `tools/sign.ps1` signs local builds with the
developer's own certificate and is not used for releases.

### Privacy

This program will not transfer any information to other networked systems unless specifically
requested by the user or the person installing or operating it.

The laptop program talks to the timer over the timer's USB serial port and reads the running
PowerPoint. It keeps its settings (not in v0.3.0), logs and rehearsal files in
`%LOCALAPPDATA%\speaker-buddy`. Its own code makes no network connections. The timer firmware does
not use Wi-Fi or Bluetooth; every CI and release build checks the firmware image for radio code.

## License

[MIT](LICENSE)
