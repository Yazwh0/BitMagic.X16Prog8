%import textio
%import floats
%zeropage basicsafe

main {
    uword total

    sub start() {
        noParams()
        oneByte(5)
        twoBytes(6, 7)
        oneWord(1000)
        oneLong(123456)
        oneFloat(2.5)
        many(1, 2000, 3, 4.5)
        total = withReturn(10)
        total = total + outer(3)
        total = total + other.inOther(4)
        txt.print_uw(total)
        txt.nl()
    }

    sub noParams() {
        total = 1
    }

    sub oneByte(ubyte b) {
        total = total + b
    }

    sub twoBytes(ubyte a, ubyte b) {
        total = total + a + b
    }

    sub oneWord(uword w) {
        total = total + w
    }

    sub oneLong(long l) {
        total = total + lsw(l)
    }

    sub oneFloat(float f) {
        total = total + (f as uword)
    }

    sub many(ubyte a, uword b, ubyte c, float d) {
        total = total + a + b + c + (d as uword)
    }

    sub withReturn(ubyte n) -> uword {
        uword result = n as uword * 3
        return result
    }

    sub outer(ubyte depth) -> uword {
        uword o = middle(depth + 1)
        return o + 1

        sub middle(ubyte d) -> uword {
            uword m = inner(d * 2)
            return m + 1
        }
    }

    sub inner(ubyte x) -> uword {
        uword i = x as uword + 100
        return i
    }
}

other {
    ubyte otherVar = 9

    sub inOther(ubyte v) -> uword {
        otherVar = otherVar + v
        return otherVar
    }
}
