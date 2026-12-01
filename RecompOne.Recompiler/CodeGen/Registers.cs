namespace RecompOne.Recompiler.CodeGen;

public static class Registers
{
    public const int Hi = 32;
    public const int Lo = 33;
    public const int Count = 34;
    
    private static readonly string[] Fields =
    [
        "", "At", "V0", "V1", "A0", "A1", "A2", "A3",
        "T0", "T1", "T2", "T3", "T4", "T5", "T6", "T7",
        "S0", "S1", "S2", "S3", "S4", "S5", "S6", "S7",
        "T8", "T9", "K0", "K1", "GP", "SP", "FP", "RA",
        "HI", "LO"
    ];
    
    public static ulong Bit(int r) => r is > 0 and < Count ? 1UL << r : 0UL;
    
    public static string Local(int r) => r == 0 ? "0u" : $"r{Fields[r]}";
    
    public static string Field(int r) => $"c.{Fields[r]}";
    
    public static IEnumerable<int> In(ulong mask)
    {
        for (var r = 1; r < Count; r++)
            if ((mask & (1UL << r)) != 0)
                yield return r;
    }
    
    public static string Store(ulong mask) => string.Join(" ", In(mask).Select(r => $"{Field(r)} = {Local(r)};"));
    
    public static string Load(ulong mask) => string.Join(" ", In(mask).Select(r => $"{Local(r)} = {Field(r)};"));
    
    public static string Declare(ulong used, ulong loaded)
    {
        if (used == 0) return "";
        return "uint " + string.Join(", ", In(used).Select(r =>
            (loaded & (1UL << r)) != 0 ? $"{Local(r)} = {Field(r)}" : $"{Local(r)} = 0u")) + ";";
    }
}
