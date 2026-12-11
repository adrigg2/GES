namespace GESCore;

public class CPU
{
    public enum State
    {
        FetchOpcode,
        FetchAddressLow,
        FetchAddressHigh,
        FetchOperand,
        IndexPointer,
        FetchAddressLowFromIndexedPointer,
        FetchAddressHighFromIndexedPointer,
        FetchIndexedAddressLowFromPointer,
        FetchIndexedAddressHighFromPointer,
        FixAddressHigh,
        ReadFromAddress,
        ExecuteImplied,
        ExecuteRMW,
        Write,
        PreparePCPush,
        PushPCLow,
        PushPCHigh,
        PushFlags,
        JumpToSubroutine,
        FetchBRKPCLow,
        FetchBRKPCHigh,
        PreparePop,
        PopP,
        PopPCLow,
        PopPCHigh,
        IncrementPC,
        StackOperation,
        PopRegister,
        TakeBranch,
        FixPCHigh,
        FetchPCLowFromPointer,
        FetchPCHighFromPointer,
    }

    [Flags]
    private enum CPUFlags
    {
        Carry            = 0b0000_0001,
        Zero             = 0b0000_0010,
        InterruptDisable = 0b0000_0100,
        Decimal          = 0b0000_1000,
        B                = 0b0001_0000,
        Overflow         = 0b0100_0000,
        Negative         = 0b1000_0000
    }

    private enum OpcodeType : byte
    {
        Control = 0b0000_0000,
        ALU     = 0b0000_0001,
        RMW     = 0b0000_0010,
    }

    private enum OpcodeAddressMode : byte
    {
        ImplImmInd  = 0b0000_0000,
        ZPG         = 0b0000_0100,
        ImmImpl     = 0b0000_1000,
        Abs         = 0b0000_1100,
        RelInd      = 0b0001_0000,
        ZPGX        = 0b0001_0100,
        ImplAbsY    = 0b0001_1000,
        AbsX        = 0b0001_1100,
    }

    private State _state = State.FetchOpcode;

    private bool _addressCarry;
    private bool _writeInstruction;

    // TODO: Change _p to a CPUFlags type
    private byte _a, _x, _y, _p, _s, _operand;

    private byte _opcode;
    private byte _addressLow;
    private byte _addressHigh;

    private ushort _pc;

    private readonly MMU _mmu = new();

    public CPU()
    {
        _p = 0x20;
    }

    public void Tick()
    {
        int a = _opcode & 0xE0;
        int b = _opcode & 0x1C;
        int c = _opcode & 0x03;

        switch (_state)
        {
            case State.FetchOpcode:
                _opcode = _mmu.ReadByte(_pc++);
                a = _opcode & 0xE0;
                b = _opcode & 0x1C;
                c = _opcode & 0x03;

                _writeInstruction = 
                    (c == (byte)OpcodeType.RMW && a != 0xA0 && b != (byte)OpcodeAddressMode.ImmImpl && b != (byte)OpcodeAddressMode.ImplAbsY) 
                    || (c ==(byte)OpcodeType.ALU && a == 0x80) || (c == (byte)OpcodeType.Control && a == 0x80);

                if ((b == (byte)OpcodeAddressMode.ImmImpl && c == (byte)OpcodeType.ALU) || (b == (byte)OpcodeAddressMode.ImplImmInd && (c == (byte)OpcodeType.Control || c == (byte)OpcodeType.RMW) && a >= 0x80) || (c == (byte)OpcodeType.Control && b == (byte)OpcodeAddressMode.RelInd)) // instruction uses a single operand
                {
                    _state = State.FetchOperand;
                    break;
                }
                else if (_opcode != 0x20 && ((c == (byte)OpcodeType.Control || c == (byte)OpcodeType.RMW) && (b == (byte)OpcodeAddressMode.ImmImpl || b == (byte)OpcodeAddressMode.ImplAbsY || (b == (byte)OpcodeAddressMode.ImplImmInd && a < 0x80))))
                {
                    _state = State.ExecuteImplied;
                    break;
                }
                _state = State.FetchAddressLow;
                break;
            case State.FetchAddressLow:
                _addressLow = _mmu.ReadByte(_pc++);
                if (b == (byte)OpcodeAddressMode.Abs || b == (byte)OpcodeAddressMode.AbsX || (b == (byte)OpcodeAddressMode.ImplAbsY && c == (byte)OpcodeType.ALU))
                {
                    _state = State.FetchAddressHigh;
                    break;
                }
                else if (b == (byte)OpcodeAddressMode.ImplImmInd)
                {
                    _state = State.IndexPointer;
                    break;
                }
                else if (b == (byte)OpcodeAddressMode.RelInd)
                {
                    _state = State.FetchIndexedAddressLowFromPointer;
                    break;
                }
                else if (_opcode == 0x20)
                {
                    _state = State.PreparePCPush;
                }
                _state = State.ReadFromAddress;
                break;
            case State.FetchAddressHigh:
                _addressHigh = _mmu.ReadByte(_pc++);
                if (b == (byte)OpcodeAddressMode.AbsX)
                {
                    if ((c == (byte)OpcodeType.RMW && (a == 0x80 || a == 0xA0)) || b == (byte)OpcodeAddressMode.ImplAbsY)
                    {
                        _addressCarry = ((_addressLow + _y) >> 8) != 0;
                        _addressLow += _y;
                    }
                    else
                    {
                        _addressCarry = ((_addressLow + _x) >> 8) != 0;
                        _addressLow += _x;
                    }
                }

                if (_addressCarry || _writeInstruction)
                {
                    _state = State.FixAddressHigh;
                }
                else if (c == (byte)OpcodeType.Control && b == (byte)OpcodeAddressMode.Abs && (a == 0x02 || a == 0x03))
                {
                    if (a == 0x02)
                    {
                        _pc = (ushort)(_addressHigh << 8 | _addressLow);
                        _state = State.FetchOpcode;
                    }
                    else
                    {
                        _state = State.FetchPCLowFromPointer;
                    }
                }
                else
                {
                    _state = State.ReadFromAddress;
                }
                break;
            case State.FetchOperand:
                _operand = _mmu.ReadByte(_pc++);
                switch (c)
                {
                    case (byte)OpcodeType.Control:
                        if (b == (byte)OpcodeAddressMode.ImplImmInd)
                        {
                            XYOperations(a, immediateAddressing: true);
                        }
                        else if (b == (byte)OpcodeAddressMode.RelInd)
                        {
                            EvaluateBranch(a);
                        }
                        break;
                    case (byte)OpcodeType.ALU:
                        ALUInstruction(a, true);
                        break;
                    case (byte)OpcodeType.RMW:
                        RMWInstruction(a, immediateAddressing: true);
                        break;
                }
                break;
            case State.IndexPointer:
                _addressLow = (byte)(_addressLow + _x);
                _state = State.FetchAddressLowFromIndexedPointer;
                break;
            case State.FetchAddressLowFromIndexedPointer:
                _operand = _mmu.ReadByte(_addressLow);
                _state = State.FetchAddressHighFromIndexedPointer;
                break;
            case State.FetchAddressHighFromIndexedPointer:
                _addressHigh = _mmu.ReadByte((byte)(_addressLow + 1));
                _addressLow = _operand;
                _state = State.ReadFromAddress;
                break;
            case State.FetchIndexedAddressLowFromPointer:
                _operand = _addressLow;
                _addressLow = _mmu.ReadByte(_operand);
                _state = State.FetchIndexedAddressHighFromPointer;
                break;
            case State.FetchIndexedAddressHighFromPointer:
                _addressHigh = _mmu.ReadByte((byte)(_operand + 1));
                _addressCarry = ((_addressLow + _y) >> 8) != 0;
                _addressLow += _y;

                if (_addressCarry || _writeInstruction)
                {
                    _state = State.FixAddressHigh;
                }
                else
                {
                    _state = State.ReadFromAddress;
                }
                break;
            case State.FixAddressHigh:
                if (_addressCarry)
                {
                    _addressCarry = false;
                    _addressHigh++;
                }
                _state = State.ReadFromAddress;
                break;
            case State.ReadFromAddress:
                _operand = _mmu.ReadByte((ushort)((_addressHigh << 8) | _addressLow));

                if (b == (byte)OpcodeAddressMode.ZPGX)
                {
                    if (c == (byte)OpcodeType.RMW && (a == 0x80 || a == 0xA0))
                    {
                        _addressLow += _y;
                    }
                    else
                    {
                        _addressLow += _x;
                    }
                    break;
                }

                switch (c)
                {
                    case (byte)OpcodeType.Control:
                        XYOperations(a, absoluteAddressing: b == (byte)OpcodeAddressMode.Abs);
                        break;
                    case (byte)OpcodeType.ALU:
                        ALUInstruction(a);
                        break;
                    case (byte)OpcodeType.RMW:
                        _state = State.ExecuteRMW;
                        break;
                }
                break;
            case State.ExecuteImplied:
                _operand = _a;
                switch (c)
                {
                    case (byte)OpcodeType.Control:
                        if (_opcode == 0x00)
                        {
                            _pc++;
                            _state = State.PushPCHigh;
                        }
                        else if (_opcode == 0x40 || _opcode == 0x60)
                        {
                            _state = State.PreparePop;
                        }
                        else
                        {
                            ControlInstruction(a, b);
                        }
                        break;
                    case (byte)OpcodeType.RMW:
                        RMWInstruction(a, impliedAddressing: true);
                        if (a <= 0x60)
                        {
                            _a = _operand;
                        }
                        break;
                }
                break;
            case State.ExecuteRMW:
                _mmu.WriteByte((ushort)((_addressHigh << 8) | _addressLow), _operand);
                RMWInstruction(a);
                break;
            case State.Write:
                _mmu.WriteByte((ushort)((_addressHigh << 8) | _addressLow), _operand);
                _state = State.FetchOpcode;
                break;
            case State.PreparePCPush:
                _state = State.PushPCHigh;
                break;
            case State.PushPCHigh:
                _mmu.WriteByte(_s, (byte)((_pc >> 8) & 0xFF));
                _s--;
                _state = State.PushPCLow;
                break;
            case State.PushPCLow:
                _mmu.WriteByte(_s, (byte)(_pc & 0xFF));
                _s--;
                if (_opcode == 0x00)
                {
                    _state = State.PushFlags;
                }
                else if (_opcode == 0x20)
                {
                    _state = State.JumpToSubroutine;
                }
                break;
            case State.PushFlags:
                _mmu.WriteByte(_s, (byte)(_p | (byte)CPUFlags.B));
                _s--;
                _state = State.FetchBRKPCLow;
                break;
            case State.JumpToSubroutine:
                byte pcHigh = _mmu.ReadByte(_pc++);
                _pc = (byte)((pcHigh << 8) | (_addressLow & 0xFF));
                _state = State.FetchOpcode;
                break;
            case State.FetchBRKPCLow:
                _pc = _mmu.ReadByte(0xFFFE);
                _state = State.FetchBRKPCHigh;
                break;
            case State.FetchBRKPCHigh:
                _pc = (ushort)(_pc | (_mmu.ReadByte(0xFFFF) << 8));
                _state = State.FetchOpcode;
                break;
            case State.PreparePop:
                _s++;
                if (_opcode == 0x40)
                {
                    _state = State.PopP;
                }
                else if (_opcode == 0x60)
                {
                    _state = State.PopPCLow;
                }
                break;
            case State.PopP:
                _p = (byte)(_mmu.ReadByte(_s) & 0xCF);
                _s++;
                _state = State.PopPCLow;
                break;
            case State.PopPCLow:
                _pc = _mmu.ReadByte(_s);
                _s++;
                _state = State.PopPCHigh;
                break;
            case State.PopPCHigh:
                _pc = (ushort)(_pc | (_mmu.ReadByte(_s) << 8));
                if (_opcode == 0x40)
                {
                    _state = State.FetchOpcode;
                }
                else if (_opcode == 0x60)
                {
                    _state = State.IncrementPC;
                }
                break;
            case State.IncrementPC:
                _pc++;
                _state = State.FetchOpcode;
                break;
            case State.StackOperation:
                if ((a & 0x20) == 0)
                {
                    StackOperation(a);
                }
                else
                {
                    _s++;
                    _state = State.PopRegister;
                }
                break;
            case State.PopRegister:
                StackOperation(a);
                break;
            case State.TakeBranch:
                int pcl = _pc + (sbyte)_operand;
                _pc = (ushort)(_pc + (sbyte)_operand);
                if ((pcl >> 8) != 0)
                {
                    _state = State.FixPCHigh;
                }
                else
                {
                    _state = State.FetchOpcode;
                }
                break;
            case State.FixPCHigh:
                _state = State.FetchOpcode;
                break;
            case State.FetchPCLowFromPointer:
                _pc = _mmu.ReadByte((ushort)(_addressHigh << 8 | _addressLow));
                _state = State.FetchPCHighFromPointer;
                break;
            case State.FetchPCHighFromPointer:
                _pc = (ushort)(_mmu.ReadByte((ushort)(_addressHigh << 8 | ((byte)(_addressLow + 1)))) << 8 | _pc);
                _state = State.FetchOpcode;
                break;
        }
    }

    // TODO: Methods should return a state instead of changing it

    private void ALUInstruction(int a, bool immediateAddressing = false)
    {
        switch(a >> 5)
        {
            case 0x00:
                ORA();
                break;
            case 0x01:
                AND();
                break;
            case 0x02:
                EOR();
                break;
            case 0x03:
                ADC();
                break;
            case 0x04:
                if (!immediateAddressing)
                {
                    _mmu.WriteByte((ushort)((_addressHigh << 8) | _addressLow), _a);
                }
                break;
            case 0x05:
                _a = _operand;
                SetZeroFlag(_a);
                SetNegativeFlag(_a);
                break;
            case 0x06:
                CMP(_a);
                break;
            case 0x07:
                SBC();
                break;
        }

        _state = State.FetchOpcode;
    }

    private void RMWInstruction(int a, int b = 0, bool impliedAddressing = false, bool immediateAddressing = false)
    {
        switch(a >> 5)
        {
            case 0x00:
                ASL();
                break;
            case 0x01:
                ROL();
                break;
            case 0x02:
                LSR();
                break;
            case 0x03:
                ROR();
                break;
            case 0x04:
                if (impliedAddressing)
                {
                    if ((b >> 2) == 2)
                    {
                        _a = _x;
                        SetZeroFlag(_a);
                        SetNegativeFlag(_a);
                    }
                    else if ((b >> 2) == 6)
                    {
                        _s = _x;
                    }
                }
                else if (!immediateAddressing)
                {
                    _mmu.WriteByte((ushort)((_addressHigh << 8) | _addressLow), _x);
                }
                _state = State.FetchOperand;
                return;
            case 0x05:
                if (impliedAddressing)
                {
                    if ((b >> 2) == 2)
                    {
                        _x = _a;
                        SetZeroFlag(_x);
                        SetNegativeFlag(_x);
                    }
                    else if ((b >> 2) == 6)
                    {
                        _x = _s;
                        SetZeroFlag(_x);
                        SetNegativeFlag(_x);
                    }
                }
                else
                {
                    _x = _operand;
                    SetZeroFlag(_x);
                    SetNegativeFlag(_x);
                }
                _state = State.FetchOperand;
                return;
            case 0x06:
                if (impliedAddressing)
                {
                    _x--;
                    SetZeroFlag(_x);
                    SetNegativeFlag(_x);
                }
                else
                {
                    _operand--;
                    SetZeroFlag(_operand);
                    SetNegativeFlag(_operand);
                }
                break;
            case 0x07:
                if (!impliedAddressing)
                {
                    _operand++;
                    SetZeroFlag(_operand);
                    SetNegativeFlag(_operand);
                }
                break;
        }
        _state = State.Write;
    }

    private void ControlInstruction(int a, int b)
    {
        switch(b >> 2)
        {
            case 0x02:
                if (a < 0x60)
                {
                    _state = State.StackOperation;
                }
                else
                {
                    StackOperation(a);
                }
                break;
            case 0x04:
                EvaluateBranch(a);
                break;
            case 0x06:
                FlagOperations(a);
                break;
        }
    }

    private void XYOperations (int a, bool immediateAddressing = false, bool absoluteAddressing = false)
    {
        switch (a >> 5)
        {
            case 0x00:
                break;
            case 0x01:
                BIT();
                break;
            case 0x02:
                if (absoluteAddressing)
                {

                }
                break;
            case 0x03:
                break;
            case 0x04:
                if (!immediateAddressing)
                {
                    _mmu.WriteByte((ushort)((_addressHigh << 8) | _addressLow), _y);
                }
                break;
            case 0x05:
                _y = _operand;
                SetZeroFlag(_y);
                SetNegativeFlag(_y);
                break;
            case 0x06:
                CMP(_y);
                break;
            case 0x07:
                CMP(_x);
                break;
        }
        _state = State.FetchOpcode;
    }

    private void StackOperation(int a)
    {
        switch (a >> 5)
        {
            case 0x00:
                _mmu.WriteByte(_s, _p);
                _s--;
                break;
            case 0x01:
                _p = _mmu.ReadByte(_s);
                break;
            case 0x02:
                _mmu.WriteByte(_s, _a);
                _s--;
                break;
            case 0x03:
                _a = _mmu.ReadByte(_s);
                break;
            case 0x04:
                _y--;
                SetZeroFlag(_y);
                SetNegativeFlag(_y);
                break;
            case 0x05:
                _y = _a;
                SetZeroFlag(_y);
                SetNegativeFlag(_y);
                break;
            case 0x06:
                _y++;
                SetZeroFlag(_y);
                SetNegativeFlag(_y);
                break;
            case 0x07:
                _x++;
                SetZeroFlag(_x);
                SetNegativeFlag(_x);
                break;
        }
        _state = State.FetchOpcode;
    }

    private void EvaluateBranch(int a)
    {
        if (a == 0x00 && (_p & (byte)CPUFlags.Negative) == 0)
        {
            _state = State.TakeBranch;
        }
        else if (a == 0x01 && (_p & (byte)CPUFlags.Negative) != 0)
        {
            _state = State.TakeBranch;
        }
        else if (a == 0x02 && (_p & (byte)CPUFlags.Overflow) == 0)
        {
            _state = State.TakeBranch;
        }
        else if (a == 0x03 && (_p & (byte)CPUFlags.Overflow) != 0)
        {
            _state = State.TakeBranch;
        }
        else if (a == 0x04 && (_p & (byte)CPUFlags.Carry) == 0)
        {
            _state = State.TakeBranch;
        }
        else if (a == 0x05 && (_p & (byte)CPUFlags.Carry) != 0)
        {
            _state = State.TakeBranch;
        }
        else if (a == 0x06 && (_p & (byte)CPUFlags.Zero) == 0)
        {
            _state = State.TakeBranch;
        }
        else if (a == 0x07 && (_p & (byte)CPUFlags.Zero) != 0)
        {
            _state = State.TakeBranch;
        }
        else
        {
            _state = State.FetchOpcode;
        }
    }

    private void FlagOperations(int a)
    {
        switch (a >> 5)
        {
            case 0x00:
                _p = (byte)(_p & ~(byte)CPUFlags.Carry);
                break;
            case 0x01:
                _p |= (byte)CPUFlags.Carry;
                break;
            case 0x02:
                _p = (byte)(_p & ~(byte)CPUFlags.InterruptDisable);
                break;
            case 0x03:
                _p |= (byte)CPUFlags.InterruptDisable;
                break;
            case 0x04:
                _a = _y;
                SetZeroFlag(_a);
                SetNegativeFlag(_a);
                break;
            case 0x05:
                _p = (byte)(_p & ~(byte)CPUFlags.Overflow);
                break;
            case 0x06:
                _p = (byte)(_p & ~(byte)CPUFlags.Decimal);
                break;
            case 0x07:
                _p |= (byte)CPUFlags.Decimal;
                break;
        }

        _state = State.FetchOpcode;
    }

    private void ORA()
    {
        _a |= _operand;
        SetZeroFlag(_a);
        SetNegativeFlag(_a);
    }

    private void AND()
    {
        _a &= _operand;
        SetZeroFlag(_a);
        SetNegativeFlag(_a);
    }

    private void EOR()
    {
        _a ^= _operand;
        SetZeroFlag(_a);
        SetNegativeFlag(_a);
    }

    private void ADC()
    {
        int carryValue = ((CPUFlags)_p).HasFlag(CPUFlags.Carry) ? 1 : 0;
        int result = _a + _operand + carryValue;
        SetOverflowFlag(result);
        _a = (byte)result;
        SetCarryFlag(result);
        SetZeroFlag(_a);
        SetNegativeFlag(_a);
    }

    private void CMP(byte register)
    {
        int result = register - _operand;
        SetCarryFlag(result);
        SetZeroFlag(result);
        SetNegativeFlag(result);
    }

    private void SBC()
    {
        _operand = (byte)~_operand;
        ADC();
    }

    private void ASL()
    {
        int result = _operand << 1;
        SetCarryFlag(result);
        SetZeroFlag(result);
        SetNegativeFlag(result);
        _operand = (byte)result;
    }

    private void ROL()
    {
        int result = (_operand << 1) | ((_p & (byte)CPUFlags.Carry) != 0 ? 1 : 0);
        SetCarryFlag(result);
        SetZeroFlag(result);
        SetNegativeFlag(result);
        _operand = (byte)result;
    }

    private void LSR()
    {
        int carry = _operand & 0x01;
        if (carry != 0)
        {
            _p |= (byte)CPUFlags.Carry;
        }
        else
        {
            _p = (byte)(_p & ~(byte)CPUFlags.Carry);
        }

        _operand = (byte)(_operand >> 1);
        SetZeroFlag(_operand);
        SetNegativeFlag(_operand);
    }

    private void ROR()
    {
        int result = (_operand >> 1) | ((_p & (byte)CPUFlags.Carry) != 0 ? 0x80 : 0);
        int carry = _operand & 0x01;
        if (carry != 0)
        {
            _p |= (byte)CPUFlags.Carry;
        }
        else
        {
            _p = (byte)(_p & ~(byte)CPUFlags.Carry);
        }

        SetZeroFlag(result);
        SetNegativeFlag(result);
        _operand = (byte)result;
    }

    private void BIT()
    {
        int result = _a & _operand;
        SetZeroFlag(result);
        if ((_operand & 0x40) != 0)
        {
            _p |= (byte)CPUFlags.Overflow;
        }
        else
        {
            _p = (byte)(_p & ~(byte)CPUFlags.Overflow);
        }

        if ((_operand & 0x80) != 0)
        {
            _p |= (byte)CPUFlags.Negative;
        }
        else
        {
            _p = (byte)(_p & ~(byte)CPUFlags.Negative);
        }
    }

    private void SetCarryFlag(int value)
    {
        if (value > 0xFF)
        {
            _p |= (byte)CPUFlags.Carry;
        }
        else
        {
            _p = (byte)(_p & ~(byte)CPUFlags.Carry);
        }
    }

    private void SetZeroFlag(int value)
    {
        if ((value & 0xFF) == 0)
        {
            _p |= (byte)CPUFlags.Zero;
        }
        else
        {
            _p = (byte)(_p & ~(byte)CPUFlags.Zero);
        }
    }

    private void SetOverflowFlag(int value)
    {
        if (((value ^ _a) & (value ^ _operand) & 0x80) != 0)
        {
            _p |= (byte)CPUFlags.Overflow;
        }
        else
        {
            _p = (byte)(_p & ~(byte)CPUFlags.Overflow);
        }
    }

    private void SetNegativeFlag(int value)
    {
        if ((value & 0x80) != 0)
        {
            _p |= (byte)CPUFlags.Negative;
        }
        else
        {
            _p = (byte)(_p & ~(byte)CPUFlags.Negative);
        }
    }
}
