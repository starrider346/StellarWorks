using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace StellarWorks.Game.Internal
{
    internal static class PatchTargets
    {
        private static readonly Lazy<MethodInfo> ReadInstructions = new(() => Method(typeof(PatchProcessor),
            "GetOriginalInstructions", typeof(List<CodeInstruction>), typeof(MethodBase), typeof(ILGenerator)));
        private static readonly Lazy<FieldInfo> InstructionLabels = new(() =>
            Field(typeof(CodeInstruction), "labels", typeof(List<Label>)));

        internal static List<CodeInstruction> OriginalCode(MethodInfo target) =>
            (List<CodeInstruction>)ReadInstructions.Value.Invoke(null, new object?[] { target, null })!;

        internal static bool HasLabel(CodeInstruction instruction, object label) =>
            ((IList)InstructionLabels.Value.GetValue(instruction)!).Contains(label);

        internal static MethodInfo Method(Type type, string name, Type result, params Type[] parameters)
        {
            var method = AccessTools.DeclaredMethod(type, name, parameters);
            if (method == null || method.DeclaringType != type || method.ReturnType != result)
            {
                throw new MissingMethodException(type.FullName, Signature(name, result, parameters));
            }

            return method;
        }

        internal static MethodInfo Generated(Type type, string namePrefix, Type result, params Type[] parameters) =>
            AccessTools.GetDeclaredMethods(type).SingleOrDefault(method =>
                method.Name.StartsWith(namePrefix, StringComparison.Ordinal) && method.ReturnType == result &&
                method.GetParameters().Select(parameter => parameter.ParameterType).SequenceEqual(parameters)) ??
            throw new MissingMethodException(type.FullName, Signature(namePrefix + "*", result, parameters));

        internal static MethodInfo Getter(Type type, string name, Type result)
        {
            var method = AccessTools.DeclaredPropertyGetter(type, name);
            if (method == null || method.DeclaringType != type || method.ReturnType != result ||
                method.GetParameters().Length != 0)
            {
                throw new MissingMemberException(type.FullName, $"{name}: {result.FullName}");
            }

            return method;
        }

        internal static FieldInfo Field(Type type, string name, Type fieldType)
        {
            var field = AccessTools.DeclaredField(type, name);
            if (field == null || field.DeclaringType != type || field.FieldType != fieldType)
            {
                throw new MissingFieldException(type.FullName, $"{name}: {fieldType.FullName}");
            }

            return field;
        }

        internal static int UniqueCall(IReadOnlyList<CodeInstruction> code, MethodInfo target)
        {
            var index = -1;
            for (var offset = 0; offset < code.Count; offset++)
            {
                if (!code[offset].Calls(target))
                {
                    continue;
                }
                if (index >= 0)
                {
                    throw new InvalidOperationException($"Expected one native call to {target}, found more than one.");
                }

                index = offset;
            }
            return index >= 0 ? index : throw new InvalidOperationException($"The native call to {target} is missing.");
        }

        private static string Signature(string name, Type result, IEnumerable<Type> parameters) =>
            $"{name}({string.Join(", ", parameters.Select(type => type.FullName))}) -> {result.FullName}";
    }
}
