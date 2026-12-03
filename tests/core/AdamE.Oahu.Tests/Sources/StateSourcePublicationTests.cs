using System.Reflection;
using System.Reflection.Emit;
using Xunit;

namespace AdamE.Oahu.Tests.Sources;

// A scheduler can race the public operations, but cannot force a processor to reorder ordinary loads or stores.
// Check the compiled publication operations directly so this regression is detectable on any CI architecture.
public sealed class StateSourcePublicationTests
{
    private static readonly Dictionary<short, OpCode> InstructionCodes = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(field => (OpCode)field.GetValue(null)!)
        .ToDictionary(opcode => opcode.Value);

    [Fact]
    public void Write_stores_the_value_before_publishing_its_version_with_release_semantics()
    {
        var source = typeof(StateSource<int>);
        var write = source.GetMethod("Write", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.True(write is not null, "Expected to find the private StateSource.Write method.");

        Assert.Equal(
            [(OpCodes.Stfld, source, "_current"), (OpCodes.Ldflda, source, "_version"),
                (OpCodes.Call, typeof(Volatile), nameof(Volatile.Write))],
            PublicationInstructions(write));
    }

    [Fact]
    public void CurrentVersion_reads_the_version_with_acquire_semantics()
    {
        var source = typeof(StateSource<int>);
        var watched = source.GetInterfaceMap(typeof(IOahuWatchedState));
        var currentVersion = Array.FindIndex(watched.InterfaceMethods,
            method => method.Name == nameof(IOahuWatchedState.CurrentVersion));
        Assert.True(currentVersion >= 0, "Expected to find IOahuWatchedState.CurrentVersion in the interface map.");

        Assert.Equal(
            [(OpCodes.Ldflda, source, "_version"), (OpCodes.Call, typeof(Volatile), nameof(Volatile.Read))],
            PublicationInstructions(watched.TargetMethods[currentVersion]));
    }

    private static IEnumerable<(OpCode Code, Type? Owner, string Name)> PublicationInstructions(MethodInfo method)
    {
        using var reader = new BinaryReader(new MemoryStream(method.GetMethodBody()!.GetILAsByteArray()!));
        while (reader.BaseStream.Position < reader.BaseStream.Length)
        {
            var first = reader.ReadByte();
            var instruction = InstructionCodes[first == 0xfe ? (short)(0xfe00 | reader.ReadByte()) : first];
            if (instruction == OpCodes.Stfld || instruction == OpCodes.Ldflda || instruction == OpCodes.Call)
            {
                var member = method.Module.ResolveMember(
                    reader.ReadInt32(), method.DeclaringType!.GetGenericArguments(), genericMethodArguments: null)!;
                if (member.DeclaringType == typeof(Volatile) ||
                    (member.DeclaringType == method.DeclaringType && member.Name is "_current" or "_version"))
                {
                    yield return (instruction, member.DeclaringType, member.Name);
                }
            }
            else
            {
                // Skip the operand so a byte in a metadata token or constant cannot look like an instruction.
                var operandSize = instruction.OperandType switch
                {
                    OperandType.InlineNone => 0,
                    OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                    OperandType.InlineVar => 2,
                    OperandType.InlineI8 or OperandType.InlineR => 8,
                    // Switch has a count followed by that many four-byte branch offsets.
                    OperandType.InlineSwitch => sizeof(int) * reader.ReadInt32(),
                    _ => 4,
                };
                reader.BaseStream.Position += operandSize;
            }
        }
    }
}
