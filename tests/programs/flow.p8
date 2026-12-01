%import textio
%zeropage basicsafe

main {
    ubyte counter
    uword sum

    sub start() {
        ubyte i
        for i in 0 to 4 {
            sum = sum + i
        }
        while counter < 3 {
            counter++
        }
        repeat 2 {
            sum = sum + 1
        }
        if sum > 10 {
            txt.print("big")
        } else {
            txt.print("small")
        }
        when counter {
            1 -> txt.print("one")
            3 -> txt.print("three")
            else -> txt.print("other")
        }
        sum = sum + tiny(2)
        sum = sum + asmDouble(5)
        %asm {{
            inc  p8b_main.p8v_counter
        }}
        %breakpoint
        txt.print_uw(sum)
        txt.nl()
    }

    inline sub tiny(ubyte v) -> ubyte {
        return v + 1
    }

    asmsub asmDouble(ubyte v @A) -> ubyte @A {
        %asm {{
            asl  a
            rts
        }}
    }
}
