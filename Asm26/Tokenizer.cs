using System.Globalization;
using System.Text;
using Inu.Language;

namespace Inu.Assembler.S2650;

internal class Tokenizer : Inu.Assembler.Tokenizer
{
    private const int Version = 2;

    public Tokenizer() : base(Version)
    {
        ReservedWord.AddWords(Keyword.Words);
    }

    // The quote is reserved for radix notation such as H'FF'.
    protected override bool IsIdentifierElement(char c)
    {
        return c != '\'' && base.IsIdentifierElement(c);
    }

    private static int Radix(char c)
    {
        return char.ToUpper(c) switch
        {
            'B' => 2,
            'O' => 8,
            'D' => 10,
            'H' => 16,
            _ => 0
        };
    }

    protected override Token GetToken(char c, SourcePosition position)
    {
        var radix = Radix(c);
        if (radix == 0) return base.GetToken(c, position);

        var next = NextChar();
        if (next != '\'') {
            ReturnChar(c);
            return base.GetToken(c, position);
        }

        NextChar();
        var digits = new StringBuilder();
        while (LastChar >= ' ' && LastChar != '\'') {
            digits.Append(LastChar);
            NextChar();
        }
        if (LastChar == '\'') {
            NextChar();
            if (digits.Length > 0 && TryParse(digits.ToString(), radix, out var value)) {
                return new NumericValue(position, value);
            }
        }
        return new ReservedWord(position, '\'');
    }

    private static bool TryParse(string digits, int radix, out int value)
    {
        if (radix == 10) {
            return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out value);
        }
        if (radix == 16) {
            return int.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
        }
        value = 0;
        foreach (var d in digits) {
            var digit = d - '0';
            if (digit < 0 || digit >= radix) return false;
            value = value * radix + digit;
        }
        return true;
    }
}