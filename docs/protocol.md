# Serial protocol

This is the single definition of the lines exchanged between the timer (ESP32-S3 firmware) and
the laptop program. Both sides implement against this page. The protocol does not depend on the
transport: v0.x uses USB serial, a later Bluetooth LE transport is meant to carry the same lines.

## Who does what

- The timer owns the clock. Touch starts, pauses and resets it: a tap starts it, holding for
  1 second pauses it, holding for 1 second while paused resets it to 0. The laptop never sets `t`.
  It may ask the timer to start a clock that stands untouched at 0 since power-on or since its
  last reset (see "Start"); the timer decides
  whether to obey, and a touch always wins.
- The laptop program reads PowerPoint, evaluates the marks and tells the timer which colour and
  which deviation to show.
- The timer decides overtime itself, from `t` and the talk length `L`, so it keeps working when the
  laptop is gone.

## Framing

- Transport: USB Serial/JTAG of the ESP32-S3 (VID `303A`, PID `1001`), seen as a CDC serial port
  on Windows. The laptop opens the port with DTR and RTS deasserted so the board does not reset.
- One JSON object per line, UTF-8, terminated by `\n`. A receiver also accepts `\r\n`. The laptop
  sends ASCII only.
- The timer discards a partial line, one without its `\n` yet, when no bytes arrive for 500 ms,
  and logs a warning. A laptop program that dies in the middle of a line therefore cannot corrupt
  the first line of the next one. The laptop discards its own partial line each time it opens the
  port.
- The object is flat: every value is a string, an integer, a boolean or `null`. Strings carry no
  escape sequences. This keeps the parser on the timer small.
- A line is at most **128 bytes**, including the terminator.
- Every line carries the protocol version `v`. This page describes `"v":1`.

## Receiver rules

A receiver drops a line, without an error reply and without changing its state, when the line

- is longer than 128 bytes,
- is not well-formed UTF-8 (RFC 3629), field names included,
- is not a valid JSON object,
- contains a nested object or array, or a backslash (an escape sequence in a string),
- repeats a field name,
- has no `v` field or a `v` other than `1`,
- carries the identifying field of more than one line type (`t`, `fw`, `c`, `L`, `state`, `cmd`, `B`),
- matches none of the line types below (a `cmd` line whose value is not the string `start` matches
  none),
- is of a type that the receiver itself sends: the timer drops status and firmware version lines,
  the laptop drops state, talk length, end, start and brightness lines.

Unknown extra fields in an otherwise known line are ignored. Dropping is silent on the wire; each
side may log it locally.

## Timer to laptop

### Status

```json
{"v":1,"t":612,"run":true,"auto":false,"br":80}
```

| Field | Type | Meaning |
| --- | --- | --- |
| `t` | integer, seconds | Elapsed talk time as counted by the timer |
| `run` | boolean | `true` while the clock runs, `false` while paused or reset |
| `auto` | boolean | `true` only while the timer would obey a start line (see "Start"): the clock has not been started, touched or restored since power-on (or since the last reset to 0 or the drop of a restored time), and stands at `t` = 0, stopped. Always sent by firmware that knows the start line. A status line without `auto` comes from firmware that does not know it: the laptop never sends it a start line |
| `br` | integer, percent | Brightness of the timer's display in use, 30 to 100. While the screensaver shows, it still names the set value, not the dimmed one. Always sent by firmware that knows the brightness line. A status line without `br` comes from firmware that does not know it: the laptop never sends it a brightness line |

`auto` is not an identifying field, so a receiver that does not know it ignores it. The laptop
treats an `auto` that is absent, or holds a value of another simple type, as firmware without the
start line; it does not drop the status line for it.

`br` is not an identifying field either, so a receiver that does not know it ignores it. The laptop
treats a `br` that is absent, is not an integer or lies outside 1 to 100 as firmware without the
brightness line; it does not drop the status line for it. A change of `br` alone does not trigger a
status line: the new value arrives with the next one, at most a second later.

Sent on every change of `t`, `run` or `auto`, and at least once per second while `t` stands still (paused
or reset). Of two consecutive lines that both carry `"run":true`, the second has a `t` exactly one
higher than the first, except across a restart of the timer: after a crash, watchdog, software or
USB reset it adds the gap of the restart back (up to 30 s), so `t` can jump. Status lines can also
be skipped for a moment while the display is busy.

The laptop treats `t` = 0 with `run` = `false` as a reset of the timer and starts its evaluation
over. After a reconnect in the middle of a talk two cases differ:

- A first status `t` = 0, `run` = `false`, when the clock had run to at least 60 s and a mark was
  reached, means the time is lost: the laptop sends neutral until the show ends.
- A first status with `t` above 0 and `run` = `false` is a restored time (the timer saves it in
  flash and comes back paused after a power cut): the laptop sends neutral until the clock runs,
  then evaluates again. A reset (`t` = 0, `run` = `false`) in that state starts the evaluation over.

### Firmware version

```json
{"v":1,"fw":"v0.1.0-3-gabc1234"}
```

| Field | Type | Meaning |
| --- | --- | --- |
| `fw` | string | Firmware version from `git describe` at build time, 1 to 31 characters of `0-9 A-Z a-z . _ + -` (ESP-IDF keeps the version in a field of 32 bytes). The timer replaces any other character with `_`, cuts longer versions to 31 characters and sends `unknown` for an empty one. The laptop accepts 1 to 40 of these characters and drops a line whose `fw` does not match |

Sent once at startup, after the first valid laptop line that follows a connect, and every 10 seconds, so a laptop
that has not sent anything yet still learns it. The laptop program logs it next to its own
version.

## Laptop to timer

### State

```json
{"v":1,"c":"#8000A0","d":90}
```

| Field | Type | Meaning |
| --- | --- | --- |
| `c` | string `#RRGGBB` | Background colour to show. The laptop decides the colour, so colours change without reflashing. The timer draws the digits in white or black, whichever contrasts |
| `d` | integer seconds, or `null` | The deviation line under the time; positive means behind plan (shown as `+1:30`), negative ahead (`-0:45`), `null` shows no line |

What `d` holds always matches the colour:

| Colour | `d` |
| --- | --- |
| Green, within the tolerance of the mark | `null` |
| Red, ahead of the last reached mark | `t` minus that mark, negative, updated every second |
| Purple, arrived late at the last reached mark | the lateness on arrival, fixed |
| Purple, the next mark is overdue before its slide comes up | `t` minus that next mark, positive, updated every second |
| Neutral | `null` |

Neutral is black (`#000000`) with no deviation: `{"v":1,"c":"#000000","d":null}`. It is shown
before the first mark is reached (unless that mark is already overdue, which is purple) and when
no slide show runs.

Sent once per second and immediately on every change of `c` or `d`. The line is also the
keepalive: while connected, the laptop sends at least one line per second. With no slide show
running it sends the neutral state. With a show running but no status line from the timer yet (also
right after a reconnect) it repeats the last state, or sends the neutral state if there is none.
While PowerPoint is busy the laptop keeps the last slide show it read and goes on evaluating it
with the timer's current `t`, so colour and deviation still move on. When PowerPoint has not
answered for more than 5 s, the laptop sends the neutral state once per second instead, until
PowerPoint answers again; the show is not ended. So the timer shows its "disconnected" symbol only
when the cable or the laptop program is gone.

### Talk length

```json
{"v":1,"L":2700}
```

| Field | Type | Meaning |
| --- | --- | --- |
| `L` | integer seconds above 0, or `null` | Planned talk length. Once `t > L` the timer shows overtime by itself and keeps it when the laptop disappears. `null` means the length is unknown: the timer clears its `L`. `0` and negative values are dropped |

Overtime display: orange background with black digits, swapping to black with orange digits every
second.

Sent once after the connection is established and again whenever `L` changes. When the length is
unknown, the laptop sends `{"v":1,"L":null}` after connecting and at every slide show start that
leaves `L` unknown. When a show ends, the laptop forgets the length of that show (from the deck or the settings file) and
sends `{"v":1,"L":null}`; a length given with `--length` stays and is not sent again.

### End of slide show

```json
{"v":1,"state":"ended"}
```

Sent once when the PowerPoint slide show ends. The timer keeps its clock running and returns to
the neutral display. The line itself does not clear `L`, so without a start length the laptop
follows it with `{"v":1,"L":null}`: the timer drops the show's length and an orange overtime
display ends with the show, while `t` keeps counting. With `--length` the laptop sends no `L`
line, the timer keeps that length and stays orange past it. After that the laptop keeps sending
the neutral state once per second, so the timer stays connected.

### Start

```json
{"v":1,"cmd":"start"}
```

| Field | Type | Meaning |
| --- | --- | --- |
| `cmd` | string | `start`: start the clock at 00:00. Any other value is dropped |

The laptop sends it only while the last status line says `"t":0,"run":false,"auto":true`, and
only when its own rules say a start is due (a start time of day from the notes or the tray, or,
without a start time or after a missed one (see below), the first slide change away from the first
visible slide of the followed show). Until the status line shows `"run":true` it repeats the line
once per second, until 10 seconds after the start became due.

The timer obeys only while `auto` is `true`. It then starts the clock at 0, counts the start as a
touch (so the clock is saved like any started clock), and shows the marker "auto start" in the top
left corner until the first touch, a restart of the timer or the clock reaching 05:00 (firmware
v0.3.0 and older has no time limit). In every other state it leaves the clock unchanged (the line
still counts as contact, see "Connection loss"): a running or paused clock is not touched, and a
restored clock is never started by the laptop. The timer sends no answer; the next status line
shows the result. A start line that crosses a tap on the wire is harmless: whichever the timer
handles first decides, the other leaves the clock unchanged (a later tap only removes the "auto
start" marker, if it still shows). A restart of the timer before the first touch (crash, watchdog,
software or USB reset) resumes the running clock without the "auto start" marker. A saved time
under 1 second that does not run on (the record written right after the start, before the next
10-second write) is not restored: the clock comes back at 0, unmarked, with `auto` = `true`
(#132).

After a long press that resets the clock to 0, and after a restored time was dropped (no touch
within 3 minutes of start-up), `auto` is `true` again. The laptop guards against a start in the
middle of a talk:

- One start attempt per due event: a start time that becomes due, or the first slide change of a
  show. The slide rule fires only on the first change away from the first visible slide, and never
  in a show that was resumed on another slide.
- No start after the clock already ran: once a status with `"run":true` was seen while a
  presentation was followed (or after it), the laptop sends no start for any presentation, also in
  later shows and under another file name (a Save As in a demo break), until 30 minutes pass
  without a followed show and without a running clock, or the start time in the tray is set or
  cleared. A different deck shown within these 30 minutes is started by a tap. This memory lives in
  the running laptop program; a restart of the program clears it. A paused leftover time (`t` above
  0, `"run":false`) does not count as a run, so it does not block a start after a reset to 0. So a
  board that lost power in a demo break is not started in the middle of the talk, even once `auto`
  is `true` again (after its restored time was dropped or reset, or because it erased its saved
  clock after the show ended): the clock already ran.
- A start time missed by 60 seconds or more (but less than 12 hours), or one that found no timer
  connected for its whole 10-second window, falls back to the slide rule, if the show is still on
  its first visible slide.
- While PowerPoint data is stale (see "State") a slide change does not count; a start time of day
  still applies.

### Brightness

```json
{"v":1,"B":60}
```

| Field | Type | Meaning |
| --- | --- | --- |
| `B` | integer, percent | Brightness of the timer's display, 30 to 100. Any other value is dropped |

The laptop sends it only when the user picks a value in the tray menu, and only while the last
status line carries `br`. It repeats the line once per second until the status line shows the value
in `br`, for at most 5 seconds. A pick that is still open when the connection is lost is dropped.

The timer applies the value at once and saves it 3 seconds after the last change, so it is kept over
a restart and a power cut. A power cut within these 3 seconds brings back the previous value.
Without a valid saved value the timer uses 80 %. The line changes nothing else: the clock, the talk
length, the colour and the deviation stay as they are. It counts as contact like every valid line,
and a new brightness ends the screensaver and restarts its 5 minutes. The timer sends no answer;
the next status line shows the result.

The laptop program does not save the brightness and does not send it after connecting: the value
belongs to the timer.

## Connection loss

The timer treats the link as lost when no valid laptop line arrived for 3 seconds. It keeps
counting from its own `t`, shows white digits on black with a small "disconnected" symbol, and
stays in overtime if `t > L`. Without the laptop it also switches to overtime from 60:00.

The next valid laptop line restores the connected display. The timer first returns to the neutral
state (black, no deviation) and then applies that line, so the old colour and deviation do not come
back by themselves; they return with the next state line. `t` and `L` are kept. A gap shorter than
3 seconds changes nothing.

The timer does not remember a start line it did not receive. The laptop keeps resending once per
second, as long as the 10-second window of that start is open and the status allows it. After the
window it sends no start for that event; a start time that found no timer for its whole window
counts as missed and falls back to the slide rule.

## A typical session

1. The timer is plugged in; it shows its startup screen, then `00:00`, stopped. If it saved a time
   before it lost power, it shows that time instead, paused and marked "restored".
2. The laptop program finds the port and opens it, but sends nothing until the timer has sent a
   valid line (status or firmware version). Then it sends `{"v":1,"L":null}` (or the length from
   `--length`), then the neutral state. The timer sends status lines and its firmware version on
   its own from the start.
3. The speaker taps the timer, or the laptop starts it (see "Start"): status lines now carry
   `"run":true`, and `auto` is `false`.
4. The slide show starts. The laptop reads the marks and the talk length from the notes, sends
   `{"v":1,"L":2700}`, then a state line every second: neutral until the first mark, then green,
   red or purple with `d`.
5. Past `L` the timer blinks orange, whatever colour the laptop sends.
6. The show ends: the laptop sends `{"v":1,"state":"ended"}` and `{"v":1,"L":null}`, then the
   neutral state every second. The timer leaves overtime and keeps counting.

## Versioning

A change that an old receiver would misread gets a new `v`. Receivers drop lines with a version
they do not know, so an old timer and a new laptop program fail safe to the offline display.

Adding a field to a known line, or a new line type, keeps `v` at 1 when an old receiver drops what
it does not know and loses nothing: an old timer drops a `cmd` or `B` line (and counts no contact
for it), an old laptop ignores `auto` and `br`. A new line type is sent only after the receiver
advertised it: for the start line the advertisement is `auto` in the status line, for the brightness
line it is `br`.
