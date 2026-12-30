%import textio
%import floats
%zeropage basicsafe

; struct variables, which need Prog8 14

main {
    struct Node {
        ubyte id
        word value
        bool on
        float f
        ^^Node next
    }

    Node gNode
    Node my_node        ; its name has a _ in it, as the assembler's has between scopes
    Node[3] gNodes
    shapes.Dot gDot = [3, 4]
    ^^Node gPtr = ^^Node : [1, 2, true, 1.5, 0]
    ^^Node gEmpty = ^^Node : []

    sub start() {
        Node local
        gNode.id = 7
        gNode.value = -1234
        gNode.on = true
        gNode.f = 2.5
        gNode.next = &&my_node
        my_node.id = 8
        local.id = 9
        gNodes[1].id = 10
        gPtr.id++
        gEmpty.id = 6
        gDot.x++
        shapes.go_now()
        plain.go()
        txt.print_ub(gNode.id)
        txt.print_ub(local.id)
        txt.print_ub(my_node.id)
    }
}

shapes {
    struct Dot {
        ubyte x
        ubyte y
    }

    Dot spot

    sub go_now() {
        Dot spot
        spot.y = 12
        shapes.spot.y = 11
        inner()
        txt.print_ub(spot.y)

        sub inner() {
            main.Node deep
            deep.id = 13
            txt.print_ub(deep.id)
        }
    }
}

plain {
    %option no_symbol_prefixing

    struct Pair {
        ubyte a
        ubyte b
    }

    Pair both = [5, 6]
    ^^Pair other = ^^Pair : [1, 2]

    sub go() {
        Pair mine
        mine.a = both.a
        other.a = mine.a
        txt.print_ub(other.a)
    }
}
