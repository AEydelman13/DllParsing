using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace DllDump
{
    class Program
    {
        static readonly int maxLinesPerPart = 1000; // строк в одной части файла
        static readonly bool includeNonPublic = false; // private не нужен
        static string srcDir;
        static string outDir;

        static void Main(string[] args)
        {
            srcDir = args.Length > 0 ? args[0]
                : @"C:\Program Files\Topomatic Robur Genplan 16.0";
            outDir = args.Length > 1 ? args[1]
                : @"D:\Utils\Выжимки для ИИ\RoburParsing";
            if (!Directory.Exists(srcDir))
            {
                Console.WriteLine("Папка не найдена: " + srcDir);
                return;
            }
            Directory.CreateDirectory(outDir);

            AppDomain.CurrentDomain.ReflectionOnlyAssemblyResolve += ResolveOnly;

            var files = Directory.GetFiles(srcDir, "Topomatic*.dll")
                .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var readme = new StringBuilder();
            readme.AppendLine("# Выжимки API — Topomatic Robur Genplan 16.0");
            readme.AppendLine();
            readme.AppendLine("| Сборка | Типов | Ошибка |");
            readme.AppendLine("|---|---|---|");

            foreach (var f in files)
            {
                string shortName = Path.GetFileName(f);
                Console.Write(shortName + " ... ");
                string error = "";
                int typeCount = 0;
                try
                {
                    var asm = Assembly.ReflectionOnlyLoadFrom(f);
                    typeCount = DumpAssembly(asm);
                }
                catch (Exception ex)
                {
                    error = ex.GetType().Name + ": " + ex.Message;
                }
                Console.WriteLine(typeCount + " типов" +
                    (error.Length > 0 ? " | " + error : ""));
                readme.AppendLine("| " + shortName + " | " + typeCount +
                    " | " + error.Replace("|", "/") + " |");
            }

            File.WriteAllText(Path.Combine(outDir, "README.md"),
                readme.ToString(), Encoding.UTF8);
            Console.WriteLine("Готово. Каталог: " + outDir);
        }

        // зависимости ищем в той же папке (reflection-only)
        static Assembly ResolveOnly(object sender, ResolveEventArgs args)
        {
            string simple = new AssemblyName(args.Name).Name;
            string p = Path.Combine(srcDir, simple + ".dll");
            if (File.Exists(p)) return Assembly.ReflectionOnlyLoadFrom(p);
            p = Path.Combine(srcDir, simple + ".exe");
            if (File.Exists(p)) return Assembly.ReflectionOnlyLoadFrom(p);
            try { return Assembly.ReflectionOnlyLoad(args.Name); } catch { }
            return null;
        }


        // ---------- сборка ----------

        static int DumpAssembly(Assembly asm)
        {
            string name = asm.GetName().Name;
            var pw = new PartWriter(outDir, name, maxLinesPerPart);

            pw.W("// " + name + ", версия " + asm.GetName().Version);

            Type[] types;
            try { types = asm.GetTypes(); }
            catch (ReflectionTypeLoadException ex)
            {
                types = ex.Types.Where(t => t != null).ToArray();
                pw.W("// частично: не загрузились " +
                    (ex.Types.Length - types.Length) + " типов");
            }

            var byNs = types.Where(IsInteresting)
                .GroupBy(t => t.Namespace ?? "")
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);

            foreach (var ns in byNs)
            {
                pw.W("");
                pw.W("=== namespace " + ns.Key + " ===");
                foreach (var t in ns.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase))
                    DumpType(pw, t);
            }

            pw.Close();
            return types.Count(IsInteresting);
        }

        static bool IsInteresting(Type t)
        {
            if (t.Name.Length == 0 || t.Name[0] == '<') return false; // компиляторные
            if (t.IsNested) return t.IsNestedPublic;
            return t.IsPublic;
        }

        // ---------- тип ----------

        static void DumpType(PartWriter pw, Type t)
        {
            pw.W("");
            try
            {
                pw.W(TypeHeader(t));

                if (t.IsEnum)
                {
                    if (t.IsEnum)
                    {
                        // Enum.Parse/GetNames исполняют код — в ReflectionOnly запрещено.
                        // Значения читаем из метаданных: статические literal-поля.
                        try
                        {
                            foreach (var f in t.GetFields(BindingFlags.Static | BindingFlags.Public)
                                .Where(f => f.IsLiteral))
                                pw.W("    " + f.Name + " = " + f.GetRawConstantValue());
                        }
                        catch (Exception ex)
                        {
                            pw.W("    // <не удалось прочитать значения enum: " + ex.Message + ">");
                        }
                        return;
                    }

                    return;
                }

                var flags = BindingFlags.Public | BindingFlags.Instance |
                            BindingFlags.Static | BindingFlags.DeclaredOnly |
                            BindingFlags.NonPublic;
                var ms = t.GetMembers(flags);

                // делегат — достаточно сигнатуры Invoke
                if (IsDelegate(t))
                {
                    var inv = t.GetMethod("Invoke");
                    if (inv != null) pw.W("    " + MethodSig(inv));
                    return;
                }

                foreach (var f in ms.OfType<FieldInfo>()
                    .Where(f => Show(f) && !f.IsSpecialName))
                    pw.W("    " + FieldSig(f));

                foreach (var c in ms.OfType<ConstructorInfo>().Where(Show))
                    pw.W("    " + CtorSig(t, c));

                foreach (var p in ms.OfType<PropertyInfo>()
                    .Where(p => p.CanRead || p.CanWrite))
                    pw.W("    " + PropSig(p));

                foreach (var e in ms.OfType<EventInfo>())
                    pw.W("    " + EventSig(e));

                foreach (var m in ms.OfType<MethodInfo>().Where(ShowMethod))
                    pw.W("    " + MethodSig(m));

                // вложенные публичные типы — просто имена
                foreach (var nt in t.GetNestedTypes(BindingFlags.Public)
                    .Where(IsInteresting))
                    pw.W("    nested: " + nt.Name);
            }
            catch (Exception ex)
            {
                pw.W("    // <не удалось прочитать члены: " + ex.Message + ">");
            }
        }

        static bool Show(MemberInfo m)
        {
            var mb = m as MethodBase;
            if (mb != null)
                return includeNonPublic || mb.IsPublic || mb.IsFamily ||
                       mb.IsFamilyOrAssembly;
            var fi = m as FieldInfo;
            if (fi != null)
                return includeNonPublic || fi.IsPublic || fi.IsFamily ||
                       fi.IsFamilyOrAssembly;
            return true;
        }

        static bool ShowMethod(MethodInfo m)
        {
            if (!Show(m)) return false;
            // доступ к свойствам и событиям уже выведен выше
            if (m.IsSpecialName)
            {
                string n = m.Name;
                if (n.StartsWith("get_") || n.StartsWith("set_") ||
                    n.StartsWith("add_") || n.StartsWith("remove_"))
                    return false;
            }
            return true;
        }

        // ---------- сигнатуры ----------

        static string TypeHeader(Type t)
        {
            var sb = new StringBuilder();
            sb.Append(VisType(t));
            if (t.IsInterface) sb.Append("interface ");
            else if (t.IsEnum) sb.Append("enum ");
            else if (t.IsValueType) sb.Append("struct ");
            else if (IsDelegate(t)) sb.Append("delegate ");
            else
            {
                if (t.IsAbstract && t.IsSealed) sb.Append("static ");
                else if (t.IsAbstract) sb.Append("abstract ");
                else if (t.IsSealed) sb.Append("sealed ");
                sb.Append("class ");
            }
            sb.Append(SimpleName(t));
            if (t.IsGenericTypeDefinition)
                sb.Append("<" + string.Join(", ",
                    t.GetGenericArguments().Select(a => a.Name).ToArray()) + ">");

            if (!t.IsEnum && !t.IsInterface && !IsDelegate(t))
            {
                var bt = t.BaseType;
                if (bt != null && bt != typeof(object) &&
                    bt != typeof(ValueType) && bt != typeof(Enum))
                    sb.Append(" : " + TypeName(bt));
            }
            return sb.ToString();
        }

        static string FieldSig(FieldInfo f)
        {
            var sb = new StringBuilder();
            sb.Append(Vis(f));
            if (f.IsLiteral) sb.Append("const ");
            else if (f.IsStatic) sb.Append("static ");
            else if (f.IsInitOnly) sb.Append("readonly ");
            sb.Append(TypeName(f.FieldType)).Append(' ').Append(f.Name);
            if (f.IsLiteral)
            {
                try
                {
                    sb.Append(" = " + Convert.ToString(f.GetRawConstantValue(),
                    System.Globalization.CultureInfo.InvariantCulture));
                }
                catch { }
            }
            return sb.ToString();
        }

        static string CtorSig(Type t, ConstructorInfo c)
        {
            var sb = new StringBuilder();
            sb.Append(Vis(c));
            if (c.IsStatic) sb.Append("static ");
            sb.Append(SimpleName(t)).Append('(')
              .Append(Params(c.GetParameters())).Append(')');
            return sb.ToString();
        }

        static string MethodSig(MethodInfo m)
        {
            var sb = new StringBuilder();
            sb.Append(Vis(m));
            if (m.IsStatic) sb.Append("static ");
            else
            {
                if (m.IsAbstract) sb.Append("abstract ");
                else if (m.IsVirtual && !m.IsFinal) sb.Append("virtual ");
            }
            sb.Append(TypeName(m.ReturnType)).Append(' ');
            sb.Append(m.Name);
            if (m.IsGenericMethod) sb.Append("<...>");
            sb.Append('(').Append(Params(m.GetParameters())).Append(')');
            return sb.ToString();
        }

        static string PropSig(PropertyInfo p)
        {
            var sb = new StringBuilder();
            var g = p.GetGetMethod(true);
            var s = p.GetSetMethod(true);
            MethodBase acc = null;
            if (g != null && (g.IsPublic || g.IsFamily)) acc = g;
            else if (s != null && (s.IsPublic || s.IsFamily)) acc = s;
            if (acc != null) sb.Append(Vis(acc));
            sb.Append(TypeName(p.PropertyType)).Append(' ').Append(p.Name)
              .Append(" { ")
              .Append(g != null && (g.IsPublic || g.IsFamily) ? "get; " : "")
              .Append(s != null && (s.IsPublic || s.IsFamily) ? "set; " : "")
              .Append("}");
            return sb.ToString();
        }

        static string EventSig(EventInfo e)
        {
            var a = e.GetAddMethod(true);
            string vis = a != null && (a.IsPublic || a.IsFamily) ? "public " : "";
            return vis + "event " + TypeName(e.EventHandlerType) + " " + e.Name;
        }

        static string Params(ParameterInfo[] ps)
        {
            return string.Join(", ", ps.Select(P).ToArray());
        }

        static string P(ParameterInfo p)
        {
            string s = TypeName(p.ParameterType) + " " + p.Name;
            if (p.IsOptional)
            {
                try
                {
                    s += " = " + Convert.ToString(p.DefaultValue,
                    System.Globalization.CultureInfo.InvariantCulture);
                }
                catch { s += " = ..."; }
            }
            return s;
        }

        // ---------- имена и модификаторы ----------

        static string Vis(MemberInfo m)
        {
            var mb = m as MethodBase;
            if (mb != null)
            {
                if (mb.IsPublic) return "public ";
                if (mb.IsFamily) return "protected ";
                if (mb.IsFamilyOrAssembly) return "protected internal ";
                if (mb.IsAssembly) return "internal ";
                return "private ";
            }
            var fi = m as FieldInfo;
            if (fi != null)
            {
                if (fi.IsPublic) return "public ";
                if (fi.IsFamily) return "protected ";
                if (fi.IsFamilyOrAssembly) return "protected internal ";
                if (fi.IsAssembly) return "internal ";
                return "private ";
            }
            return "";
        }

        static string VisType(Type t)
        {
            if (t.IsNested)
                return t.IsNestedPublic ? "public " : "";
            return t.IsPublic ? "public " : "internal ";
        }

        static bool IsDelegate(Type t)
        {
            return typeof(MulticastDelegate).IsAssignableFrom(t) &&
                   t != typeof(MulticastDelegate);
        }

        static string SimpleName(Type t)
        {
            string n = t.Name;
            int i = n.IndexOf('`');
            if (i > 0) n = n.Substring(0, i);
            if (t.IsNested && t.DeclaringType != null)
                return SimpleName(t.DeclaringType) + "." + n;
            return n;
        }

        static string TypeName(Type t)
        {
            if (t == null) return "";
            if (t == typeof(void)) return "void";
            if (t.IsByRef) return TypeName(t.GetElementType());
            if (t.IsPointer) return TypeName(t.GetElementType()) + "*";
            if (t.IsArray) return TypeName(t.GetElementType()) + "[" +
                new string(',', t.GetArrayRank() - 1) + "]";
            if (t.IsGenericParameter) return t.Name;
            if (t.IsGenericType)
            {
                string n = SimpleName(t);
                if (t.IsGenericTypeDefinition) return n + "<...>";
                return n + "<" + string.Join(", ",
                    t.GetGenericArguments().Select(TypeName).ToArray()) + ">";
            }
            return t.IsNested ? SimpleName(t) : t.Name;
        }
    }

    // ---------- запись по частям ----------
    class PartWriter : IDisposable
    {
        readonly string dir, baseName;
        readonly int maxLines;
        int part = 1, count;
        StreamWriter w;

        public PartWriter(string dir, string baseName, int maxLines)
        {
            this.dir = dir; this.baseName = baseName; this.maxLines = maxLines;
            Open();
        }

        void Open()
        {
            string file = baseName + (part > 1 ? ".part" + part.ToString("000") : "")
                + ".txt";
            w = new StreamWriter(Path.Combine(dir, file), false, Encoding.UTF8);
            w.WriteLine("// " + file + " (часть " + part + ")");
            count = 1;
        }

        public void W(string line)
        {
            if (count >= maxLines) { w.Dispose(); part++; Open(); }
            w.WriteLine(line);
            count++;
        }

        public void Close()
        {
            if (w != null) { w.Dispose(); w = null; }
        }

        public void Dispose() { Close(); }
    }
}
