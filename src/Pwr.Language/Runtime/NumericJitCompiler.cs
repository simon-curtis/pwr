using System.Reflection.Emit;
using Pwr.Language.Semantics;

namespace Pwr.Language.Runtime;

/// <summary>Translates the numeric bytecode subset to CLR IL for hot repeated execution.</summary>
internal static class NumericJitCompiler
{
    public static bool TryCompile(BytecodeProgram program, out Func<long[], long>? entryPoint)
    {
        if (program.Functions.Count != 0 ||
            program.Globals.Any(variable => variable.Type.ClrType != typeof(long)) ||
            !HasOnlyLongResults(program.EntryPoint.Instructions))
        {
            entryPoint = null;
            return false;
        }

        try
        {
            var method = new DynamicMethod(
                "pwr_numeric_entry",
                typeof(long),
                [typeof(long[])],
                typeof(NumericJitCompiler).Module,
                skipVisibility: false);
            var il = method.GetILGenerator();
            var result = il.DeclareLocal(typeof(long));
            var temporary = il.DeclareLocal(typeof(long));
            var labels = Enumerable.Range(0, program.EntryPoint.Instructions.Length + 1)
                .Select(_ => il.DefineLabel()).ToArray();

            for (var index = 0; index < program.EntryPoint.Instructions.Length; index++)
            {
                il.MarkLabel(labels[index]);
                if (!Emit(il, program.EntryPoint.Instructions[index], labels, result, temporary))
                {
                    entryPoint = null;
                    return false;
                }
            }
            il.MarkLabel(labels[^1]);
            il.Emit(OpCodes.Ldloc, result);
            il.Emit(OpCodes.Ret);
            entryPoint = method.CreateDelegate<Func<long[], long>>();
            return true;
        }
        catch (InvalidProgramException)
        {
            entryPoint = null;
            return false;
        }
    }

    private static bool HasOnlyLongResults(Instruction[] instructions)
    {
        var hasResult = false;
        foreach (var instruction in instructions)
        {
            if (instruction.Code == OpCode.SetResult)
            {
                hasResult = true;
                if (instruction.Data is not TypeSymbol type || type.ClrType != typeof(long)) return false;
            }
            if (instruction.Code == OpCode.Binary &&
                (BytecodeBinaryOperator)instruction.Operand is BytecodeBinaryOperator.And or BytecodeBinaryOperator.Or)
            {
                return false;
            }
        }
        return hasResult;
    }

    private static bool Emit(
        ILGenerator il,
        Instruction instruction,
        Label[] labels,
        LocalBuilder result,
        LocalBuilder temporary)
    {
        switch (instruction.Code)
        {
            case OpCode.PushConstant when instruction.Data is long integer:
                il.Emit(OpCodes.Ldc_I8, integer);
                return true;
            case OpCode.PushConstant when instruction.Data is int integer:
                il.Emit(OpCodes.Ldc_I8, (long)integer);
                return true;
            case OpCode.PushConstant when instruction.Data is bool boolean:
                il.Emit(OpCodes.Ldc_I8, boolean ? 1L : 0L);
                return true;
            case OpCode.LoadGlobal:
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldc_I4, instruction.Operand);
                il.Emit(OpCodes.Ldelem_I8);
                return true;
            case OpCode.StoreGlobal:
                il.Emit(OpCodes.Stloc, temporary);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldc_I4, instruction.Operand);
                il.Emit(OpCodes.Ldloc, temporary);
                il.Emit(OpCodes.Stelem_I8);
                return true;
            case OpCode.Duplicate:
                il.Emit(OpCodes.Dup);
                return true;
            case OpCode.Pop:
                il.Emit(OpCodes.Pop);
                return true;
            case OpCode.SetResult:
                il.Emit(OpCodes.Stloc, result);
                return true;
            case OpCode.Unary:
                return EmitUnary(il, (BytecodeUnaryOperator)instruction.Operand);
            case OpCode.Binary:
                return EmitBinary(il, (BytecodeBinaryOperator)instruction.Operand);
            case OpCode.Jump:
                il.Emit(OpCodes.Br, labels[instruction.Operand]);
                return true;
            case OpCode.JumpIfFalse:
                il.Emit(OpCodes.Brfalse, labels[instruction.Operand]);
                return true;
            case OpCode.Return:
                il.Emit(OpCodes.Ldloc, result);
                il.Emit(OpCodes.Ret);
                return true;
            default:
                return false;
        }
    }

    private static bool EmitUnary(ILGenerator il, BytecodeUnaryOperator operation)
    {
        if (operation == BytecodeUnaryOperator.Identity) return true;
        if (operation != BytecodeUnaryOperator.Negate) return false;
        il.Emit(OpCodes.Neg);
        return true;
    }

    private static bool EmitBinary(ILGenerator il, BytecodeBinaryOperator operation)
    {
        switch (operation)
        {
            case BytecodeBinaryOperator.Add: il.Emit(OpCodes.Add_Ovf); return true;
            case BytecodeBinaryOperator.Subtract: il.Emit(OpCodes.Sub_Ovf); return true;
            case BytecodeBinaryOperator.Multiply: il.Emit(OpCodes.Mul_Ovf); return true;
            case BytecodeBinaryOperator.Divide: il.Emit(OpCodes.Div); return true;
            case BytecodeBinaryOperator.Equal: il.Emit(OpCodes.Ceq); il.Emit(OpCodes.Conv_I8); return true;
            case BytecodeBinaryOperator.NotEqual:
                il.Emit(OpCodes.Ceq);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Ceq);
                il.Emit(OpCodes.Conv_I8);
                return true;
            case BytecodeBinaryOperator.And: il.Emit(OpCodes.And); return true;
            case BytecodeBinaryOperator.Or: il.Emit(OpCodes.Or); return true;
            case BytecodeBinaryOperator.Less: il.Emit(OpCodes.Clt); il.Emit(OpCodes.Conv_I8); return true;
            case BytecodeBinaryOperator.Greater: il.Emit(OpCodes.Cgt); il.Emit(OpCodes.Conv_I8); return true;
            case BytecodeBinaryOperator.LessOrEqual:
                il.Emit(OpCodes.Cgt);
                EmitBooleanNot(il);
                return true;
            case BytecodeBinaryOperator.GreaterOrEqual:
                il.Emit(OpCodes.Clt);
                EmitBooleanNot(il);
                return true;
            default:
                return false;
        }
    }

    private static void EmitBooleanNot(ILGenerator il)
    {
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ceq);
        il.Emit(OpCodes.Conv_I8);
    }
}
