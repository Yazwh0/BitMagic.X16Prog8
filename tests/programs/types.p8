%import textio
%import floats
%zeropage basicsafe

main {
    struct Point {
        word x
        word y
        ubyte colour
        bool visible
    }

    bool gBool = true
    ubyte gUbyte = 200
    byte gByte = -100
    uword gUword = 60000
    word gWord = -30000
    long gLong = -2000000000
    float gFloat = 3.25
    str gStr = "hello"
    str gIso = iso:"Iso Text"
    ubyte[5] gBytes = [1, 2, 3, 4, 5]
    uword[4] gWords = [1000, 2000, 3000, 4000]
    uword[4] @nosplit gWordsNoSplit = [1111, 2222, 3333, 4444]
    float[3] gFloats = [1.5, -2.25, 100.0]
    byte[3] gSigned
    ubyte @zp gZp = 42
    ubyte gBss
    uword gBssWord
    const ubyte LIMIT = 10
    ^^Point gPoint = ^^Point : [100, -200, 7, true]
    ^^ubyte gBytePtr

    sub start() {
        ubyte lUbyte = 7
        word lWord = -1234
        float lFloat = -0.5
        str lStr = "local"
        gBss = 99
        gBssWord = $1234
        gBytePtr = &gBytes[2]
        gSigned[1] = -5
        gBool = not gBool
        gByte--
        gUword++
        gLong++
        gFloat = gFloat + 1
        gZp++
        gPoint.x = gPoint.x + 1
        lUbyte = lUbyte + gBytePtr^^
        txt.print_ub(lUbyte)
        txt.nl()
        floats.print(gFloat)
        txt.nl()
        lWord = lWord + gWord
        txt.print_w(lWord)
        txt.nl()
        lFloat = lFloat * gFloats[1]
        floats.print(lFloat)
        txt.nl()
        txt.print(lStr)
        txt.print(gStr)
        txt.print(gIso)
        txt.nl()
        gUbyte++
        gWords[2] = gWords[2] + 1
        gWordsNoSplit[1] = gWordsNoSplit[1] + 1
        txt.print_uw(gWords[2])
        txt.print_b(gSigned[1] + gByte)
        txt.print_uw(gUword + gZp + LIMIT)
        txt.print_l(gLong)
        if gBool txt.print("yes")
        txt.print_w(gPoint.x + gPoint.y)
        txt.nl()
        %breakpoint
        txt.print("done")
    }
}
