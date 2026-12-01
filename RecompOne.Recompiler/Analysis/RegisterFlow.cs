using RecompOne.Recompiler.CodeGen;
using RecompOne.Recompiler.Disasm;

namespace RecompOne.Recompiler.Analysis;

public sealed class RegisterFlow
{
    private enum Kind : byte
    {
        Plain,
        Sync,
        Exit
    }
    
    private readonly int _count;
    private readonly Kind[] _kind;
    private readonly ulong[] _use;
    private readonly ulong[] _def;
    private readonly List<int>[] _next;
    private readonly ulong[] _dirtyIn;
    private readonly ulong[] _liveIn;
    private readonly ulong[] _liveOut;
    
    public ulong Used { get; private set; }
    public ulong EntryLoads { get; private set; }
    
    private int Instr(int k) => k < _count ? 4 * k : End;
    private static int Slot(int k) => 4 * k + 1;
    private static int Call(int k) => 4 * k + 2;
    private static int Leave(int k) => 4 * k + 3;
    private int End => 4 * _count;
    
    private RegisterFlow(int count)
    {
        _count = count;
        var nodes = 4 * count + 1;
        _kind = new Kind[nodes];
        _use = new ulong[nodes];
        _def = new ulong[nodes];
        _next = new List<int>[nodes];
        for (var i = 0; i < nodes; i++) _next[i] = [];
        _dirtyIn = new ulong[nodes];
        _liveIn = new ulong[nodes];
        _liveOut = new ulong[nodes];
    }
    
    public static RegisterFlow Analyze(MipsInstruction[] instrs, FunctionContext ctx, bool fallsThrough)
    {
        var flow = new RegisterFlow(instrs.Length);
        flow.Build(instrs, ctx, fallsThrough);
        flow.SolveDirty();
        flow.SolveLive();
        return flow;
    }
    
    private void Build(MipsInstruction[] instrs, FunctionContext ctx, bool fallsThrough)
    {
        var start = instrs.Length > 0 ? instrs[0].Vram : 0;
        
        int Target(uint vram) => Instr((int)((vram - start) / 4));
        
        void Effects(int node, MipsInstruction i)
        {
            if (ControlFlow.IsSystemCall(i))
            {
                _kind[node] = Kind.Sync;
                return;
            }
            
            (_use[node], _def[node]) = ControlFlow.Effects(i);
        }
        
        for (var k = 0; k < instrs.Length; k++)
        {
            var instr = instrs[k];
            var node = Instr(k);
            
            var control = instr.HasDelaySlot ? ControlFlow.Classify(instr, ctx) : new Control(ControlKind.None, 0, false);
            if (control.Kind is ControlKind.None or ControlKind.Never)
            {
                if (!instr.HasDelaySlot) Effects(node, instr);
                _next[node].Add(Instr(k + 1));
                continue;
            }
            
            (_use[node], _def[node]) = ControlFlow.Effects(instr, control);
            
            var slot = Slot(k);
            if (k + 1 < instrs.Length) Effects(slot, instrs[k + 1]);
            _next[node].Add(slot);
            if (control.Kind == ControlKind.Branch) _next[node].Add(Instr(k + 1));
            
            var call = Call(k);
            _kind[call] = Kind.Sync;
            var leave = Leave(k);
            _kind[leave] = Kind.Exit;
            
            switch (control.Kind)
            {
                case ControlKind.Branch:
                case ControlKind.Always:
                case ControlKind.Jump:
                    if (control.InFunction) _next[slot].Add(Target(control.Target));
                    else _next[slot].Add(call);
                    break;
                case ControlKind.LinkBranch:
                    _next[slot].Add(Instr(k + 2));
                    if (control.InFunction) _next[slot].Add(Target(control.Target));
                    else
                    {
                        _next[slot].Add(call);
                        _next[call].Add(Instr(k + 2));
                    }
                    
                    break;
                case ControlKind.Call:
                case ControlKind.IndirectCall:
                    _next[slot].Add(call);
                    _next[call].Add(Instr(k + 2));
                    break;
                case ControlKind.Return:
                    _next[slot].Add(leave);
                    break;
                case ControlKind.ReturnSwitch:
                    foreach (var entry in ctx.LinkReturns) _next[slot].Add(Target(entry));
                    _next[slot].Add(leave);
                    break;
                case ControlKind.Table:
                    foreach (var entry in ctx.JumpTablesByJr[instr.Vram].Entries.Distinct()) _next[slot].Add(Target(entry));
                    _next[slot].Add(call);
                    break;
                case ControlKind.IndirectJump:
                    _next[slot].Add(call);
                    break;
            }
        }
        
        _kind[End] = fallsThrough ? Kind.Sync : Kind.Exit;
        
        for (var n = 0; n < _use.Length; n++) Used |= _use[n] | _def[n];
    }
    
    private void SolveDirty()
    {
        var reached = new bool[_kind.Length];
        var work = new Stack<int>();
        reached[0] = true;
        work.Push(0);
        while (work.Count > 0)
        {
            var n = work.Pop();
            var output = _kind[n] == Kind.Sync ? 0UL : _dirtyIn[n] | _def[n];
            foreach (var s in _next[n])
            {
                var merged = _dirtyIn[s] | output;
                if (reached[s] && merged == _dirtyIn[s]) continue;
                reached[s] = true;
                _dirtyIn[s] = merged;
                work.Push(s);
            }
        }
    }
    
    private void SolveLive()
    {
        var preds = new List<int>[_kind.Length];
        for (var i = 0; i < preds.Length; i++) preds[i] = [];
        for (var n = 0; n < _next.Length; n++)
        foreach (var s in _next[n])
            preds[s].Add(n);
        
        var work = new Stack<int>();
        var queued = new bool[_kind.Length];
        for (var n = 0; n < _kind.Length; n++)
        {
            _liveIn[n] = Transfer(n);
            work.Push(n);
            queued[n] = true;
        }
        
        while (work.Count > 0)
        {
            var n = work.Pop();
            queued[n] = false;
            var output = 0UL;
            foreach (var s in _next[n]) output |= _liveIn[s];
            _liveOut[n] = output;
            var input = Transfer(n);
            if (input == _liveIn[n]) continue;
            _liveIn[n] = input;
            foreach (var p in preds[n])
                if (!queued[p])
                {
                    queued[p] = true;
                    work.Push(p);
                }
        }
        
        EntryLoads = _liveIn[0] & Used;
    }
    
    private ulong Transfer(int n) => _kind[n] switch
    {
        Kind.Sync or Kind.Exit => _dirtyIn[n],
        _ => _use[n] | (_liveOut[n] & ~_def[n])
    };
    
    private string Before(int node) => Registers.Store(_dirtyIn[node] & Used);
    private string After(int node) => Registers.Load(_liveOut[node] & Used);
    
    public string BeforeInstr(int k) => Before(Instr(k));
    public string AfterInstr(int k) => After(Instr(k));
    public string BeforeSlot(int k) => Before(Slot(k));
    public string AfterSlot(int k) => After(Slot(k));
    public string BeforeCall(int k) => Before(Call(k));
    public string AfterCall(int k) => After(Call(k));
    public string BeforeLeave(int k) => Before(Leave(k));
    public string BeforeEnd() => Before(End);
}
