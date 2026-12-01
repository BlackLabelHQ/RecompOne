using RecompOne.Recompiler.Analysis;
using RecompOne.Recompiler.Disasm;

namespace RecompOne.Recompiler.CodeGen;

public sealed class FunctionContext
{
    public bool Precise;
    public uint FuncStart;
    public uint FuncEnd;
    public Dictionary<uint, string> KnownFunctions = [];
    public HashSet<uint> Labels = [];
    public HashSet<uint> BackEdges = []; //fpr irq
    public bool Debug;
    public bool AddressComments;
    public bool DisasmComments;
    public Dictionary<uint, JumpTable> JumpTablesByJr = [];
    public HashSet<uint> RaReturnJrs = [];
    public HashSet<uint> LinkReturns = [];
    public MipsInstruction[] AllInstructions = [];
    public Dictionary<uint, uint> Relocations = [];
    public RegisterFlow Flow = null!;

    private const int CommentColumn = 64;

    public string Trail(MipsInstruction i, string line)
    {
        if (!AddressComments && !DisasmComments) return line;
        var body = DisasmComments ? $"/* 0x{i.Vram:X8}  {i.Disassemble()} */" : $"/* 0x{i.Vram:X8} */";
        return (line.Length < CommentColumn ? line.PadRight(CommentColumn) : line + "  ") + body;
    }

    public uint SkipNopPadding(uint addr) //faltrought can end up in padding
    {
        if (AllInstructions.Length == 0) return addr;
        var baseAddr = AllInstructions[0].Vram;
        if (addr < baseAddr) return addr;

        var i = (int)((addr - baseAddr) / 4);
        while (i >= 0 && i < AllInstructions.Length && AllInstructions[i].IsNop)
        {
            addr += 4;
            i++;
        }

        return addr;
    }
}