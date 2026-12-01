%import textio
%zeropage basicsafe

main {
    ubyte value = 5

    sub start() {
        value++
        crash()
        txt.print("after")
    }

    sub crash() {
        value = value + 10
        %asm {{
            brk
            nop
        }}
        value = 0
    }
}
