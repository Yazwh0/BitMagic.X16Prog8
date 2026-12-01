using BitMagic.X16Prog8.Memory;

namespace BitMagic.X16Prog8;

/// <summary>One frame of the call stack.</summary>
/// <param name="Pc">where it is: the current instruction for the top frame, the JSR for callers</param>
/// <param name="Subroutine">the subroutine, or null outside the program (the ROM, the BASIC stub)</param>
/// <param name="Line">the statement it's on, or null (a prologue, code without lines)</param>
/// <param name="CpuStackPointer">the CPU stack pointer (low byte) at this frame</param>
public sealed record StackFrame(int Pc, SubroutineInfo? Subroutine, LineRange? Line, int CpuStackPointer)
{
    /// <summary>On a Prog8 line.</summary>
    public bool IsSource => Line is not null;
    /// <summary>On a line of the program's own source (not the library).</summary>
    public bool IsUserSource => Line is { IsLibrary: false };
}

/// <summary>
/// Walks the CPU stack for JSR return addresses. A candidate counts only if the three bytes before
/// it are a JSR that would have called the code the walk is in, so stale words and pushed data are
/// skipped. Prog8 keeps variables at fixed addresses, so a frame needs nothing more than where it is.
/// </summary>
public static class CallStack
{
    private const byte Jsr = 0x20;

    public static IReadOnlyList<StackFrame> Walk(Prog8Program program, IMemoryReader memory, int pc, int cpuStackPointer, int maxFrames = 64)
    {
        var frames = new List<StackFrame>();
        var sub = program.SubroutineAt(pc);
        frames.Add(new StackFrame(pc, sub, program.LineAt(pc), cpuStackPointer & 0xff));

        var s = (cpuStackPointer & 0xff) + 1;
        while (s < 0xff && frames.Count < maxFrames)
        {
            var returnAddress = memory.ReadWord(0x100 + s) + 1;
            var jsr = returnAddress - 3;
            if (IsCallInto(program, memory, jsr, sub, pc))
            {
                pc = jsr;
                sub = program.SubroutineAt(jsr);
                s += 2;
                frames.Add(new StackFrame(jsr, sub, program.LineAt(jsr), s - 1));
                continue;
            }
            s++;
        }

        return frames;
    }

    /// <summary>Whether <paramref name="jsr"/> is a JSR that would have called the code at <paramref name="pc"/>.</summary>
    private static bool IsCallInto(Prog8Program program, IMemoryReader memory, int jsr, SubroutineInfo? callee, int pc)
    {
        if (jsr < 0 || memory.ReadByte(jsr) != Jsr)
            return false;

        var caller = program.SubroutineAt(jsr);
        var target = memory.ReadWord(jsr + 1);

        // a call into the subroutine (from the program, or its entry point, which isn't in one)
        if (callee is not null)
            return callee.Contains(target);

        // in the ROM (eg the KERNAL under txt.print): a call into the ROM, from the program or the ROM
        if (pc >= 0xc000)
            return target >= 0xc000 && (caller is not null || jsr >= 0xc000);

        // somewhere else without a subroutine (eg code the program copied into RAM): a nearby call
        return caller is not null && target <= pc && pc - target < 0x200;
    }
}
