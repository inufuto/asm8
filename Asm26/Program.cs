using Inu.Language;

namespace Inu.Assembler.S2650;

public class Program
{
    public static int Main(string[] args)
    {
        // Command line options are ignored.
        return new Assembler().Main(new NormalArgument(args));
    }
}