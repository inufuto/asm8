namespace Inu.Assembler.S2650;

internal class Keyword : Inu.Assembler.Keyword
{
    public new const int MinId = NextId;

    public const int R0 = MinId + 0;
    public const int R1 = MinId + 1;
    public const int R2 = MinId + 2;
    public const int R3 = MinId + 3;

    public const int Eq = MinId + 4;
    public const int Gt = MinId + 5;
    public const int Lt = MinId + 6;
    public const int Un = MinId + 7;
    public const int Ne = MinId + 8;
    public const int Le = MinId + 9;
    public const int Ge = MinId + 10;

    public const int WhileD = MinId + 11;
    public const int WhileI = MinId + 12;

    // LODZ, LODI, LODR, LODA, EORZ, ... COMA (8 groups x 4 formats). Opcode = group * 0x20 + format * 4.
    // STRI does not exist, so its id is unused.
    public const int Lodz = MinId + 16;
    public const int Coma = Lodz + 31;

    // BCTR, BCTA, BSTR, BSTA, BRNR, BRNA, BSNR, BSNA, BCFR, BCFA, BSFR, BSFA, BIRR, BIRA, BDRR, BDRA.
    // Opcode = 0x18 + ((id - Bctr) / 2) * 0x20 + (id - Bctr) % 2 * 4.
    public const int Bctr = MinId + 48;
    public const int Bdra = Bctr + 15;

    public const int Zbrr = MinId + 64;
    public const int Zbsr = MinId + 65;
    public const int Bxa = MinId + 66;
    public const int Bsxa = MinId + 67;
    public const int Retc = MinId + 68;
    public const int Rete = MinId + 69;
    public const int Spsu = MinId + 70;
    public const int Spsl = MinId + 71;
    public const int Lpsu = MinId + 72;
    public const int Lpsl = MinId + 73;
    public const int Cpsu = MinId + 74;
    public const int Cpsl = MinId + 75;
    public const int Ppsu = MinId + 76;
    public const int Ppsl = MinId + 77;
    public const int Tpsu = MinId + 78;
    public const int Tpsl = MinId + 79;
    public const int Rrr = MinId + 80;
    public const int Rrl = MinId + 81;
    public const int Dar = MinId + 82;
    public const int Redc = MinId + 83;
    public const int Redd = MinId + 84;
    public const int Rede = MinId + 85;
    public const int Wrtc = MinId + 86;
    public const int Wrtd = MinId + 87;
    public const int Wrte = MinId + 88;
    public const int Tmi = MinId + 89;
    public const int Nop = MinId + 90;
    public const int Halt = MinId + 91;

    public new static readonly Dictionary<int, string> Words = CreateWords();

    private static Dictionary<int, string> CreateWords()
    {
        var words = new Dictionary<int, string>
        {
            { R0, "R0" },
            { R1, "R1" },
            { R2, "R2" },
            { R3, "R3" },
            { Eq, "EQ" },
            { Gt, "GT" },
            { Lt, "LT" },
            { Un, "UN" },
            { Ne, "NE" },
            { Le, "LE" },
            { Ge, "GE" },
            { WhileD, "WHILED" },
            { WhileI, "WHILEI" },
            { Zbrr, "ZBRR" },
            { Zbsr, "ZBSR" },
            { Bxa, "BXA" },
            { Bsxa, "BSXA" },
            { Retc, "RETC" },
            { Rete, "RETE" },
            { Spsu, "SPSU" },
            { Spsl, "SPSL" },
            { Lpsu, "LPSU" },
            { Lpsl, "LPSL" },
            { Cpsu, "CPSU" },
            { Cpsl, "CPSL" },
            { Ppsu, "PPSU" },
            { Ppsl, "PPSL" },
            { Tpsu, "TPSU" },
            { Tpsl, "TPSL" },
            { Rrr, "RRR" },
            { Rrl, "RRL" },
            { Dar, "DAR" },
            { Redc, "REDC" },
            { Redd, "REDD" },
            { Rede, "REDE" },
            { Wrtc, "WRTC" },
            { Wrtd, "WRTD" },
            { Wrte, "WRTE" },
            { Tmi, "TMI" },
            { Nop, "NOP" },
            { Halt, "HALT" },
        };
        string[] groups = ["LOD", "EOR", "AND", "IOR", "ADD", "SUB", "STR", "COM"];
        string[] formats = ["Z", "I", "R", "A"];
        for (var g = 0; g < groups.Length; ++g) {
            for (var f = 0; f < formats.Length; ++f) {
                if (g == 6 && f == 1) continue;
                words[Lodz + g * 4 + f] = groups[g] + formats[f];
            }
        }
        string[] branches =
        [
            "BCTR", "BCTA", "BSTR", "BSTA", "BRNR", "BRNA", "BSNR", "BSNA",
            "BCFR", "BCFA", "BSFR", "BSFA", "BIRR", "BIRA", "BDRR", "BDRA"
        ];
        for (var i = 0; i < branches.Length; ++i) {
            words[Bctr + i] = branches[i];
        }
        return words;
    }
}
