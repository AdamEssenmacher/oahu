"""Uses samples/FirstTerminal in a pseudo-terminal, as a person at a terminal does.

    python3 -I tests/terminal/drive.py <the built FirstTerminal executable>

It starts the app with a terminal of 80 columns and 24 rows, keeps a picture of the screen from what the app writes,
presses keys, and checks what the screen then shows. At the end it checks that the app left the terminal as it found
it. It prints one PASS line, or says what it waited for and shows the screen it had. Linux and macOS only.
"""

import fcntl
import os
import pty
import re
import select
import struct
import subprocess
import sys
import termios
import time

ROWS, COLUMNS = 24, 80
PATIENCE = 30.0

# What the app writes besides text: CSI sequences, OSC strings, and two-character escapes.
SEQUENCE = re.compile(r"\x1b\[([0-9;?<>=]*)([@-~])|\x1b\][^\x07\x1b]*(?:\x07|\x1b\\)|\x1b[@-Z\\^_=>78c]")


class Screen:
    """The characters on the terminal's screen, from the cursor moves and the text written to it."""

    def __init__(self):
        self.cells = [[" "] * COLUMNS for _ in range(ROWS)]
        self.row = self.column = 0
        self.pending = ""
        self.written = ""

    def feed(self, text):
        self.written += text
        text = self.pending + text
        self.pending = ""
        position = 0
        while position < len(text):
            if text[position] == "\x1b":
                match = SEQUENCE.match(text, position)
                if match is None:
                    # A sequence cut by the end of a read, unless it is one this picture does not know.
                    if len(text) - position < 64:
                        self.pending = text[position:]
                        return
                    position += 1
                    continue
                if match.group(2) == "H":
                    row, _, column = match.group(1).partition(";")
                    self.row = min(max(int(row or 1) - 1, 0), ROWS - 1)
                    self.column = min(max(int(column or 1) - 1, 0), COLUMNS - 1)
                elif match.group(2) == "J":
                    self.cells = [[" "] * COLUMNS for _ in range(ROWS)]
                position = match.end()
            elif text[position] == "\r":
                self.column = 0
                position += 1
            elif text[position] == "\n":
                self.row = min(self.row + 1, ROWS - 1)
                position += 1
            elif text[position] < " ":
                position += 1
            else:
                if self.column < COLUMNS:
                    self.cells[self.row][self.column] = text[position]
                    self.column += 1
                position += 1

    def text(self):
        return "\n".join("".join(row).rstrip() for row in self.cells)


class App:
    def __init__(self, command):
        self.master, self.slave = pty.openpty()
        fcntl.ioctl(self.slave, termios.TIOCSWINSZ, struct.pack("HHHH", ROWS, COLUMNS, 0, 0))
        self.before = termios.tcgetattr(self.slave)
        environment = dict(os.environ, TERM="xterm-256color")
        environment.pop("DisableRealDriverIO", None)
        self.process = subprocess.Popen(
            command, stdin=self.slave, stdout=self.slave, stderr=subprocess.PIPE, env=environment, start_new_session=True
        )
        self.screen = Screen()
        self.decoder = __import__("codecs").getincrementaldecoder("utf-8")("replace")

    def read(self, seconds):
        ready, _, _ = select.select([self.master], [], [], seconds)
        if ready:
            try:
                self.screen.feed(self.decoder.decode(os.read(self.master, 65536)))
            except OSError:
                pass

    def wait_for(self, text, absent=None):
        """Waits until the screen shows the text and, if given, no longer shows the other."""
        deadline = time.monotonic() + PATIENCE
        while time.monotonic() < deadline:
            shown = self.screen.text()
            if text in shown and (absent is None or absent not in shown):
                return shown
            if self.process.poll() is not None:
                self.fail(f"The app ended with {self.process.returncode} while the test waited for '{text}'.")
            self.read(0.05)
        self.fail(f"Waited {PATIENCE:.0f} seconds for the screen to show '{text}'.")

    def press(self, keys):
        os.write(self.master, keys.encode())
        # A person's keys arrive apart. An escape followed at once by a letter is that letter with Alt.
        self.read(0.15)

    def fail(self, message):
        if self.process.poll() is None:
            self.process.kill()
        errors = self.process.stderr.read().decode("utf-8", "replace")
        sys.exit(f"FAIL {message}\nThe screen:\n{self.screen.text()}\nStandard error:\n{errors}")

    def end(self):
        deadline = time.monotonic() + PATIENCE
        while self.process.poll() is None and time.monotonic() < deadline:
            self.read(0.05)
        if self.process.poll() is None:
            self.fail("The app did not end after Esc.")
        self.read(0.3)
        if self.process.returncode != 0:
            self.fail(f"The app ended with {self.process.returncode}.")
        # The modes a raw terminal turns off. Other bits, such as the kernel's note of pending input, can differ.
        after = termios.tcgetattr(self.slave)
        for index, mask in (
            (0, termios.ICRNL | termios.IXON),
            (1, termios.OPOST),
            (3, termios.ECHO | termios.ICANON | termios.ISIG | termios.IEXTEN),
        ):
            if after[index] & mask != self.before[index] & mask:
                self.fail(f"The app did not restore the terminal's modes: {self.before[:4]} became {after[:4]}.")
        written = self.screen.written
        for name, on, off in (
            ("the alternate screen", "\x1b[?1049h", "\x1b[?1049l"),
            ("mouse reports", "\x1b[?1003h", "\x1b[?1003l"),
        ):
            if written.rfind(off) < written.rfind(on) or on not in written:
                self.fail(f"The app did not leave {name} as it found it.")


def main():
    app = App(sys.argv[1:])

    # The counter starts at 41, and Enter presses the focused button, Increment.
    app.wait_for("Count: 41")
    app.wait_for("[x] Read the guide")
    app.press("\r")
    app.wait_for("Count: 42")
    app.press("\x1br")
    app.wait_for("Count: 41")

    # Alt+R left the focus on Reset, and Tab moves it to the field. The field drops the leading spaces as they are
    # typed, and Alt+A adds the task.
    app.press("\t")
    for key in "  Write tests":
        app.press(key)
    shown = app.wait_for("Write tests")
    if "  Write tests" in shown:
        app.fail("The field shows the leading spaces that the view model dropped.")
    app.press("\x1ba")
    app.wait_for("[ ] Write tests")

    # From Add, Tab twice reaches the list. Enter on its second row marks it done, and Alt+C removes the rows that
    # are done.
    app.press("\t")
    app.press("\t")
    app.press("\x1b[B")
    app.press("\x1b[B")
    app.press("\r")
    app.wait_for("[x] Press Tab")
    app.press("\x1bc")
    app.wait_for("[ ] Write tests", absent="Read the guide")

    app.press("\x1b")
    app.end()
    print("PASS FirstTerminal: counter, text field and keyed list in a pseudo-terminal")


if __name__ == "__main__":
    main()
