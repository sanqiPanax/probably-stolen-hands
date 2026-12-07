using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

// Read-only inventory of a Unity Mono game assembly: types, methods, fields.
// Used to produce the numbers quoted in docs/ (e.g. "PlayerStore has 208 methods").
//
// Usage:
//   typescan <managedDir> --types <regex> [--limit N]
//   typescan <managedDir> --methods <typeRegex> <methodRegex> [--limit N]
//   typescan <managedDir> --fields  <typeRegex> <fieldRegex>  [--limit N]
//
// <managedDir> is the game's managed folder, e.g.
//   E:\steam\steamapps\common\Probably Stolen\Probably Stolen_Data\Managed
internal static class Program
{
    private static string _managed = "";

    /// <summary>Render a type with its generic arguments — ``List`1`` alone hides the element type,
    /// which is exactly what matters when guessing where a collection's items live.</summary>
    private static string N(Type t)
    {
        if (t == null) return "?";
        if (t.IsArray) return N(t.GetElementType()) + "[]";
        if (t.IsByRef) return N(t.GetElementType()) + "&";
        if (t.IsGenericType)
        {
            var name = t.Name;
            var tick = name.IndexOf('`');
            if (tick > 0) name = name.Substring(0, tick);
            var args = string.Join(", ", t.GetGenericArguments().Select(N));
            return $"{name}<{args}>";
        }
        return t.Name;
    }

    private static void Main(string[] args)
    {
        if (args.Length < 2)
        {
            Console.WriteLine("usage: typescan <managedDir> --types|--methods|--fields <regex> [<regex2>] [--limit N]");
            return;
        }

        _managed = Path.GetFullPath(args[0]);
        var rest = args.Skip(1).ToArray();

        // Optional: inspect a mod DLL instead of the game assembly.
        var asmName = "Assembly-CSharp.dll";
        var asmIdx = Array.IndexOf(rest, "--asm");
        if (asmIdx >= 0 && asmIdx + 1 < rest.Length)
        {
            asmName = rest[asmIdx + 1];
            rest = rest.Where((_, i) => i != asmIdx && i != asmIdx + 1).ToArray();
        }

        AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
        {
            var simple = new AssemblyName(e.Name).Name + ".dll";
            var p = Path.Combine(_managed, simple);
            if (File.Exists(p)) return Assembly.LoadFrom(p);
            // mod DLLs reference the game assemblies, which live in the game's Managed folder
            var gameManaged = Environment.GetEnvironmentVariable("PS_GAME_MANAGED")
                              ?? @"E:\steam\steamapps\common\Probably Stolen\Probably Stolen_Data\Managed";
            var q = Path.Combine(gameManaged, simple);
            return File.Exists(q) ? Assembly.LoadFrom(q) : null;
        };

        var asm = Assembly.LoadFrom(Path.Combine(_managed, asmName));
        Type[] types;
        try { types = asm.GetTypes(); }
        catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray(); }

        var mode = rest[0];
        var lim = 200;
        var limIdx = Array.IndexOf(rest, "--limit");
        if (limIdx >= 0 && limIdx + 1 < rest.Length) lim = int.Parse(rest[limIdx + 1]);

        const BindingFlags AF = BindingFlags.Public | BindingFlags.NonPublic |
                                BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        if (mode == "--types")
        {
            var re = new Regex(rest.Length > 1 ? rest[1] : ".", RegexOptions.IgnoreCase);
            var hits = types.Where(t => t != null && re.IsMatch(t.FullName ?? t.Name))
                            .OrderBy(t => t.FullName).Take(lim).ToList();
            Console.WriteLine($"TYPES total={types.Length} matched={hits.Count}");
            foreach (var t in hits)
            {
                int m = 0, f = 0;
                try { m = t.GetMethods(AF).Length; } catch { }
                try { f = t.GetFields(AF).Length; } catch { }
                var bt = t.BaseType != null ? " : " + N(t.BaseType) : "";
                Console.WriteLine($"{t.FullName}{bt}  [methods={m} fields={f}]");
            }
        }
        else if (mode == "--methods" || mode == "--fields")
        {
            var tre = new Regex(rest.Length > 1 ? rest[1] : ".", RegexOptions.IgnoreCase);
            var mre = new Regex(rest.Length > 2 ? rest[2] : ".", RegexOptions.IgnoreCase);
            int count = 0;
            foreach (var t in types.Where(t => t != null && tre.IsMatch(t.FullName ?? t.Name))
                                   .OrderBy(t => t.FullName))
            {
                IEnumerable<MemberInfo> ms;
                try
                {
                    ms = mode == "--methods"
                        ? t.GetMethods(AF).Cast<MemberInfo>()
                        : t.GetFields(AF).Cast<MemberInfo>();
                }
                catch { continue; }

                foreach (var m in ms)
                {
                    if (!mre.IsMatch(m.Name)) continue;
                    if (count >= lim) break;
                    if (m is MethodInfo mi)
                    {
                        var ps = string.Join(", ", mi.GetParameters().Select(p => N(p.ParameterType) + " " + p.Name));
                        Console.WriteLine($"{t.Name}.{mi.Name}({ps}) -> {N(mi.ReturnType)}");
                    }
                    else
                    {
                        var fi = (FieldInfo)m;
                        Console.WriteLine($"{t.Name}.{fi.Name} : {N(fi.FieldType)}");
                    }
                    count++;
                }
            }
            Console.WriteLine($"MATCHED={count}");
        }
    }
}
