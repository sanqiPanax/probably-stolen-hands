using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

// Minimal IL disassembler for a Unity Mono game assembly (probably-stolen-hands).
// Usage: ilprobe --asm <assembly.dll> <TypeFullName> <MethodName> [more pairs...]
// Resolves all metadata tokens (calls / field accesses / types) to real names,
// which is what we need in order to see WHICH game API a piece of logic uses.
internal static class Program
{
    private static string GameData = @"E:\steam\steamapps\common\Probably Stolen\Probably Stolen_Data\Managed";

    private static readonly Dictionary<short, OpCode> OpMap = BuildOpMap();

    private static Dictionary<short, OpCode> BuildOpMap()
    {
        var map = new Dictionary<short, OpCode>();
        foreach (var f in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (f.FieldType != typeof(OpCode)) continue;
            var op = (OpCode)f.GetValue(null);
            map[op.Value] = op;
        }
        return map;
    }

    private static void Main(string[] args)
    {
        // --asm <path> picks the assembly; everything else is resolved from its folder.
        var asmPath = Path.Combine(GameData, "Assembly-CSharp.dll");
        var rest = args.ToList();
        var ai = rest.IndexOf("--asm");
        if (ai >= 0 && ai + 1 < rest.Count)
        {
            asmPath = Path.GetFullPath(rest[ai + 1]);
            GameData = Path.GetDirectoryName(asmPath);
            rest.RemoveRange(ai, 2);
        }
        args = rest.ToArray();

        AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
        {
            var simple = new AssemblyName(e.Name).Name + ".dll";
            var p = Path.Combine(GameData, simple);
            return File.Exists(p) ? Assembly.LoadFrom(p) : null;
        };

        var asm = Assembly.LoadFrom(asmPath);
        Type[] types;
        try { types = asm.GetTypes(); }
        catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray(); }

        // Callers mode: scan every method body in the assembly for a call/newobj/field access
        // whose resolved name contains the needle. Answers "who sets X?" definitively.
        if (args.Length >= 2 && args[0] == "--callers")
        {
            string needle = args[1];
            const BindingFlags AF = BindingFlags.Public | BindingFlags.NonPublic |
                                    BindingFlags.Instance | BindingFlags.Static |
                                    BindingFlags.DeclaredOnly;
            int hits = 0;
            foreach (var t in types)
            {
                if (t == null) continue;
                IEnumerable<MethodBase> ms;
                try
                {
                    ms = t.GetMethods(AF).Cast<MethodBase>()
                          .Concat(t.GetConstructors(AF).Cast<MethodBase>());
                }
                catch { continue; }
                foreach (var m in ms)
                {
                    MethodBody body;
                    try { body = m.GetMethodBody(); } catch { continue; }
                    if (body == null) continue;
                    byte[] il;
                    try { il = body.GetILAsByteArray(); } catch { continue; }
                    if (il == null) continue;
                    foreach (var ins in Walk(il))
                    {
                        if (ins.op.OperandType != OperandType.InlineMethod &&
                            ins.op.OperandType != OperandType.InlineTok &&
                            ins.op.OperandType != OperandType.InlineField) continue;
                        string r = Resolve(t.Module, ins.token, t);
                        if (r != null && r.Contains(needle))
                        {
                            Console.WriteLine("  " + Short(t) + "::" + m.Name + "  @IL_" +
                                              ins.off.ToString("X4") + "  ->  " + r);
                            hits++;
                        }
                    }
                }
            }
            Console.WriteLine("=== caller hits: " + hits);
            return;
        }

        // Dump mode: list ALL members (public + non-public) of one type, with accessibility.
        if (args.Length >= 2 && args[0] == "--dump")
        {
            var t = types.FirstOrDefault(x => x.FullName == args[1] || x.Name == args[1]);
            Console.WriteLine("########## " + args[1] + (t == null ? "   <<< NOT FOUND" : " -> " + t.FullName));
            if (t == null) return;
            const BindingFlags AF = BindingFlags.Public | BindingFlags.NonPublic |
                                    BindingFlags.Instance | BindingFlags.Static |
                                    BindingFlags.DeclaredOnly;
            foreach (var f in t.GetFields(AF).OrderBy(x => x.Name))
                Console.WriteLine("  F  " + Acc(f) + Sig(f.FieldType) + " " + f.Name +
                                  (f.IsLiteral ? "  = " + f.GetRawConstantValue() : ""));
            foreach (var p in t.GetProperties(AF).OrderBy(x => x.Name))
                Console.WriteLine("  P  " + Acc2(p) + Sig(p.PropertyType) + " " + p.Name +
                                  (p.GetMethod != null ? " get:" + Acc(p.GetMethod) : "") +
                                  (p.SetMethod != null ? " set:" + Acc(p.SetMethod) : ""));
            foreach (var m in t.GetMethods(AF).Where(x => !x.IsSpecialName).OrderBy(x => x.Name))
                Console.WriteLine("  M  " + Acc(m) + Sig(m.ReturnType) + " " + m.Name + "(" +
                                  string.Join(", ", m.GetParameters().Select(x => Sig(x.ParameterType) + " " + x.Name)) + ")");
            return;
        }

        // Search mode: scan EVERY type and member (public + non-public) for a name pattern.
        // The shipped sts2.xml only documents members that carry doc comments, so it cannot
        // prove a member is absent -- this can.
        if (args.Length >= 2 && args[0] == "--search")
        {
            var rx = new System.Text.RegularExpressions.Regex(args[1],
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            const BindingFlags AF = BindingFlags.Public | BindingFlags.NonPublic |
                                    BindingFlags.Instance | BindingFlags.Static |
                                    BindingFlags.DeclaredOnly;
            int n = 0;
            foreach (var t in types)
            {
                if (t == null) continue;
                if (rx.IsMatch(t.Name) || (t.FullName != null && rx.IsMatch(t.FullName)))
                {
                    Console.WriteLine("TYPE  " + t.FullName);
                    n++;
                }
                foreach (var m in t.GetMembers(AF))
                {
                    if (rx.IsMatch(m.Name))
                    {
                        string kind = m.MemberType.ToString();
                        string extra = "";
                        try
                        {
                            if (m is PropertyInfo pi) extra = Sig(pi.PropertyType);
                            else if (m is FieldInfo fi) extra = Sig(fi.FieldType);
                            else if (m is MethodInfo mi) extra = Sig(mi.ReturnType) + "(" +
                                string.Join(",", mi.GetParameters().Select(p => Sig(p.ParameterType))) + ")";
                        }
                        catch { }
                        Console.WriteLine("  " + kind.PadRight(8) + " " + Short(t) + "::" + m.Name + "   " + extra);
                        n++;
                    }
                }
            }
            Console.WriteLine("=== matches: " + n);
            return;
        }

        for (int i = 0; i + 1 < args.Length; i += 2)
        {
            string typeName = args[i];
            string methodName = args[i + 1];
            var t = types.FirstOrDefault(x => x.FullName == typeName);
            Console.WriteLine();
            Console.WriteLine("########## " + typeName + " :: " + methodName +
                              (t == null ? "   <<< TYPE NOT FOUND" : ""));
            if (t == null) continue;
            DumpAll(t, methodName);
        }
    }

    private static void DumpAll(Type t, string methodName)
    {
        const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic |
                               BindingFlags.Instance | BindingFlags.Static |
                               BindingFlags.DeclaredOnly;
        List<MethodBase> methods = t.GetMethods(F).Where(m => m.Name == methodName).Cast<MethodBase>().ToList();
        if (methodName == ".ctor" || methodName == ".cctor")
            methods = t.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic |
                                        BindingFlags.Instance | BindingFlags.Static).Cast<MethodBase>().ToList();

        if (methods.Count == 0)
        {
            // maybe it's a state machine: <MethodName>d__N.MoveNext
            Console.WriteLine("  (no direct method; nested state machines follow)");
            foreach (var nested in t.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
            {
                Console.WriteLine("  --- nested " + nested.Name);
                DumpAll(nested, methodName);
            }
            return;
        }

        foreach (var m in methods)
        {
            Console.WriteLine("  --- " + (m is MethodInfo mi0 ? Sig(mi0.ReturnType) : "void") + " " + m.Name + "(" +
                string.Join(", ", m.GetParameters().Select(p => Sig(p.ParameterType) + " " + p.Name)) +
                ")  [static=" + m.IsStatic + "]");
            var body = m.GetMethodBody();
            if (body != null)
            {
                var il = body.GetILAsByteArray();
                Disasm(m, il, t);
            }
            else
            {
                Console.WriteLine("      (no IL body)");
            }

            // Async / iterator methods keep their real logic in a compiler-generated
            // state machine. Follow it so we can actually read the body.
            var smAttr = m.GetCustomAttribute<System.Runtime.CompilerServices.AsyncStateMachineAttribute>();
            if (smAttr != null)
            {
                var smType = smAttr.StateMachineType;
                Console.WriteLine("      >>> async state machine: " + Short(smType));
                var moveNext = smType.GetMethod("MoveNext",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                var smBody = moveNext?.GetMethodBody();
                if (smBody != null)
                    Disasm(moveNext, smBody.GetILAsByteArray(), smType);
                else
                    Console.WriteLine("      (no MoveNext body)");
            }
        }
    }

    private static void Disasm(MethodBase owner, byte[] il, Type declaring)
    {
        var mod = declaring.Module;
        int pos = 0;
        while (pos < il.Length)
        {
            int start = pos;
            byte b = il[pos++];
            short key = b;
            if (b == 0xFE)
            {
                if (pos >= il.Length) break;
                key = (short)(0xFE00 | il[pos++]);
            }
            if (!OpMap.TryGetValue(key, out var op))
            {
                Console.WriteLine("      IL_" + start.ToString("X4") + ": <unknown opcode 0x" + key.ToString("X4") + ">");
                return;
            }

            int operandSize = OperandSize(op.OperandType);
            if (op.OperandType == OperandType.InlineSwitch)
            {
                int n = BitConverter.ToInt32(il, pos);
                operandSize = 4 + 4 * n;
            }

            string operandText = "";
            if (op.OperandType == OperandType.InlineMethod ||
                op.OperandType == OperandType.InlineField ||
                op.OperandType == OperandType.InlineType ||
                op.OperandType == OperandType.InlineTok ||
                op.OperandType == OperandType.InlineString)
            {
                int tok = BitConverter.ToInt32(il, pos);
                operandText = Resolve(mod, tok, declaring);
            }
            else if (operandSize > 0 && pos + operandSize <= il.Length)
            {
                operandText = BitConverter.ToString(il, pos, Math.Min(operandSize, 4));
            }

            Console.WriteLine("      IL_" + start.ToString("X4") + ": " + op.Name.PadRight(14) + " " + operandText);
            pos += operandSize;
        }
    }

    private static string Resolve(Module mod, int tok, Type declaring)
    {
        try
        {
            var m = mod.ResolveMember(tok);
            if (m is MethodBase mb)
                return Sig(mb is MethodInfo mi ? mi.ReturnType : typeof(void)) + " " +
                       (mb.DeclaringType != null ? Short(mb.DeclaringType) + "::" : "") + mb.Name + "(" +
                       string.Join(", ", mb.GetParameters().Select(p => Sig(p.ParameterType))) + ")";
            if (m is FieldInfo fi)
                return Sig(fi.FieldType) + " " +
                       (fi.DeclaringType != null ? Short(fi.DeclaringType) + "::" : "") + fi.Name;
            if (m is Type ty)
                return "typeof " + Short(ty);
            return m.ToString();
        }
        catch (Exception e)
        {
            return "<unresolved tok 0x" + tok.ToString("X8") + " : " + e.GetType().Name + ">";
        }
    }

    private readonly struct Ins
    {
        public readonly int off;
        public readonly OpCode op;
        public readonly int token;
        public Ins(int off, OpCode op, int token) { this.off = off; this.op = op; this.token = token; }
    }

    // Walk IL into (offset, opcode, raw operand) triples. Only the operand word is
    // captured; the decoder is the same one Disasm uses.
    private static IEnumerable<Ins> Walk(byte[] il)
    {
        int pos = 0;
        while (pos < il.Length)
        {
            int start = pos;
            byte b = il[pos++];
            short key = b;
            if (b == 0xFE)
            {
                if (pos >= il.Length) yield break;
                key = (short)(0xFE00 | il[pos++]);
            }
            if (!OpMap.TryGetValue(key, out var op)) yield break;

            int operandSize = OperandSize(op.OperandType);
            if (op.OperandType == OperandType.InlineSwitch)
            {
                if (pos + 4 > il.Length) yield break;
                int n = BitConverter.ToInt32(il, pos);
                operandSize = 4 + 4 * n;
            }
            int tok = 0;
            if (operandSize >= 4 && pos + 4 <= il.Length)
                tok = BitConverter.ToInt32(il, pos);
            yield return new Ins(start, op, tok);
            pos += operandSize;
        }
    }

    private static string Acc(FieldInfo f) =>
        f.IsPublic ? "public " : f.IsPrivate ? "private " : f.IsFamily ? "protected " :
        f.IsAssembly ? "internal " : "protected-internal ";

    private static string Acc(MethodBase m) =>
        m.IsPublic ? "public " : m.IsPrivate ? "private " : m.IsFamily ? "protected " :
        m.IsAssembly ? "internal " : "protected-internal ";

    private static string Acc2(PropertyInfo p) =>
        (p.GetMethod ?? p.SetMethod) is MethodBase m ? Acc(m) : "? ";

    private static string Short(Type t)
    {
        if (t == null) return "?";
        if (!t.IsGenericType) return t.Name;
        return t.Name.Split('`')[0] + "<" +
               string.Join(",", t.GetGenericArguments().Select(Short)) + ">";
    }

    private static string Sig(Type t)
    {
        if (t == null) return "?";
        if (t.IsArray) return Sig(t.GetElementType()) + "[]";
        if (!t.IsGenericType) return t.Name;
        return t.Name.Split('`')[0] + "<" + string.Join(",", t.GetGenericArguments().Select(Sig)) + ">";
    }

    private static int OperandSize(OperandType ot)
    {
        switch (ot)
        {
            case OperandType.InlineNone: return 0;
            case OperandType.ShortInlineVar:
            case OperandType.ShortInlineI:
            case OperandType.ShortInlineBrTarget: return 1;
            case OperandType.InlineVar: return 2;
            case OperandType.InlineI:
            case OperandType.InlineBrTarget:
            case OperandType.InlineField:
            case OperandType.InlineMethod:
            case OperandType.InlineSig:
            case OperandType.InlineString:
            case OperandType.InlineTok:
            case OperandType.InlineType:
            case OperandType.ShortInlineR: return 4;
            case OperandType.InlineI8:
            case OperandType.InlineR: return 8;
            case OperandType.InlineSwitch: return 4;
            default: return 4;
        }
    }
}
