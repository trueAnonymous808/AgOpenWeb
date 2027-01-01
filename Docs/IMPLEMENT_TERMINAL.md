# Implement terminals on a serial cable: section control and speed

AgOpenWeb can switch the sections of an implement through the implement's own terminal in the cab (a fertiliser spreader's,
for example), and give that terminal the GPS speed. The two talk over an ordinary RS232 cable. It works the same on Windows,
on Linux and on AgOpenOS.

**Nothing here was tried on a real implement by us.** It was tested with a program that plays the terminal. What others
have seen working is marked below, and in the list in AgOpenWeb.

| Terminal | Protocol | Seen working |
|---|---|---|
| Rauch QUANTRON-A | TUVR | by others, in a [video](https://www.youtube.com/shorts/zL7RpgMYk8s) |
| Rauch QUANTRON-E2 | TUVR | not yet; its manual lists TUVR for section control and GPS speed with a terminal of another maker |
| Kuhn QUANTRON-A, QUANTRON-E2 | TUVR | not yet |
| Väderstad ControlStation (Rapid) | TUVR | not yet |

## What you need

- A USB to RS232 adapter with a DB9 plug (real RS232 levels, not a 3.3 V or 5 V "TTL" one). An isolated one is the safer
  choice: the terminal and the tablet hang on the same tractor's ground over two ways.
- A cable with three wires to the terminal. For a QUANTRON's round 8-pin socket:

| Terminal, round socket | Adapter, DB9 |
|---|---|
| 8 (TXD) | 2 (RXD) |
| 7 (RXD) | 3 (TXD) |
| 3 (GND) | 5 (GND) |
| **2 (+12 V)** | **leave it unconnected, and insulate it** |

Connect nothing else. Check the pin numbers in your terminal's own manual, and with a meter, before you plug the adapter in:
+12 V on the wrong pin destroys it.

## At the implement's terminal

On a QUANTRON: in **System/Test > data transfer** tick **TUVR** and **GPS km/h**. The names may differ a little between
versions.

## In AgOpenWeb

1. Give the implement as many sections as the terminal has, with the same widths.
2. Open **AgIO > COM ports**.
3. In the line **Implement terminal** choose the terminal by its maker and name, then the adapter's port, and switch the line on.
4. The dot at the line turns green when the terminal answers. Yellow: the port is open and nothing answers. Red: the port is
   not there.

The port is used for nothing else, and nothing is sent to a port you did not choose. Until the terminal answers it is only
asked whether it is there. After the cable was pulled, the connection comes back by itself.

## In the field

- **The implement may open by itself.** On a QUANTRON-E2 spreading begins once you have pressed Start/Stop at the terminal; from
  then on its slides open and shut by the position in the field, without a warning. Keep people away from it.
- Under the section buttons a row with the terminal's name shows which sections it says are open. The map paints those.
- A section that you shut at the terminal goes off in AgOpenWeb too. Open it at the terminal again and it comes back as it
  was, if the terminal says so; if it does not come back, tap its button in AgOpenWeb. Stop and Start at the terminal do the
  same with all sections.
- When the terminal stops answering, AgOpenWeb says so, the row turns red and the map paints nothing until it answers
  again. To work without the terminal, switch its line off under COM ports.
- AgOpenWeb tells you when the terminal has another number of sections than your implement.
- All sections are switched off when the connection starts, when you close the field, when the GPS is lost and when
  AgOpenWeb is closed. Without a GPS speed the terminal is told that the speed is not valid.

AgOpenWeb cannot switch anything off once the cable is pulled, the computer loses its power or the program crashes. What the
implement does then is up to its terminal. **Find that out with an empty hopper**, and keep the terminal within reach.

## First trial, with an empty hopper

1. Park with the implement's drive off and nobody near it.
2. Connect, switch the line on and wait until its dot is green.
3. Switch each section on and off by its button in AgOpenWeb. Watch the terminal and the row under the buttons.
4. Shut a section at the terminal. Its button in AgOpenWeb has to go off.
5. Drive a little and compare the speed on the terminal with the speed on the screen.
6. Pull the cable with sections open and see what the implement does.
7. Only then try it with fertiliser or seed.

On a bench without GPS the simulator does for steps 2 to 4 and 6: it switches the implement and gives it the speed like a real
drive. Switch the line off under COM ports before you play with the simulator at any other time.

The rate is set at the terminal as before: AgOpenWeb does not change it.

## What a spreader needs to know

- **Where it switches at the headland.** A QUANTRON reckons two distances from the field's edge for the fertiliser in it
  (Fertiliser settings > GPS Control Info: distance on, distance off) and expects you to enter them at the GPS terminal.
  AgOpenWeb has no place for them yet: it switches by the implement's position and the look-ahead times in the implement's
  settings. Check at the headland where it really opens and shuts.
- **Its sections are steps of its width**, from the outside in on each side. It may not be able to shut one in the middle alone.
  The row under the section buttons and the map show what it says it has open.

## When it does not work

| What you see | What to look at |
|---|---|
| The dot stays yellow | Another port; another terminal chosen; TXD and RXD swapped; the two ticks; the terminal is off |
| "The implement keeps section … shut" | Start at the terminal; section control not allowed there |
| The port is missing from the list | The adapter's driver (Windows); unplug the adapter and plug it in again |
| The wrong device after a restart | Two USB adapters can swap their names: choose the port again |
