using System.Text;
using RecompOne.Recompiler.Analysis;
using RecompOne.Recompiler.Disasm;

namespace RecompOne.Recompiler.CodeGen;

public static class InstructionEmitter
{
    private static string R(int r) => Registers.Local(r);
    
    private static string Addr(int rs, short imm, bool moved = false, uint reloc = 0)
    {
        if (moved) return $"0x{reloc:X8}u";
        if (rs == 0) return $"0x{(uint)(int)imm:X8}u";
        if (imm == 0) return R(rs);
        if (imm > 0) return $"({R(rs)} + 0x{(uint)imm:X}u)";
        return $"({R(rs)} - 0x{unchecked((uint)-(int)imm):X}u)";
    }

    private static string Cop0Read(int rd)
    {
        return rd switch
        {
            8 => "c.BadVAddr",
            12 => "c.SR",
            13 => "c.Cause",
            14 => "c.EPC",
            15 => "c.PRId",
            _ => $"0u /* COP0[{rd}] */"
        };
    }

    private static string Cop0Write(int rd, string val)
    {
        return rd switch
        {
            8 => $"c.BadVAddr = {val};",
            12 => $"c.SR = {val};",
            13 => $"c.Cause = {val};",
            14 => $"c.EPC = {val};",
            15 => $"c.PRId = {val};",
            _ => $"/* MTC0 r{rd} ignored */"
        };
    }

    public static string EmitSingle(MipsInstruction i, Dictionary<uint, uint>? relocations = null, bool precise = false)
    {
        string Operands(string body, int rs, int rt)
        {
            body = body.Replace("_s", R(rs)).Replace("_t", R(rt));
            return body.Contains("var _r") ? $"{{ {body} }}" : body;
        }

        var projection = precise ? "RecompOne.Runtime.Hle.NativeProjection" : "RecompOne.Runtime.Gte";
        uint reloc = 0;
        var moved = relocations != null && relocations.TryGetValue(i.Vram, out reloc);

        var op = i.Word >> 26;
        var fn = i.Word & 0x3F;
        int rs = i.Rs, rt = i.Rt, rd = i.Rd, sa = i.Sa;
        var imm = i.ImmS;
        var immU = i.ImmU;
        string RS = R(rs), RT = R(rt), RD = R(rd);

        if (op == 0) //SPECIAL handling
            return (int)fn switch
            {
                0 => rd == 0 ? "" : sa == 0
                    ? $"{RD} = {RT};"
                    : $"{RD} = {RT} << {sa};",
                2 => rd == 0 ? "" : $"{RD} = {RT} >> {sa};",
                3 => rd == 0 ? "" : $"{RD} = (uint)((int){RT} >> {sa});",
                4 => rd == 0 ? "" : Operands($"{RD} = _t << (int)(_s & 31u);", rs, rt),
                6 => rd == 0 ? "" : Operands($"{RD} = _t >> (int)(_s & 31u);", rs, rt),
                7 => rd == 0 ? "" : Operands($"{RD} = (uint)((int)_t >> (int)(_s & 31u));", rs, rt),
                8 => "",
                9 => "",
                12 => "Bios.Syscall(c, m);",
                13 => "Bios.Break(c, m);",
                16 => rd == 0 ? "" : $"{RD} = rHI;",
                17 => $"rHI = {RS};",
                18 => rd == 0 ? "" : $"{RD} = rLO;",
                19 => $"rLO = {RS};",
                24 => Operands($"var _r = (long)(int)_s * (int)_t; rLO = (uint)_r; rHI = (uint)(_r >> 32);", rs, rt), //MULT handling
                25 => Operands($"var _r = (ulong)_s * _t; rLO = (uint)_r; rHI = (uint)(_r >> 32);", rs, rt), //MULTU handling
                26 => rt == 0 //DIV handling
                    ? Operands("rHI = _s; rLO = (int)_s < 0 ? 1u : 0xFFFFFFFFu;", rs, rt)
                    : Operands($"if (_t != 0u) {{ if ((int)_s == int.MinValue && (int)_t == -1) {{ rLO = 0x80000000u; rHI = 0u; }} else {{ rLO = (uint)((int)_s / (int)_t); rHI = (uint)((int)_s % (int)_t); }} }} else {{ rHI = _s; rLO = (int)_s < 0 ? 1u : 0xFFFFFFFFu; }}", rs, rt),
                27 => rt == 0 //DIVU handling
                    ? Operands("rHI = _s; rLO = 0xFFFFFFFFu;", rs, rt)
                    : Operands($"if (_t != 0u) {{ rLO = _s / _t; rHI = _s % _t; }} else {{ rHI = _s; rLO = 0xFFFFFFFFu; }}", rs, rt),
                32 or 33 => rd == 0 ? "" : rt == 0 //ADD/ADDU handling
                    ? $"{RD} = {RS};"
                    : rs == 0
                        ? $"{RD} = {RT};"
                        : Operands($"{RD} = _s + _t;", rs, rt),
                34 or 35 => rd == 0 ? "" : Operands($"{RD} = _s - _t;", rs, rt), //SUB/SUBU handling
                36 => rd == 0 ? "" : Operands($"{RD} = _s & _t;", rs, rt), //AND handling
                37 => rd == 0 ? "" : rs == 0 //OR handling
                    ? $"{RD} = {RT};"
                    : rt == 0
                        ? $"{RD} = {RS};"
                        : Operands($"{RD} = _s | _t;", rs, rt),
                38 => rd == 0 ? "" : Operands($"{RD} = _s ^ _t;", rs, rt), //XOR handling
                39 => rd == 0 ? "" : Operands($"{RD} = ~(_s | _t);", rs, rt), //NOR handling
                42 => rd == 0 ? "" : Operands($"{RD} = (int)_s < (int)_t ? 1u : 0u;", rs, rt), //SLT handling
                43 => rd == 0 ? "" : Operands($"{RD} = _s < _t ? 1u : 0u;", rs, rt), //SLTU handling
                _ => UnknownInstr(i, $"SPECIAL fn=0x{fn:X2}")
            };

        if (op == 1) return ""; //handled in emitdelayslot

        if (op == 16) //cop0
        {
            var cop0rs = (i.Word >> 21) & 0x1F;
            if (cop0rs == 0) return rt == 0 ? "" : $"{RT} = {Cop0Read(rd)};";
            if (cop0rs == 4) return Cop0Write(rd, RT);
            if (cop0rs == 16 && fn == 16) return "c.SR = (c.SR & ~0xFu) | ((c.SR >> 2) & 0xFu);";
            return $"/* COP0 rs={cop0rs} */";
        }

        if (op == 18) //gte
        {
            var cop2rs = (i.Word >> 21) & 0x1F;
            if (cop2rs == 8) return "";
            if (((i.Word >> 25) & 1) == 1)
            {
                var cmd = i.Word;
                var sf = (cmd & (1u << 19)) != 0 ? "12" : "0";
                var lm = (cmd & (1u << 10)) != 0 ? "true" : "false";
                return (cmd & 0x3F) switch
                {
                    0x01 => $"{projection}.Rtps({sf}, {lm});",
                    0x06 => "RecompOne.Runtime.Gte.Nclip();",
                    0x0C => $"RecompOne.Runtime.Gte.Cross({sf}, {lm});",
                    0x10 => $"RecompOne.Runtime.Gte.Dpcs({sf}, {lm});",
                    0x11 => $"RecompOne.Runtime.Gte.Intpl({sf}, {lm});",
                    0x12 =>
                        $"RecompOne.Runtime.Gte.MvmvaOp({sf}, {lm}, {(cmd >> 17) & 3}, {(cmd >> 15) & 3}, {(cmd >> 13) & 3});",
                    0x13 => $"RecompOne.Runtime.Gte.NcdsOp({sf}, {lm});",
                    0x14 => $"RecompOne.Runtime.Gte.Cdp({sf}, {lm});",
                    0x16 => $"RecompOne.Runtime.Gte.NcdtOp({sf}, {lm});",
                    0x1B => $"RecompOne.Runtime.Gte.NccsOp({sf}, {lm});",
                    0x1C => $"RecompOne.Runtime.Gte.Cc({sf}, {lm});",
                    0x1E => $"RecompOne.Runtime.Gte.NcsOp({sf}, {lm});",
                    0x20 => $"RecompOne.Runtime.Gte.NctOp({sf}, {lm});",
                    0x28 => $"RecompOne.Runtime.Gte.Sqr({sf}, {lm});",
                    0x29 => $"RecompOne.Runtime.Gte.Dcpl({sf}, {lm});",
                    0x2A => $"RecompOne.Runtime.Gte.Dpct({sf}, {lm});",
                    0x2D => "RecompOne.Runtime.Gte.Avsz3();",
                    0x2E => "RecompOne.Runtime.Gte.Avsz4();",
                    0x30 => $"{projection}.Rtpt({sf}, {lm});",
                    0x3D => $"RecompOne.Runtime.Gte.Gpf({sf}, {lm});",
                    0x3E => $"RecompOne.Runtime.Gte.Gpl({sf}, {lm});",
                    0x3F => $"RecompOne.Runtime.Gte.NcctOp({sf}, {lm});",
                    _ => $"RecompOne.Runtime.Gte.Execute(0x{cmd:X8}u);"
                };
            }

            return cop2rs switch
            {
                0 => rt == 0 ? "" : $"{RT} = RecompOne.Runtime.Gte.Read({rd});",
                2 => rt == 0 ? "" : $"{RT} = RecompOne.Runtime.Gte.ReadControl({rd});",
                4 => $"RecompOne.Runtime.Gte.Write({rd}, {RT});",
                6 => rd <= 7 ? $"RecompOne.Runtime.Gte.WriteControl({rd}, {RT}, 0x{i.Vram:X8}u);" : $"RecompOne.Runtime.Gte.WriteControl({rd}, {RT});",
                _ => $"/* COP2 rs={cop2rs} */"
            };
        }

        if (op is 2 or 3 or 4 or 5 or 6 or 7)
            return ""; //the jumps and branches are handled in EmitWithDelaySlot to process with the delayslot

        return (int)op switch
        {
            8 or 9 => rt == 0 ? "" : //ADDI/ADDIU handling
                moved ? $"{RT} = 0x{reloc:X8}u;" :
                rs == 0 ? $"{RT} = 0x{unchecked((uint)(int)imm):X8}u;" :
                imm >= 0
                    ? $"{RT} = {RS} + 0x{(uint)imm:X}u;"
                    : $"{RT} = {RS} - 0x{unchecked((uint)-(int)imm):X}u;",
            10 => rt == 0 ? "" : $"{RT} = (int){RS} < {(int)imm} ? 1u : 0u;", //SLTI handling
            11 => rt == 0 ? "" : $"{RT} = {RS} < 0x{(uint)(int)imm:X8}u ? 1u : 0u;", //SLTIU handling
            12 => rt == 0 ? "" : $"{RT} = {RS} & 0x{immU:X4}u;", //ANDI handling
            13 => rt == 0 ? "" : //ORI handling
                moved ? $"{RT} = 0x{reloc:X8}u;" :
                immU == 0 ? $"{RT} = {RS};" :
                $"{RT} = {RS} | 0x{immU:X4}u;",
            14 => rt == 0 ? "" : $"{RT} = {RS} ^ 0x{immU:X4}u;", //XORI handling
            15 => rt == 0 ? "" : $"{RT} = 0x{(uint)immU << 16:X8}u;", //LUI handling
            32 => rt == 0 ? "" : $"{RT} = (uint)(sbyte)mem.ReadU8({Addr(rs, imm, moved, reloc)});", //LB handling
            33 => rt == 0 ? "" : $"{RT} = (uint)(short)mem.ReadU16({Addr(rs, imm, moved, reloc)});", //LH handling
            34 => rt == 0 ? "" : $"{RT} = mem.ReadWordLeft({RT}, {Addr(rs, imm, moved, reloc)});", //LWL handling
            35 => rt == 0 ? "" : $"{RT} = mem.ReadU32({Addr(rs, imm, moved, reloc)});", //LW handling
            36 => rt == 0 ? "" : $"{RT} = mem.ReadU8({Addr(rs, imm, moved, reloc)});", //LBU handling
            37 => rt == 0 ? "" : $"{RT} = mem.ReadU16({Addr(rs, imm, moved, reloc)});", //LHU handling
            38 => rt == 0 ? "" : $"{RT} = mem.ReadWordRight({RT}, {Addr(rs, imm, moved, reloc)});", //LWR handling
            40 => $"mem.WriteU8({Addr(rs, imm, moved, reloc)}, (byte){RT});", //SB handling
            41 => $"mem.WriteU16({Addr(rs, imm, moved, reloc)}, (ushort){RT});", //SH handling
            42 => $"mem.WriteWordLeft({Addr(rs, imm, moved, reloc)}, {RT});", //SWL handling
            43 => $"mem.WriteU32({Addr(rs, imm, moved, reloc)}, {RT});", //SW handling
            46 => $"mem.WriteWordRight({Addr(rs, imm, moved, reloc)}, {RT});", //SWR handling
            50 => //LWC2 handling
                $"{{ var _lw = mem.ReadU32({Addr(rs, imm, moved, reloc)}); RecompOne.Runtime.Gte.Write({rt}, _lw); }}",
            58 when precise && rt is >= 12 and <= 14 => //SWC2 (precise) handling
                $"{{ var _sw = RecompOne.Runtime.Gte.Read({rt}); var _ad = {Addr(rs, imm, moved, reloc)}; mem.WriteU32(_ad, _sw); RecompOne.Runtime.Hle.NativeProjection.Store({rt}, _ad, _sw); }}",
            58 => //SWC2 handling
                $"{{ var _sw = RecompOne.Runtime.Gte.Read({rt}); mem.WriteU32({Addr(rs, imm, moved, reloc)}, _sw); }}",
            _ => UnknownInstr(i, $"op=0x{op:X2}")
        };
    }

    private static string UnknownInstr(MipsInstruction i, string desc)
    {
        Console.WriteLine($"[Unknown] {desc} word=0x{i.Word:X8} @ 0x{i.Vram:X8}");
        return $"/* UNKOWN OP {desc} word=0x{i.Word:X8} @ 0x{i.Vram:X8} */";
    }
    
    public static bool SkipDelaySlot(MipsInstruction ctrl)
    {
        var op = ctrl.Word >> 26;
        var fn = ctrl.Word & 0x3F;
        if (op is 2 or 3) return true;
        if (op == 0 && fn is 8 or 9) return true;
        if (op == 4 && ctrl.Rs == ctrl.Rt) return true;
        if (op == 1 && (uint)ctrl.Rt is 0x10 or 0x11) return true;
        return false;
    }

    public static string WrapSystemCall(MipsInstruction i, string line, string before, string after)
    {
        if (!ControlFlow.IsSystemCall(i)) return line;
        return string.Join(" ", new[] { before, line, after }.Where(s => s.Length > 0));
    }
    
    public static void EmitWithDelaySlot(StringBuilder sb, int k, MipsInstruction ctrl, MipsInstruction? ds,
        FunctionContext ctx, string indent)
    {
        var control = ControlFlow.Classify(ctrl, ctx);
        var flow = ctx.Flow;
        int rs = ctrl.Rs, rt = ctrl.Rt, rd = ctrl.Rd;
        var pc = ctrl.Vram;
        var RS = R(rs);
        var ind2 = indent + "    ";
        
        string? dsLine = null;
        string DsLine()
        {
            return dsLine ??= ds == null
                ? ""
                : WrapSystemCall(ds, EmitSingle(ds, ctx.Relocations, ctx.Precise), flow.BeforeSlot(k), flow.AfterSlot(k));
        }
        
        bool SlotNonEmpty()
        {
            return !string.IsNullOrEmpty(DsLine());
        }
        
        void Emit(string ind, string code)
        {
            sb.AppendLine(ctx.Trail(ctrl, $"{ind}{code}"));
        }
        
        void Sync(string ind, string code)
        {
            if (code.Length > 0) sb.AppendLine($"{ind}{code}");
        }
        
        void Ds(string ind)
        {
            if (ds == null) return;
            var line = DsLine();
            if (!string.IsNullOrEmpty(line)) sb.AppendLine(ctx.Trail(ds, $"{ind}{line}"));
        }
        
        void Invoke(string ind, string call)
        {
            Sync(ind, flow.BeforeCall(k)); //write from context to local flag
            Emit(ind, call);
            Sync(ind, flow.AfterCall(k)); //the oposite of the one above lol
        }
        
        void CallOrDispatch(uint addr, string ind)
        {
            Invoke(ind, ctx.KnownFunctions.TryGetValue(addr, out var name)
                ? $"{name}(c, m);"
                : $"Dispatcher.Call(c, m, 0x{addr:X8}u);");
        }
        
        void Leave(string ind)
        {
            Sync(ind, flow.BeforeLeave(k));
            Emit(ind, "return;");
        }
        
        void Transfer(string ind)
        {
            if (control.InFunction)
            {
                Emit(ind, $"goto L{control.Target:X8};");
                return;
            }
            
            CallOrDispatch(control.Target, ind);
            Emit(ind, "return;");
        }
        
        string Condition()
        {
            var op = ctrl.Word >> 26;
            if (op == 18) return rt == 1 ? "RecompOne.Runtime.Gte.GetCondition()" : "!RecompOne.Runtime.Gte.GetCondition()";
            if (op == 1)
                return (uint)rt switch
                {
                    0x00 or 0x10 => $"(int){RS} < 0",
                    0x01 or 0x11 => $"(int){RS} >= 0",
                    _ => "false"
                };
            return op switch
            {
                4 => $"{RS} == {R(rt)}",
                5 => $"{RS} != {R(rt)}",
                6 => $"(int){RS} <= 0",
                _ => $"(int){RS} > 0"
            };
        }
        
        string Captured() //get used
        {
            var capture = rs != 0 && SlotNonEmpty();
            if (!capture) return RS;
            var name = $"_t{pc:X8}";
            Emit(indent, "{");
            Emit(indent, $"var {name} = {RS};");
            return name;
        }
        
        void Close(string tgt)
        {
            if (tgt != RS) Emit(indent, "}");
        }
        
        switch (control.Kind)
        {
            case ControlKind.Never:
            case ControlKind.None:
                return;
            
            case ControlKind.Always:
            case ControlKind.Jump:
                Ds(indent);
                Transfer(indent);
                return;
            
            case ControlKind.Branch:
                Emit(indent, $"if ({Condition()}) {{");
                Ds(ind2);
                Transfer(ind2);
                Emit(indent, "}");
                return;
            
            case ControlKind.LinkBranch:
            {
                var capture = SlotNonEmpty();
                var condName = $"_c{pc:X8}";
                if (capture)
                {
                    Emit(indent, "{");
                    Emit(indent, $"var {condName} = {Condition()};");
                }
                
                Emit(indent, $"{R(31)} = 0x{pc + 8:X8}u;");
                Ds(indent);
                Emit(indent, $"if ({(capture ? condName : Condition())}) {{");
                if (control.InFunction) Emit(ind2, $"goto L{control.Target:X8};");
                else CallOrDispatch(control.Target, ind2);
                Emit(indent, "}");
                if (capture) Emit(indent, "}");
                return;
            }
            
            case ControlKind.Call:
                Emit(indent, $"{R(31)} = 0x{pc + 8:X8}u;");
                Ds(indent);
                CallOrDispatch(control.Target, indent);
                return;
            
            case ControlKind.Return:
                Ds(indent);
                Leave(indent);
                return;
            
            case ControlKind.ReturnSwitch:
            {
                var tgt = Captured();
                Ds(indent);
                Emit(indent, $"switch ({tgt})");
                Emit(indent, "{");
                foreach (var entry in ctx.LinkReturns.OrderBy(a => a))
                    Emit(indent, $"    case 0x{entry:X8}u: goto L{entry:X8};");
                Emit(indent, "    default:");
                Leave(indent + "        ");
                Emit(indent, "}");
                Close(tgt);
                return;
            }
            
            case ControlKind.Table:
            {
                var tgt = Captured();
                Ds(indent);
                Emit(indent, $"switch ({tgt})");
                Emit(indent, "{");
                foreach (var entry in ctx.JumpTablesByJr[pc].Entries.Distinct())
                    Emit(indent, $"    case 0x{entry:X8}u: goto L{entry:X8};");
                Emit(indent, "    default:");
                Invoke(indent + "        ", $"Dispatcher.Call(c, m, {tgt});");
                Emit(indent + "        ", "return;");
                Emit(indent, "}");
                Close(tgt);
                return;
            }
            
            case ControlKind.IndirectJump:
            {
                var tgt = Captured();
                Ds(indent);
                Invoke(indent, $"Dispatcher.Call(c, m, {tgt});");
                Emit(indent, "return;");
                Close(tgt);
                return;
            }
            
            case ControlKind.IndirectCall:
            {
                var capture = rs != 0 && (SlotNonEmpty() || (rd != 0 && rd == rs));
                var tgt = RS;
                if (capture)
                {
                    tgt = $"_t{pc:X8}";
                    Emit(indent, "{");
                    Emit(indent, $"var {tgt} = {RS};");
                }
                
                if (rd != 0) Emit(indent, $"{R(rd)} = 0x{pc + 8:X8}u;");
                Ds(indent);
                Invoke(indent, $"Dispatcher.Call(c, m, {tgt});");
                if (capture) Emit(indent, "}");
                return;
            }
        }
    }
}
