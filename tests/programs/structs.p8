%import textio
%zeropage basicsafe

main {
    struct Point {
        word x
        word y
        ubyte colour
        bool visible
    }

    ^^Point gPoint = ^^Point : [100, -200, 7, true]
    ^^Point gOther = ^^Point : []

    sub start() {
        gOther.x = gPoint.x + 1
        gOther.colour = 9
        txt.print_w(gOther.x)
        txt.nl()
        txt.print_ub(gPoint.colour)
    }
}
