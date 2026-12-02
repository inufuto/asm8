using Inu.Language;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Inu.Assembler;

public abstract class Assembler : TokenReader
{
    protected const int MaxErrorCount = 100;
    protected const char EndOfStatement = '|';
    protected const int AutoLabelMinId = 0x8000;

    public Segment CurrentSegment { get; private set; }
    public int Pass { get; private set; }

    private readonly Object @object;
    private bool addressChanged;
    private ListFile? listFile;
    private int nextAutoLabelId;
    private readonly Stack<Block> blocks = new();
    private readonly Scope globalScope = new(0, null);
    private int scopeId;
    private Scope? currentScope;

    protected Assembler(Language.Tokenizer tokenizer) : base(tokenizer)
    {
        @object = new Object();
        CurrentSegment = @object.Segments[0];
    }

    public virtual bool ZeroPageAvailable => true;
    public virtual AddressPart PointerAddressPart => AddressPart.Word;


    public bool DefineSymbol(int id, Address address)
    {
        Debug.Assert(currentScope != null);
        var symbolKey = new SymbolKey(currentScope, id);
        var symbol = @object.FindPublicSymbol(id);
        if (symbol is not { Public: true }) {
            symbol = FindSymbol(symbolKey);
        }
        if (symbol == null) {
            string name;
            if (Identifier.IsIdentifierId(id)) {
                name = Identifier.FromId(id);
            }
            else {
                name = "@" + id;
            }
            @object.Symbols[symbolKey] = new Symbol(Pass, id, name, address, currentScope);
            return true;
        }
        if (symbol.Address == address) { return true; }
        if (symbol.Pass == Pass || (symbol.Public && symbol.Scope.Id != currentScope.Id)) {
            // duplicate
            return false;
        }

        addressChanged = true;
        symbol.Address = address;
        return true;
    }

    protected void DefineSymbol(Identifier identifier, Address address)
    {
        if (!DefineSymbol(identifier.Id, address)) {
            ShowError(identifier.Position, "Multiple definition: " + identifier.ToString());
        }
    }

    protected Symbol? FindSymbol(SymbolKey symbolKey)
    {
        if (@object.Symbols.TryGetValue(symbolKey, out var symbol))
        {
            symbol.Address.Parenthesized = false;
            return symbol;
        }
        symbol = @object.Symbols.Values.FirstOrDefault(s => s.Public && s.Id == symbolKey.Id);
        return symbol;
    }

    private Symbol? FindSymbol(int id)
    {
        var scope = currentScope;
        Symbol? symbol = null;
        while (scope != null) {
            symbol = FindSymbol(new SymbolKey(scope, id));
            if (symbol != null) break;
            scope = scope.Parent;
        }
        return symbol;
    }

    protected Symbol? FindSymbol(Identifier identifier)
    {
        var symbol = FindSymbol(identifier.Id);
        if (symbol != null) {
            if (Pass > 1 && symbol.Address.IsUndefined()) {
                ShowUndefinedError(identifier);
            }
            return symbol;
        }
        if (Pass > 1) {
            ShowUndefinedError(identifier);
        }
        return null;
    }

    protected Address SymbolAddress(int id)
    {
        var symbol = FindSymbol(id);
        return symbol != null ? symbol.Address : new Address(AddressType.Undefined, 0);
    }

    protected Address SymbolAddress(Identifier identifier)
    {
        var address = SymbolAddress(identifier.Id);
        if (Pass > 1 && address.IsUndefined()) {
            ShowUndefinedError(identifier);
        }
        return address;
    }

    protected virtual void WriteByte(int value)
    {
        CurrentSegment.WriteByte(value);
        Debug.Assert(listFile != null);
        listFile.AddByte(value);
    }

    protected void WriteByte(Token token, Address value)
    {
        if (value.IsRelocatable() || value.Type == AddressType.External) {
            if (value.Part == AddressPart.TripleByte) {
                value = value.PartOf(AddressPart.Word);
            }
            if (value.Part == AddressPart.Word) {
                value = value.Low() ?? value;
            }
            @object.AddressUsages[CurrentAddress] = value;
        }
        else if (!value.IsConst()) {
            ShowAddressUsageError(token);
        }
        WriteByte(value.Value);
    }

    protected abstract byte[] ToBytes(int value, int size);

    protected void WriteWord(Token token, Address value)
    {
        if (value.IsRelocatable() || value.Type == AddressType.External) {
            if (value.Part != AddressPart.Word) {
                value = value.PartOf(AddressPart.Word);
            }
            Debug.Assert(value.Part == AddressPart.Word);
            @object.AddressUsages[CurrentAddress] = value;
        }
        else if (!value.IsConst()) {
            ShowAddressUsageError(token);
        }
        WriteWord(value.Value);
    }

    // Writes flags(bit15-13) | address(bit12-0). Only the lower 13 bits are relocated by the linker.
    protected void WriteLower13Bits(Token token, Address value, int flags)
    {
        var word = flags | (value.Value & 0x1FFF);
        if (value.IsRelocatable() || value.Type == AddressType.External) {
            @object.AddressUsages[CurrentAddress] = new Address(value.Type, word, value.Id, AddressPart.Lower13Bits);
        }
        else if (!value.IsConst()) {
            ShowAddressUsageError(token);
        }
        WriteWord(word);
    }

    protected void WriteWord(int value)
    {
        var bytes = ToBytes(value, 2);
        foreach (var b in bytes) {
            WriteByte(b);
        }
    }

    protected void WriteSpace(int value)
    {
        for (var i = 0; i < value; ++i) {
            CurrentSegment.WriteByte(0);
        }
    }

    protected void WriteTripleByte(Token token, Address value)
    {
        if (value.IsRelocatable() || value.Type == AddressType.External) {
            value = value.PartOf(AddressPart.TripleByte);
            @object.AddressUsages[CurrentAddress] = value;
        }
        else if (!value.IsConst()) {
            ShowAddressUsageError(token);
        }
        WriteTripleByte(value.Value);
    }

    protected void WriteTripleByte(int value)
    {
        var bytes = ToBytes(value, 3);
        foreach (var b in bytes) {
            WriteByte(b);
        }
    }

    protected void WriteDoubleWord(Token token, Address value)
    {
        if (value.IsRelocatable() || value.Type == AddressType.External) {
            Debug.Assert(value.Part == AddressPart.DoubleWord);
            @object.AddressUsages[CurrentAddress] = value;
        }
        else if (!value.IsConst()) {
            ShowAddressUsageError(token);
        }
        WriteDoubleWord(value.Value);
    }

    protected void WriteDoubleWord(int value)
    {
        var bytes = ToBytes(value, 4);
        foreach (var b in bytes) {
            WriteByte(b);
        }
    }



    protected virtual Token SkipEndOfStatement()
    {
        Debug.Assert(listFile != null);
        bool newLine = false;
        Debug.Assert(LastToken != null);
        if (LastToken.IsReservedWord(SourceReader.EndOfLine)) {
            listFile.PrintLine();
            newLine = true;
        }
        while (LastToken.IsReservedWord(SourceReader.EndOfLine) || LastToken.IsReservedWord(EndOfStatement)) {
            NextToken();
            if (LastToken.IsReservedWord(SourceReader.EndOfLine)) {
                listFile.PrintLine();
                newLine = true;
            }
        }
        if (newLine) {
            listFile.Address = CurrentAddress;
            listFile.IndentLevel = blocks.Count;
        }
        return LastToken;
    }

    protected void ShowAddressUsageError(Token token)
    {
        if (Pass > 1) {
            ShowError(token.Position, "Cannot use relocatable symbols in expressions: " + token.ToString());
        }
    }

    protected void ShowOutOfRange(Token token, int value)
    {
        ShowError(token.Position, "Out of range: " + value);
    }

    protected void ShowNoStatementError(Token token, string statementName)
    {
        ShowError(token.Position, "No " + statementName + " statement: " + token.ToString());
    }

    protected void ShowInvalidRegister(Token token)
    {
        ShowError(token.Position, "Invalid register: " + token.ToString());
    }


    protected virtual Address CurrentAddress => CurrentSegment.Tail.PartOf(PointerAddressPart);


    private Address? CharConstant()
    {
        Debug.Assert(LastToken != null);
        if (!(LastToken is StringValue stringValue))
            return null;
        var s = stringValue.ToString();
        Debug.Assert(s != null);
        Address value = new Address(s.ToCharArray()[0]);
        NextToken();
        return value;
    }

    private Address? ParenthesisExpression()
    {
        Debug.Assert(LastToken != null);
        if (!LastToken.IsReservedWord('(')) {
            return null;
        }
        NextToken();
        var value = Expression();
        AcceptReservedWord(')');
        if (value == null) {
            ShowSyntaxError();
            return null;
        }
        value.Parenthesized = true;
        return value;
    }

    private readonly Dictionary<int, Func<int, int>> monomials = new Dictionary<int, Func<int, int>> {
        { '+', (int value) => value },
        { '-', (int value) => -value },
        { Keyword.Not, right => ~right },
        { Keyword.Low, right => right & 0xff },
        { Keyword.High, right => (right >> 8) & 0xff },
        { '<', right => right & 0xff },
        { '>', right => (right >> 8) & 0xff },
    };
    private Address? Monomial()
    {
        var reservedWord = LastToken as ReservedWord;
        Debug.Assert(reservedWord != null);
        if (!monomials.TryGetValue(reservedWord.Id, out var function)) {
            return null;
        }
        var rightToken = NextToken();
        var right = Factor();
        if (right == null) {
            ShowSyntaxError();
            return null;
        }
        if (!right.IsConst()) {
            switch (reservedWord.Id) {
                case Keyword.Low:
                case '<':
                    return right.Low();
                case Keyword.High:
                case '>':
                    return right.High();
                default:
                    ShowAddressUsageError(rightToken);
                    break;
            }
        }
        var value = function(right.Value);
        return new Address(value);
    }

    private Address? Factor()
    {
        Debug.Assert(LastToken != null);
        var type = LastToken.Type;
        Address? value;
        if (LastToken is NumericValue numericValue) {
            value = new Address(numericValue.Value);
            NextToken();
            return value;
        }

        if (LastToken is Identifier identifier) {
            value = SymbolAddress(identifier);
            NextToken();
            return value;
        }

        if (LastToken is ReservedWord) {
            value = Monomial();
            if (value != null) { return value; }
        }
        value = CharConstant();
        if (value != null) { return value; }
        value = ParenthesisExpression();
        if (value != null) { return value; }
        return null;
    }

    private readonly Dictionary<int, Func<int, int, int>>[] Binomials = {
        new Dictionary<int, Func<int, int, int>> {
            { Keyword.Or, (int left, int right) =>{ return left | right; } },
            { Keyword.Xor, (int left, int right)=> { return left ^ right; } },
        },
        new Dictionary<int, Func<int, int, int>> {
            { Keyword.And, (int left, int right) =>{ return left & right; } },
        },
        new Dictionary<int, Func<int, int, int>> {
            { Keyword.Shl, (int left, int right)=> { return left << right; } },
            { Keyword.Shr, (int left, int right)=> { return left >> right; } },
        },
        new Dictionary<int, Func<int, int, int>> {
            { '+', (int left, int right) =>{ return left + right; } },
            { '-', (int left, int right) =>{ return left - right; } },
        },
        new Dictionary<int, Func<int, int, int>> {
            { '*', (int left, int right) =>{ return left* right; } },
            { '/', (int left, int right) =>{ return left / right; } },
            { Keyword.Mod, (int left, int right) =>{ return left % right; } },
        },
        new Dictionary<int, Func<int, int, int>> {
        }
    };

    private Address? Binomial(int level)
    {
        Func<Address?> factorFunction;
        if (Binomials[level + 1].Count == 0) {
            factorFunction = Factor;
        }
        else {
            factorFunction = () => Binomial(level + 1);
        }
        Debug.Assert(LastToken != null);
        Token leftToken = LastToken;
        var left = factorFunction();
        if (left == null) {
            //ShowSyntaxError();
            return null;
        }

    repeat:
        {
            if (LastToken is ReservedWord operatorToken) {
                if (Binomials[level].TryGetValue(operatorToken.Id, out var operation)) {
                    Token rightToken = NextToken();
                    var right = factorFunction();
                    if (right == null) {
                        ShowSyntaxError();
                        return null;
                    }
                    if (Address.IsOperationAvailable(operatorToken.Id, left, right)) {
                        var type = left.Type == right.Type ? AddressType.Const : left.Type;

                        var newPart = AddressPart.Word;
                        if (left.Part == AddressPart.LowByte && (right.Part == AddressPart.LowByte || right.Type == AddressType.Const)) {
                            newPart = AddressPart.LowByte;
                        }
                        if (right.Part == AddressPart.LowByte && (left.Part == AddressPart.LowByte || left.Type == AddressType.Const)) {
                            newPart = AddressPart.LowByte;
                        }

                        left = new Address(type, operation(left.Value, right.Value), left.Id, newPart);
                    }
                    else {
                        ShowAddressUsageError(leftToken);
                    }
                    goto repeat;
                }
            }
        }
        return left;
    }
    private Address? Binomial() { return Binomial(0); }

    protected Address? Expression()
    {
        return Binomial();
    }

    private void IncludeDirective()
    {
        Token token = NextToken();
        if (token is StringValue stringValue) {
            var fileName = stringValue.ToString();
            try {
                Debug.Assert(fileName != null);
                OpenSourceFile(fileName);
            }
            catch (IOException e) {
                ShowError(token.Position, e.Message);
            }
            NextToken();
        }
        else {
            ShowError(token.Position, "Missing filename.");
        }
    }

    protected void SegmentDirective(AddressType type)
    {
        CurrentSegment = @object.Segments[(int)type];
        Debug.Assert(listFile != null);
        listFile.Address = CurrentAddress;
        NextToken();
    }
    private void PublicDirective()
    {
        Debug.Assert(LastToken != null);
        do {
            NextToken();
            if (LastToken is Identifier identifier) {
                var symbol = FindSymbol(identifier);
                if (symbol is { Public: false }) {
                    symbol.Public = true;
                    addressChanged = true;
                }
                NextToken();
            }
            else {
                ShowMissingIdentifier(LastToken.Position);
            }
        } while (LastToken.IsReservedWord(','));
    }
    private void ExternDirective()
    {
        var addressPart = PointerAddressPart;
        ExternDirective(addressPart);
    }

    private void ExternDirective(AddressPart addressPart)
    {
        Debug.Assert(LastToken != null);
        do {
            var token = NextToken();
            if (token is Identifier label) {
                NextToken();
                DefineSymbol(label, new Address(AddressType.External, 0, label.Id, addressPart));
            }
            else {
                ShowMissingIdentifier(token.Position);
            }
        } while (LastToken.IsReservedWord(','));
    }

    private void ScopeDirective()
    {
        NextToken();
        currentScope = new Scope(++scopeId, currentScope);
    }

    private void EndScopeDirective()
    {
        var token = LastToken;
        NextToken();
        if (currentScope == null || currentScope == globalScope) {
            ShowNoStatementError(token, "SCOPE");
            return;
        }
        currentScope = currentScope.Parent;
    }


    private bool ByteStorageOperand()
    {
        Debug.Assert(LastToken != null);
        var token = LastToken;
        if (token is StringValue stringValue) {
            var s = stringValue.ToString();
            Debug.Assert(s != null);
            foreach (var c in s) {
                WriteByte(c);
            }
            NextToken();
            return true;
        }
        var value = Expression();
        if (value == null)
            return false;
        WriteByte(token, value);
        return true;
    }
    private bool WordStorageOperand()
    {
        var token = LastToken;
        var value = Expression();
        if (value == null) { return false; }
        WriteWord(token, value);
        return true;
    }
    private bool SpaceStorageOperand()
    {
        var token = LastToken;
        var value = Expression();
        if (value == null) { return false; }
        if (!value.IsConst()) {
            ShowAddressUsageError(token);
        }
        WriteSpace(value.Value);
        return true;
    }

    protected virtual Dictionary<int, Func<bool>> StorageDirectives => new()
    {
        { Keyword.DefB, ByteStorageOperand },
        { Keyword.DefW, WordStorageOperand},
        { Keyword.DefS, SpaceStorageOperand},
        { Keyword.Db, ByteStorageOperand},
        { Keyword.Dw, WordStorageOperand},
        { Keyword.Ds, SpaceStorageOperand},
    };

    protected virtual bool StorageDirective()
    {
        var reservedWord = LastToken as ReservedWord;
        Debug.Assert(reservedWord != null);
        if (!StorageDirectives.TryGetValue(reservedWord.Id, out var function))
            return false;
        do {
            NextToken();
            if (!function()) {
                ShowSyntaxError();
            }
        } while (LastToken.IsReservedWord(','));
        return true;
    }

    private void EquDirective(Identifier label)
    {
        NextToken();
        var value = Expression();
        if (value == null) {
            ShowSyntaxError();
            return;
        }
        DefineSymbol(label, value);
    }
    private bool AfterLabel(Identifier label)
    {
        if (LastToken is not ReservedWord reservedWord) return false;
        switch (reservedWord.Id) {
            case Keyword.Equ:
                EquDirective(label);
                return true;
            default:
                var address = CurrentAddress;
                if (StorageDirective()) {
                    DefineSymbol(label, address);
                    return true;
                }
                break;
        }
        return false;
    }
    private void Label()
    {
        var identifier = LastToken as Identifier;
        Debug.Assert(identifier != null);
        var token = NextToken();
        if (token.IsReservedWord(':')) {
            var address = CurrentAddress;
            DefineSymbol(identifier, address);
            NextToken();
        }
        else {
            if (AfterLabel(identifier)) { return; }
            ShowSyntaxError(identifier);
        }
    }
    protected bool Directive()
    {
        var reservedWord = LastToken as ReservedWord;
        Debug.Assert(reservedWord != null);
        return Directive(reservedWord) || StorageDirective();
    }

    protected virtual bool Directive(ReservedWord reservedWord)
    {
        switch (reservedWord.Id) {
            case Keyword.Include:
                IncludeDirective();
                return true;
            case Keyword.CSeg:
                SegmentDirective(AddressType.Code);
                return true;
            case Keyword.DSeg:
                SegmentDirective(AddressType.Data);
                return true;
            case Keyword.ZSeg:
                if (ZeroPageAvailable) {
                    SegmentDirective(AddressType.ZeroPage);
                    return true;
                }
                break;
            case Keyword.Public:
                PublicDirective();
                return true;
            case Keyword.Extrn:
            case Keyword.Ext:
                ExternDirective();
                return true;
            case Keyword.ZEXTRN:
            case Keyword.ZEXT:
                if (ZeroPageAvailable) {
                    ExternDirective(AddressPart.LowByte);
                }
                return true;
            case Keyword.SCOPE:
                ScopeDirective();
                return true;
            case Keyword.ENDSCOPE:
                EndScopeDirective();
                return true;
        }

        return false;
    }

    protected virtual bool IsRelativeOffsetInRange(int offset)
    {
        return IsRelativeOffsetInByte(offset);
    }

    protected static bool IsRelativeOffsetInByte(int offset)
    {
        return offset is >= -128 and <= 128;
    }

    protected int RelativeOffset(Address address)
    {
        const int instructionLength = 2;
        return RelativeOffset(address, instructionLength);
    }

    protected int RelativeOffset(Address address, int instructionLength)
    {
        return address.Value - (CurrentAddress.Value + instructionLength);
    }

    protected bool RelativeOffset(out Address address, out int offset)
    {
        const int instructionLength = 2;
        return RelativeOffset(instructionLength, out address, out offset);
    }

    protected bool RelativeOffset(int instructionLength, out Address address, out int offset)
    {
        return RelativeOffset(instructionLength, IsRelativeOffsetInRange, out address, out offset);
    }

    protected bool RelativeOffset(int instructionLength, Func<int, bool> isInRange, out Address address, out int offset)
    {
        offset = 0;
        var operand = LastToken;
        var expression = Expression();
        if (expression == null) {
            ShowSyntaxError();
            address = Address.Default;
            return false;
        }
        address = expression;
        return RelativeOffset(operand, address, instructionLength, isInRange, out offset);
    }

    protected bool RelativeOffset(Token token, Address address, out int offset)
    {
        const int instructionLength = 2;
        return RelativeOffset(token, address, instructionLength, out offset);
    }

    protected bool RelativeOffset(Token token, Address address, int instructionLength, out int offset)
    {
        return RelativeOffset(token, address, instructionLength, IsRelativeOffsetInRange, out offset);
    }

    protected bool RelativeOffset(Token token, Address address, int instructionLength, Func<int, bool> inRange, out int offset)
    {
        offset = 0;
        switch (address.Type) {
            case AddressType.Undefined:
                return false;
            case AddressType.Const:
            case AddressType.External:
                ShowAddressUsageError(token);
                return false;
            case AddressType.Code:
            case AddressType.Data:
            case AddressType.ZeroPage:
            default:
                if (address.Type == CurrentSegment.Type) {
                    offset = RelativeOffset(address, instructionLength);
                }
                else {
                    ShowAddressUsageError(token);
                    return false;
                }

                break;
        }

        return inRange(offset);
    }

    protected abstract bool Instruction();


    protected int AutoLabel()
    {
        int id = nextAutoLabelId++;
        //DefineSymbol(id, Address(AddressType.Undefined, 0));
        return id++;
    }

    protected Block? LastBlock()
    {
        Debug.Assert(listFile != null);
        listFile.IndentLevel = blocks.Count - 1;
        return blocks.Count > 0 ? blocks.Peek() : null;
    }

    protected IfBlock NewIfBlock()
    {
        var block = new IfBlock(AutoLabel(), AutoLabel());
        blocks.Push(block);
        return block;
    }

    protected WhileBlock NewWhileBlock()
    {
        WhileBlock block = new WhileBlock(AutoLabel(), AutoLabel(), AutoLabel());
        blocks.Push(block);
        return block;
    }

    protected void EndBlock()
    {
        Debug.Assert(blocks.Count > 0);
        Debug.Assert(listFile != null);
        blocks.Pop();
        listFile.IndentLevel = blocks.Count;
    }


    private void Assemble()
    {
        while (NextToken().IsReservedWord('\n')) { }

        Token token;
        while (!(token = LastToken).IsEof() && ErrorCount < MaxErrorCount) {
            switch (token.Type) {
                case TokenType.ReservedWord:
                    if (!Directive() && !Instruction()) {
                        if (LastToken.IsEof()) { break; }
                        ShowSyntaxError();
                        NextToken();
                    }
                    break;
                case TokenType.Identifier:
                    Label();
                    break;
                default:
                    ShowSyntaxError();
                    NextToken();
                    break;
            }
            SkipEndOfStatement();
        }
    }
    private int Assemble(string sourceName, string objName, string listName)
    {
        for (Pass = 1; (Pass <= 2 || addressChanged) && ErrorCount <= 0; ++Pass) {
            Console.Out.WriteLine("Pass " + Pass);
            addressChanged = false;
            currentScope = globalScope;
            scopeId = 0;
            listFile = new ListFile(listName);
            SourceReader.Printer = listFile;
            @object.AddressUsages.Clear();
            nextAutoLabelId = AutoLabelMinId;
            try {
                OpenSourceFile(sourceName);
            }
            catch (IOException e) {
                Console.Error.WriteLine(e.Message);
                return Failure;
            }
            foreach (Segment segment in @object.Segments) {
                segment.Clear();
            }
            listFile.Address = CurrentAddress;
            Assemble();
            listFile.Close();
        }
        if (ErrorCount > 0) { return Failure; }

        @object.Save(objName);
        return Success;
    }

    public int Main(NormalArgument normalArgument)
    {
        var args = normalArgument.Values;
        if (args.Count < 1) {
            Console.Error.WriteLine("No source file.");
            return Failure;
        }

        var sourceName = Path.GetFullPath(args[0]);
        var objName = Path.ChangeExtension(sourceName, Object.Extension);
        var listName = Path.ChangeExtension(sourceName, ListFile.Ext);
        return Assemble(sourceName, objName, listName);
    }
}

public abstract class LittleEndianAssembler(Language.Tokenizer tokenizer) : Assembler(tokenizer)
{
    protected override byte[] ToBytes(int value, int size)
    {
        var bytes = new byte[size];
        for (var i = 0; i < size; ++i) {
            bytes[i] = (byte)(value & 0xff);
            value >>= 8;
        }
        return bytes;
    }
}

public abstract class BigEndianAssembler(Language.Tokenizer tokenizer) : Assembler(tokenizer)
{
    protected override byte[] ToBytes(int value, int size)
    {
        var bytes = new byte[size];
        for (var i = 0; i < size; ++i) {
            bytes[size - i - 1] = (byte)(value & 0xff);
            value >>= 8;
        }
        return bytes;
    }
}