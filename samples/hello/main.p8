; Hello from Prog8 on the Commander X16.
; Set a breakpoint on a line (click left of its number) and press F5.
%import textio
%zeropage basicsafe

main {
    struct Point {
        word x
        word y
    }

    ^^Point corner = ^^Point : [3, 4]
    uword[4] squares
    uword total

    sub start() {
        ubyte i
        for i in 0 to 3 {
            squares[i] = square(i)
            total += squares[i]
        }

        txt.print("hello from prog8\n")
        txt.print("total ")
        txt.print_uw(total)
        txt.nl()
        txt.print_w(corner.x + corner.y)
        txt.nl()
    }

    sub square(ubyte n) -> uword {
        uword result = n as uword * n
        return result
    }
}
