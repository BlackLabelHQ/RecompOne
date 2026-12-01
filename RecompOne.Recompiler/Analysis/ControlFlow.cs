using RecompOne.Recompiler.CodeGen;
using RecompOne.Recompiler.Disasm;

namespace RecompOne.Recompiler.Analysis;

public enum ControlKind
{
    None,
    Never,
    Branch,
    Always,
    LinkBranch,
    Call,
    Jump,
    Return,
    ReturnSwitch,
    Table,
    IndirectJump,
    IndirectCall
}

public readonly record struct Control(ControlKind Kind, uint Target, bool InFunction)
{
    public bool Calls => Kind switch
    {
        ControlKind.Call or ControlKind.IndirectCall => true,
        ControlKind.IndirectJump or ControlKind.Table => true,
        ControlKind.Branch or ControlKind.Always or ControlKind.LinkBranch or ControlKind.Jump => !InFunction,
        _ => false
    };
    
    public bool Continues => Kind is ControlKind.Call or ControlKind.IndirectCall or ControlKind.LinkBranch;
}

public static class ControlFlow
{
    public static Control Classify(MipsInstruction ctrl, FunctionContext ctx)
    {
        var op = ctrl.Word >> 26;
        var fn = ctrl.Word & 0x3F;
        int rs = ctrl.Rs, rt = ctrl.Rt;
        
        Control Direct(ControlKind kind, uint target) => new(kind, target, target >= ctx.FuncStart && target < ctx.FuncEnd);
        
        if (op is 4 or 5 or 6 or 7)
        {
            if (op == 4 && rs == rt) return Direct(ControlKind.Always, ctrl.BranchTarget);
            if (op == 5 && rs == rt) return new Control(ControlKind.Never, 0, false);
            return Direct(ControlKind.Branch, ctrl.BranchTarget);
        }
        
        if (op == 1)
            return Direct((uint)rt is 0x10 or 0x11 ? ControlKind.LinkBranch : ControlKind.Branch, ctrl.BranchTarget);
        
        if (op == 3) return Direct(ControlKind.Call, ctrl.JumpTarget);
        if (op == 2) return Direct(ControlKind.Jump, ctrl.JumpTarget);
        
        if (op == 0 && fn == 8)
        {
            var raReturn = rs == 31 || ctx.RaReturnJrs.Contains(ctrl.Vram);
            if (raReturn) return new Control(ctx.LinkReturns.Count == 0 ? ControlKind.Return : ControlKind.ReturnSwitch, 0, true);
            if (ctx.JumpTablesByJr.ContainsKey(ctrl.Vram)) return new Control(ControlKind.Table, 0, true);
            return new Control(ControlKind.IndirectJump, 0, false);
        }
        
        if (op == 0 && fn == 9) return new Control(ControlKind.IndirectCall, 0, false);
        if (op == 18 && ((ctrl.Word >> 21) & 0x1F) == 8) return Direct(ControlKind.Branch, ctrl.BranchTarget);
        
        return new Control(ControlKind.None, 0, false);
    }
    
    public static (ulong Use, ulong Def) Effects(MipsInstruction ctrl, Control control)
    {
        var op = ctrl.Word >> 26;
        int rs = ctrl.Rs, rt = ctrl.Rt, rd = ctrl.Rd;
        var ra = Registers.Bit(31);
        
        return control.Kind switch
        {
            ControlKind.Branch when op is 4 or 5 => (Registers.Bit(rs) | Registers.Bit(rt), 0),
            ControlKind.Branch when op == 18 => (0, 0),
            ControlKind.Branch => (Registers.Bit(rs), 0),
            ControlKind.LinkBranch => (Registers.Bit(rs), ra),
            ControlKind.Call => (0, ra),
            ControlKind.ReturnSwitch or ControlKind.Table or ControlKind.IndirectJump =>
                (Registers.Bit(rs), 0),
            ControlKind.IndirectCall => (Registers.Bit(rs), Registers.Bit(rd)),
            _ => (0, 0)
        };
    }
    
    public static bool IsSystemCall(MipsInstruction i) => i.Word >> 26 == 0 && (i.Word & 0x3F) is 12 or 13;
    
    public static (ulong Use, ulong Def) Effects(MipsInstruction i)
    {
        var op = i.Word >> 26;
        var fn = i.Word & 0x3F;
        int rs = i.Rs, rt = i.Rt, rd = i.Rd;
        ulong S = Registers.Bit(rs), T = Registers.Bit(rt), D = Registers.Bit(rd);
        ulong hi = Registers.Bit(Registers.Hi), lo = Registers.Bit(Registers.Lo);
        
        if (op == 0)
            return (int)fn switch
            {
                0 or 2 or 3 => (T, D),
                4 or 6 or 7 => (S | T, D),
                16 => (hi, D),
                17 => (S, hi),
                18 => (lo, D),
                19 => (S, lo),
                24 or 25 or 26 or 27 => (S | T, hi | lo),
                >= 32 and <= 43 => (S | T, D),
                _ => (0, 0)
            };
        
        if (op == 16)
        {
            var sub = (i.Word >> 21) & 0x1F;
            return sub switch { 0 => (0, T), 4 => (T, 0), _ => (0, 0) };
        }
        
        if (op == 18)
        {
            if (((i.Word >> 25) & 1) == 1) return (0, 0);
            var sub = (i.Word >> 21) & 0x1F;
            return sub switch { 0 or 2 => (0, T), 4 or 6 => (T, 0), _ => (0, 0) };
        }
        
        return (int)op switch
        {
            >= 8 and <= 14 => (S, T),
            15 => (0, T),
            34 or 38 => (S | T, T),
            >= 32 and <= 37 => (S, T),
            40 or 41 or 42 or 43 or 46 => (S | T, 0),
            50 or 58 => (S, 0),
            _ => (0, 0)
        };
    }
}
