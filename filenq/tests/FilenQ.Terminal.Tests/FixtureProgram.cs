// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Terminal.Tests;

/// <summary>
/// The program that a test server runs for a terminal (see <see cref="TerminalServer"/>): a few lines of POSIX shell that read a command per line from the
/// terminal and answer, so that what the terminal does can be told from what the program printed. Nothing of the developer's own shell (startup files,
/// history, prompt) is ever involved.
/// </summary>
internal static class FixtureProgram
{
	/// <summary>
	/// Prints <c>READY TERM=… SIZE=rows cols</c>, then answers one command per line: <c>size</c> (the size of the terminal now), <c>pid</c>, <c>bytes</c> (a fixed
	/// sequence of escape codes and multi-byte characters), <c>flood N</c> (N bytes of <c>x</c>, then <c>FLOODDONE</c>), <c>hex TEXT</c> (what the program received,
	/// as hexadecimal), <c>sleep</c> (prints <c>SLEEPING</c>, then runs a program for ten minutes that Ctrl+C ends, and the program answers <c>INT</c>), <c>exit N</c>;
	/// anything else is answered with <c>GOT</c> and the line.
	/// </summary>
	public const string Default = """
		trap 'printf "INT\n"' INT
		printf 'READY TERM=%s SIZE=%s\n' "$TERM" "$(stty size)"
		while IFS= read -r line; do
			case "$line" in
				size) printf 'SIZE=%s\n' "$(stty size)" ;;
				pid) printf 'PID=%s\n' "$$" ;;
				bytes) printf '\033[1;31mred\033[0m \303\251 \342\202\254 \360\237\231\202\n' ;;
				flood\ *) n=${line#flood }; dd if=/dev/zero bs=65536 count=$((n / 65536)) 2>/dev/null | tr '\000' 'x'; printf '\nFLOODDONE\n' ;;
				hex\ *) printf 'HEX='; printf %s "${line#hex }" | od -An -tx1 | tr -d ' \n'; printf '\n' ;;
				sleep) printf 'SLEEPING\n'; sleep 600 ;;
				exit) exit 0 ;;
				exit\ *) exit "${line#exit }" ;;
				*) printf 'GOT %s\n' "$line" ;;
			esac
		done
		""";

	/// <summary>
	/// Prints <c>READY</c>, does not echo what it receives, and answers each line <c>A B</c> with the numbers A to B, one per line, then <c>END B</c>: a
	/// program whose output can be checked to the byte and in order, whenever the test asks for it. Stays below a million, where <c>seq</c> of some
	/// systems turns to exponent notation. The terminal does not turn a line feed into a carriage return and a line feed (<c>-onlcr</c>): when the output
	/// queue of the terminal of macOS fills up between the two, it was seen to put a second carriage return into a flood of numbered lines (CR CR LF,
	/// twice in 1.5 MB, in about one run in twenty), which is a quirk of that terminal and not of what is tested here.
	/// </summary>
	public const string Numbers = """
		stty -echo -onlcr
		printf 'READY\n'
		while read -r a b; do
			seq "$a" "$b"
			printf 'END %s\n' "$b"
		done
		""";

	/// <summary>
	/// Prints 102,400 bytes of <c>x</c> and then the line <c>THE END</c> at once, does not echo, and waits for input without ever printing again: output that is all there
	/// before anyone listens, and after which nothing comes that could announce it.
	/// </summary>
	public const string PrintsMuchAtOnce = """
		stty -echo -onlcr
		dd if=/dev/zero bs=1024 count=100 2>/dev/null | tr '\000' 'x'
		printf '\nTHE END\n'
		while read -r line; do :; done
		""";

	/// <summary>Prints one line and ends at once, with a failing exit code: a program that is gone before the terminal had time to look at it.</summary>
	public const string PrintsAndExits = """
		printf 'LAST WORDS\n'
		exit 7
		""";
}
