using System.Diagnostics;
using Inu.Language;

namespace Inu.Assembler.S2650;

internal class Assembler() : BigEndianAssembler(new Tokenizer())
{
    private const int Indirect = 0x8000;
    private const int AutoIncrement = 0x2000;
    private const int AutoDecrement = 0x4000;
    private const int Indexed = 0x6000;
    private const int Unconditional = 3;

    private readonly record struct Condition(int Cc, bool JumpIfTrue);

    // JumpIfTrue: the condition is true when "BCT,Cc" jumps. Otherwise it is true when "BCF,Cc" jumps.
    private static readonly Dictionary<int, Condition> Conditions = new()
    {
        { Keyword.Eq, new Condition(0, true) },
        { Keyword.Ne, new Condition(0, false) },
        { Keyword.Lt, new Condition(2, true) },
        { Keyword.Le, new Condition(1, false) },
        { Keyword.Gt, new Condition(1, true) },
        { Keyword.Ge, new Condition(2, false) },
    };

    private sealed class WhileInfo
    {
        public const int KindNone = 0;
        public const int KindWhile = 1;

        public int Kind;
        public bool EmptyBody;
        public bool Optimized;
        public int AfterWhile = -1;
    }

    // Keyed by the auto label id of the DO block, which is the same in every pass.
    private readonly Dictionary<int, WhileInfo> whileInfos = new();
    private readonly List<(int Pass, SourcePosition Position, string Message)> deferredErrors = [];

    // Errors that depend on addresses are reported only when they remain in the last pass.
    private void DeferError(Token token, string message)
    {
        deferredErrors.Add((Pass, token.Position, message));
    }

    public new int Main(NormalArgument normalArgument)
    {
        var result = base.Main(normalArgument);
        if (result != Success) return result;

        var lastPass = Pass - 1;
        var errors = deferredErrors.Where(e => e.Pass == lastPass).ToList();
        if (errors.Count == 0) return result;

        foreach (var (_, position, message) in errors) {
            ShowError(position, message);
        }
        var sourceName = Path.GetFullPath(normalArgument.Values[0]);
        File.Delete(Path.ChangeExtension(sourceName, Inu.Assembler.Object.Extension));
        return Failure;
    }

    private bool SkipComma()
    {
        if (!LastToken.IsReservedWord(',')) return false;
        NextToken();
        return true;
    }

    private int? Register()
    {
        var token = LastToken;
        int? register = null;
        if (token is ReservedWord { Id: >= Keyword.R0 and <= Keyword.R3 } word) {
            register = word.Id - Keyword.R0;
        }
        else if (token is NumericValue { Value: >= 0 and <= 3 } number) {
            register = number.Value;
        }
        if (register == null) {
            ShowInvalidRegister(token);
            return null;
        }
        NextToken();
        return register;
    }

    private int? CommaRegister()
    {
        SkipComma();
        return Register();
    }

    private int? BranchCondition()
    {
        var token = LastToken;
        int? cc = null;
        if (token is ReservedWord { Id: >= Keyword.Eq and <= Keyword.Un } word) {
            cc = word.Id - Keyword.Eq;
        }
        else if (token is NumericValue { Value: >= 0 and <= 3 } number) {
            cc = number.Value;
        }
        if (cc == null) {
            ShowError(token.Position, "Invalid Condition: " + token);
            return null;
        }
        NextToken();
        return cc;
    }

    // [*]expression
    private bool Operand(out Token token, out Address address, out bool indirect)
    {
        indirect = false;
        if (LastToken.IsReservedWord('*')) {
            indirect = true;
            NextToken();
        }
        token = LastToken;
        var expression = Expression();
        if (expression == null) {
            ShowSyntaxError();
            address = Address.Default;
            return false;
        }
        address = expression;
        return true;
    }

    protected override bool IsRelativeOffsetInRange(int offset)
    {
        return offset is >= -64 and <= 63;
    }

    private bool InRelativeRange(Address address, out int offset)
    {
        offset = 0;
        if (address.Type != CurrentSegment.Type) return false;
        offset = address.Value - (CurrentAddress.Value + 2);
        return IsRelativeOffsetInRange(offset);
    }

    private void WriteImmediate(Token token, Address value)
    {
        if (value.IsConst()) {
            if (value.Value is < -128 or > 255) {
                ShowOutOfRange(token, value.Value);
            }
            WriteByte(value.Value & 0xFF);
        }
        else {
            WriteByte(token, value);
        }
    }

    private void WriteBranchAddress(Token token, Address address, bool indirect)
    {
        if (address.IsConst()) {
            if (address.Value is < 0 or > 0x7FFF) {
                ShowOutOfRange(token, address.Value);
            }
            WriteWord((indirect ? Indirect : 0) | (address.Value & 0x7FFF));
            return;
        }
        WriteWord(token, indirect ? address.Add(Indirect) : address);
    }

    // The relative branch is replaced with the absolute branch (opcode + 4) when the target is out of range.
    private void RelativeBranch(int opcode, Token token, Address address, bool indirect)
    {
        if (InRelativeRange(address, out var offset)) {
            WriteByte(opcode);
            WriteByte((indirect ? 0x80 : 0) | (offset & 0x7F));
        }
        else {
            WriteByte(opcode + 4);
            WriteBranchAddress(token, address, indirect);
        }
    }

    // Must be called before the opcode is written.
    private int RelativeOperand(Token token, Address address, bool indirect)
    {
        var offset = 0;
        if (!address.IsUndefined()) {
            if (address.Type != CurrentSegment.Type) {
                ShowError(token.Position, "Relative addressing requires an address in the same segment.");
            }
            else {
                offset = address.Value - (CurrentAddress.Value + 2);
                if (!IsRelativeOffsetInRange(offset)) {
                    DeferError(token, "Out of range: " + offset);
                    offset = 0;
                }
            }
        }
        return (indirect ? 0x80 : 0) | (offset & 0x7F);
    }

    private void MemoryInstruction(ReservedWord mnemonic)
    {
        var n = mnemonic.Id - Keyword.Lodz;
        var group = n / 4;
        var opcode = group * 0x20 + n % 4 * 4;
        NextToken();
        switch (n % 4) {
            case 0:
                RegisterToRegisterInstruction(mnemonic, group, opcode);
                break;
            case 1:
                ImmediateInstruction(opcode);
                break;
            case 2:
                RelativeInstruction(opcode);
                break;
            default:
                AbsoluteInstruction(opcode);
                break;
        }
    }

    private void RegisterToRegisterInstruction(ReservedWord mnemonic, int group, int opcode)
    {
        SkipComma();
        var token = LastToken;
        var register = Register();
        if (register == null) return;
        if (register == 0) {
            switch (group) {
                case 0:
                    // LODZ R0 is indeterminate; the manual replaces it with IORZ R0.
                    opcode = 0x60;
                    break;
                case 2:
                case 6:
                    // ANDZ R0 and STRZ R0 are encoded as HALT and NOP.
                    ShowError(token.Position, "Invalid combination: " + mnemonic + " R0");
                    return;
            }
        }
        WriteByte(opcode | register.Value);
    }

    private void ImmediateInstruction(int opcode)
    {
        var register = CommaRegister();
        if (register == null) return;
        var token = LastToken;
        var value = Expression();
        if (value == null) {
            ShowSyntaxError();
            return;
        }
        WriteByte(opcode | register.Value);
        WriteImmediate(token, value);
    }

    private void RelativeInstruction(int opcode)
    {
        var register = CommaRegister();
        if (register == null) return;
        if (!Operand(out var token, out var address, out var indirect)) return;
        var operand = RelativeOperand(token, address, indirect);
        WriteByte(opcode | register.Value);
        WriteByte(operand);
    }

    private void AbsoluteInstruction(int opcode)
    {
        SkipComma();
        var registerToken = LastToken;
        var register = Register();
        if (register == null) return;
        if (!Operand(out var token, out var address, out var indirect)) return;

        var flags = indirect ? Indirect : 0;
        var low = register.Value;
        if (SkipComma()) {
            var index = Register();
            if (index == null) return;
            if (register != 0) {
                ShowError(registerToken.Position, "Destination register must be R0 in indexed addressing.");
            }
            low = index.Value;
            flags |= Indexed;
            if (SkipComma()) {
                if (LastToken.IsReservedWord('+')) {
                    flags = (flags & ~Indexed) | AutoIncrement;
                }
                else if (LastToken.IsReservedWord('-')) {
                    flags = (flags & ~Indexed) | AutoDecrement;
                }
                else {
                    ShowSyntaxError();
                    return;
                }
                NextToken();
            }
        }
        if (address.IsConst() && address.Value is < 0 or > 0x1FFF) {
            ShowOutOfRange(token, address.Value);
        }
        WriteByte(opcode | low);
        WriteLower13Bits(token, address, flags);
    }

    private void BranchInstruction(ReservedWord mnemonic)
    {
        var n = mnemonic.Id - Keyword.Bctr;
        var kind = n / 2;
        var absolute = n % 2 == 1;
        var opcode = 0x18 + kind * 0x20;
        NextToken();

        int low;
        if (kind is 0 or 1 or 4 or 5) {
            SkipComma();
            var conditionToken = LastToken;
            var cc = BranchCondition();
            if (cc == null) return;
            if (cc == Unconditional && kind is 4 or 5) {
                // BCF,UN and BSF,UN collide with ZBRR, ZBSR, BXA and BSXA.
                ShowError(conditionToken.Position, "Invalid Condition: " + conditionToken);
                return;
            }
            low = cc.Value;
        }
        else {
            var register = CommaRegister();
            if (register == null) return;
            low = register.Value;
        }

        if (!Operand(out var token, out var address, out var indirect)) return;
        if (absolute) {
            WriteByte(opcode + 4 | low);
            WriteBranchAddress(token, address, indirect);
        }
        else {
            RelativeBranch(opcode | low, token, address, indirect);
        }
    }

    // ZBRR and ZBSR: the target is a constant address in page zero (0..63 or 8128..8191).
    private void ZeroBranchInstruction(int opcode)
    {
        NextToken();
        if (!Operand(out var token, out var address, out var indirect)) return;
        var operand = 0;
        if (address.IsConst()) {
            var value = address.Value;
            if (value is >= 8128 and <= 8191) {
                value -= 8192;
            }
            if (value is < -64 or > 63) {
                ShowOutOfRange(token, address.Value);
            }
            operand = value & 0x7F;
        }
        else if (!address.IsUndefined()) {
            ShowError(token.Position, "The target must be a constant: " + token);
        }
        WriteByte(opcode);
        WriteByte((indirect ? 0x80 : 0) | operand);
    }

    // BXA and BSXA: the index register is R3 and may be omitted.
    private void IndexedBranchInstruction(int opcode)
    {
        NextToken();
        if (!Operand(out var token, out var address, out var indirect)) return;
        if (SkipComma()) {
            var indexToken = LastToken;
            var index = Register();
            if (index == null) return;
            if (index != 3) {
                ShowError(indexToken.Position, "The index register must be R3: " + indexToken);
            }
        }
        WriteByte(opcode);
        WriteBranchAddress(token, address, indirect);
    }

    private void ReturnInstruction(int opcode)
    {
        NextToken();
        SkipComma();
        var cc = BranchCondition();
        if (cc == null) return;
        WriteByte(opcode | cc.Value);
    }

    private void SimpleInstruction(int opcode)
    {
        NextToken();
        WriteByte(opcode);
    }

    private void ImmediateOnlyInstruction(int opcode)
    {
        NextToken();
        var token = LastToken;
        var value = Expression();
        if (value == null) {
            ShowSyntaxError();
            return;
        }
        WriteByte(opcode);
        WriteImmediate(token, value);
    }

    private void RegisterOnlyInstruction(int opcode)
    {
        NextToken();
        var register = CommaRegister();
        if (register == null) return;
        WriteByte(opcode | register.Value);
    }

    private void RegisterImmediateInstruction(int opcode)
    {
        NextToken();
        ImmediateInstruction(opcode);
    }

    private bool TryCondition(out Condition condition)
    {
        if (LastToken is ReservedWord word && Conditions.TryGetValue(word.Id, out condition)) {
            NextToken();
            return true;
        }
        ShowError(LastToken.Position, "Invalid condition: " + LastToken);
        condition = default;
        return false;
    }

    private void ConditionalJump(Condition condition, bool negate, Token token, Address target)
    {
        var jumpIfTrue = condition.JumpIfTrue != negate;
        RelativeBranch((jumpIfTrue ? 0x18 : 0x98) | condition.Cc, token, target, false);
    }

    private void UnconditionalJump(Token token, Address target)
    {
        RelativeBranch(0x18 | Unconditional, token, target, false);
    }

    private void StartIf(IfBlock block)
    {
        var token = LastToken;
        if (!TryCondition(out var condition)) return;
        ConditionalJump(condition, true, token, SymbolAddress(block.ElseId));
    }

    private void IfStatement()
    {
        NextToken();
        var block = NewIfBlock();
        StartIf(block);
    }

    private void ElseStatement()
    {
        if (LastBlock() is IfBlock block) {
            if (block.ElseId <= 0) {
                ShowError(LastToken.Position, "Multiple ELSE statement.");
            }
            else {
                UnconditionalJump(LastToken, SymbolAddress(block.EndId));
                DefineSymbol(block.ConsumeElse(), CurrentAddress);
            }
        }
        else {
            ShowNoStatementError(LastToken, "IF");
        }
        NextToken();
    }

    private void ElseIfStatement()
    {
        ElseStatement();
        if (LastBlock() is not IfBlock block || block.ElseId != Block.InvalidId) return;
        block.ElseId = AutoLabel();
        StartIf(block);
    }

    private void EndIfStatement()
    {
        if (LastBlock() is IfBlock block) {
            if (block.ElseId > 0) {
                DefineSymbol(block.ConsumeElse(), CurrentAddress);
            }
            DefineSymbol(block.EndId, CurrentAddress);
            EndBlock();
        }
        else {
            ShowNoStatementError(LastToken, "IF");
        }
        NextToken();
    }

    private void DoStatement()
    {
        var block = NewWhileBlock();
        if (whileInfos.TryGetValue(block.BeginId, out var info)) {
            info.Kind = WhileInfo.KindNone;
            info.Optimized = false;
            info.AfterWhile = -1;
        }
        else {
            whileInfos[block.BeginId] = new WhileInfo();
        }
        DefineSymbol(block.BeginId, CurrentAddress);
        NextToken();
    }

    private void WhileStatement()
    {
        var keyword = LastToken;
        NextToken();
        var token = LastToken;
        if (LastBlock() is not WhileBlock block) {
            ShowNoStatementError(keyword, "DO");
            return;
        }
        var info = whileInfos[block.BeginId];
        if (info.Kind != WhileInfo.KindNone) {
            ShowError(keyword.Position, "WHILE, WHILED and WHILEI cannot be used together or repeatedly.");
            return;
        }
        info.Kind = WhileInfo.KindWhile;
        if (!TryCondition(out var condition)) return;

        // When the block after WHILE was empty in the previous pass, a single backward jump is enough.
        info.Optimized = info.EmptyBody;
        if (info.Optimized) {
            ConditionalJump(condition, false, token, SymbolAddress(block.BeginId));
            block.EraseEndId();
        }
        else {
            ConditionalJump(condition, true, token, SymbolAddress(block.EndId));
        }
        info.AfterWhile = CurrentAddress.Value;
    }

    private void WEndStatement()
    {
        if (LastBlock() is not WhileBlock block) {
            ShowNoStatementError(LastToken, "DO");
        }
        else {
            var info = whileInfos[block.BeginId];
            if (info.Kind == WhileInfo.KindWhile) {
                info.EmptyBody = CurrentAddress.Value == info.AfterWhile;
            }
            if (block.EndId > 0) {
                UnconditionalJump(LastToken, SymbolAddress(block.BeginId));
                DefineSymbol(block.EndId, CurrentAddress);
            }
            EndBlock();
        }
        NextToken();
    }

    // WHILED: BDRR, WHILEI: BIRR
    private void WhileCounterStatement(int opcode)
    {
        var keyword = LastToken;
        NextToken();
        var token = LastToken;
        if (LastBlock() is not WhileBlock block) {
            ShowNoStatementError(keyword, "DO");
            return;
        }
        var info = whileInfos[block.BeginId];
        if (info.Kind != WhileInfo.KindNone) {
            ShowError(keyword.Position, "WHILE, WHILED and WHILEI cannot be used together or repeatedly.");
            return;
        }
        var register = Register();
        if (register == null) return;
        RelativeBranch(opcode | register.Value, token, SymbolAddress(block.BeginId), false);
        EndBlock();
    }

    private static readonly Dictionary<int, Action<Assembler>> Actions = new()
    {
        { Keyword.Zbrr, a => a.ZeroBranchInstruction(0x9B) },
        { Keyword.Zbsr, a => a.ZeroBranchInstruction(0xBB) },
        { Keyword.Bxa, a => a.IndexedBranchInstruction(0x9F) },
        { Keyword.Bsxa, a => a.IndexedBranchInstruction(0xBF) },
        { Keyword.Retc, a => a.ReturnInstruction(0x14) },
        { Keyword.Rete, a => a.ReturnInstruction(0x34) },
        { Keyword.Spsu, a => a.SimpleInstruction(0x12) },
        { Keyword.Spsl, a => a.SimpleInstruction(0x13) },
        { Keyword.Lpsu, a => a.SimpleInstruction(0x92) },
        { Keyword.Lpsl, a => a.SimpleInstruction(0x93) },
        { Keyword.Nop, a => a.SimpleInstruction(0xC0) },
        { Keyword.Halt, a => a.SimpleInstruction(0x40) },
        { Keyword.Cpsu, a => a.ImmediateOnlyInstruction(0x74) },
        { Keyword.Cpsl, a => a.ImmediateOnlyInstruction(0x75) },
        { Keyword.Ppsu, a => a.ImmediateOnlyInstruction(0x76) },
        { Keyword.Ppsl, a => a.ImmediateOnlyInstruction(0x77) },
        { Keyword.Tpsu, a => a.ImmediateOnlyInstruction(0xB4) },
        { Keyword.Tpsl, a => a.ImmediateOnlyInstruction(0xB5) },
        { Keyword.Rrr, a => a.RegisterOnlyInstruction(0x50) },
        { Keyword.Rrl, a => a.RegisterOnlyInstruction(0xD0) },
        { Keyword.Dar, a => a.RegisterOnlyInstruction(0x94) },
        { Keyword.Redc, a => a.RegisterOnlyInstruction(0x30) },
        { Keyword.Redd, a => a.RegisterOnlyInstruction(0x70) },
        { Keyword.Wrtc, a => a.RegisterOnlyInstruction(0xB0) },
        { Keyword.Wrtd, a => a.RegisterOnlyInstruction(0xF0) },
        { Keyword.Rede, a => a.RegisterImmediateInstruction(0x54) },
        { Keyword.Wrte, a => a.RegisterImmediateInstruction(0xD4) },
        { Keyword.Tmi, a => a.RegisterImmediateInstruction(0xF4) },
        { Inu.Assembler.Keyword.If, a => a.IfStatement() },
        { Inu.Assembler.Keyword.ElseIf, a => a.ElseIfStatement() },
        { Inu.Assembler.Keyword.Else, a => a.ElseStatement() },
        { Inu.Assembler.Keyword.EndIf, a => a.EndIfStatement() },
        { Inu.Assembler.Keyword.Do, a => a.DoStatement() },
        { Inu.Assembler.Keyword.While, a => a.WhileStatement() },
        { Inu.Assembler.Keyword.WEnd, a => a.WEndStatement() },
        { Keyword.WhileD, a => a.WhileCounterStatement(0xF8) },
        { Keyword.WhileI, a => a.WhileCounterStatement(0xD8) },
    };

    protected override bool Instruction()
    {
        if (LastToken is not ReservedWord word) return false;
        var id = word.Id;
        if (id is >= Keyword.Lodz and <= Keyword.Coma) {
            MemoryInstruction(word);
            return true;
        }
        if (id is >= Keyword.Bctr and <= Keyword.Bdra) {
            BranchInstruction(word);
            return true;
        }
        if (!Actions.TryGetValue(id, out var action)) return false;
        action(this);
        return true;
    }
}