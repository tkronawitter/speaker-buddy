# Serial protocol

This is the single definition of the lines exchanged between the timer (ESP32-S3 firmware) and
the laptop program. Both sides implement against this page. The protocol does not depend on the
transport: v0.x uses USB serial, a later Bluetooth LE transport is meant to carry the same lines.

## Who does what

- The timer owns the clock. Only touch starts, pauses and resets it: a tap starts it, holding for
  1 second pauses it, holding for 1 second while paused resets it to 0. The laptop never sets `t`.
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
- carries the identifying field of more than one line type (`t`, `fw`, `c`, `L`, `state`),
- matches none of the line types below,
- is of a type that the receiver itself sends: the timer drops status and firmware version lines,
  the laptop drops state, talk length and end lines.

Unknown extra fields in an otherwise known line are ignored. Dropping is silent on the wire; each
side may log it locally.

## Timer to laptop

### Status

```json
{"v":1,"t":612,"run":true}
```

| Field | Type | Meaning |
| --- | --- | --- |
| `t` | integer, seconds | Elapsed talk time as counted by the timer |
| `run` | boolean | `true` while the clock runs, `false` while paused or reset |

Sent on every change of `t` or `run`, and at least once per second while `t` stands still (paused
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
leaves `L` unknown. When a show ends, the laptop forgets the length taken from that deck and
sends `{"v":1,"L":null}`; a length given with `--length` stays and is not sent again.

### End of slide show

```json
{"v":1,"state":"ended"}
```

Sent once when the PowerPoint slide show ends. The timer keeps its clock running and returns to
the neutral display. The line itself does not clear `L`, so without a start length the laptop
follows it with `{"v":1,"L":null}`: the timer drops the deck's length and an orange overtime
display ends with the show, while `t` keeps counting. With `--length` the laptop sends no `L`
line, the timer keeps that length and stays orange past it. After that the laptop keeps sending
the neutral state once per second, so the timer stays connected.

## Connection loss

The timer treats the link as lost when no valid laptop line arrived for 3 seconds. It keeps
counting from its own `t`, shows white digits on black with a small "disconnected" symbol, and
stays in overtime if `t > L`. Without the laptop it also switches to overtime from 60:00.

The next valid laptop line restores the connected display. The timer first returns to the neutral
state (black, no deviation) and then applies that line, so the old colour and deviation do not come
back by themselves; they return with the next state line. `t` and `L` are kept. A gap shorter than
3 seconds changes nothing.

## A typical session

1. The timer is plugged in; it shows its startup screen, then `00:00`, stopped. If it saved a time
   before it lost power, it shows that time instead, paused and marked "restored".
2. The laptop program finds the port and opens it, but sends nothing until the timer has sent a
   valid line (status or firmware version). Then it sends `{"v":1,"L":null}` (or the length from
   `--length`), then the neutral state. The timer sends status lines and its firmware version on
   its own from the start.
3. The speaker taps the timer: status lines now carry `"run":true`.
4. The slide show starts. The laptop reads the marks and the talk length from the notes, sends
   `{"v":1,"L":2700}`, then a state line every second: neutral until the first mark, then green,
   red or purple with `d`.
5. Past `L` the timer blinks orange, whatever colour the laptop sends.
6. The show ends: the laptop sends `{"v":1,"state":"ended"}` and `{"v":1,"L":null}`, then the
   neutral state every second. The timer leaves overtime and keeps counting.

## Versioning

A change that an old receiver would misread gets a new `v`. Receivers drop lines with a version
they do not know, so an old timer and a new laptop program fail safe to the offline display.
