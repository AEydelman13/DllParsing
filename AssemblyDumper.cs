using System;
using System.IO;
using System.Reflection;
using System.Text;

public static class AssemblyDumper
{
    public static void Dump(string dllPath, string outPath)
    {
        // ReflectionOnly не блокирует файл и не тянет зависимости в текущий AppDomain
        Assembly asm = Assembly.ReflectionOnlyLoadFrom(dllPath);

        StringBuilder sb = new StringBuilder();
        sb.AppendLine("=== Assembly: " + asm.FullName);
        sb.AppendLine("Location: " + asm.Location);
        sb.AppendLine();

        Type[] types;
        try
        {
            types = asm.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            // Берём те типы, что загрузились, а ошибки пишем в конец дампа
            types = ex.Types;
            sb.AppendLine();
            sb.AppendLine("=== НЕ ЗАГРУЗИЛОСЬ " + ex.LoaderExceptions.Length + " типов:");
            foreach (Exception le in ex.LoaderExceptions)
                sb.AppendLine("    " + le.Message);
        }


        foreach (Type t in types)
        {
            sb.AppendLine("=== Type: " + t.FullName);
            sb.AppendLine("    Base: " + (t.BaseType != null ? t.BaseType.FullName : "(null)"));
            if (t.IsEnum)
            {
                FieldInfo[] enumFields = t.GetFields(BindingFlags.Public | BindingFlags.Static);
                foreach (FieldInfo f in enumFields)
                    sb.AppendLine("    " + f.Name + " = " + f.GetRawConstantValue());
                continue;
            }

            // Интерфейсы
            Type[] ifaces = t.GetInterfaces();
            if (ifaces.Length > 0)
            {
                sb.Append("    Implements: ");
                for (int i = 0; i < ifaces.Length; i++)
                {
                    sb.Append(ifaces[i].FullName);
                    if (i < ifaces.Length - 1) sb.Append(", ");
                }
                sb.AppendLine();
            }

            // Поля (включая приватные и статические)
            foreach (FieldInfo f in t.GetFields(BindingFlags.Instance | BindingFlags.Static |
                                                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                sb.AppendLine("    Field: " + (f.IsStatic ? "static " : "") + f.FieldType.Name + " " + f.Name);
            }

            // Свойства
            foreach (PropertyInfo p in t.GetProperties(BindingFlags.Instance | BindingFlags.Static |
                                                       BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                sb.AppendLine("    Property: " + p.PropertyType.Name + " " + p.Name +
                              " { " + (p.CanRead ? "get; " : "") + (p.CanWrite ? "set; " : "") + "}");
            }

            // События
            foreach (EventInfo e in t.GetEvents(BindingFlags.Instance | BindingFlags.Static |
                                                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                sb.AppendLine("    Event: " + e.EventHandlerType.Name + " " + e.Name);
            }

            // Конструкторы и методы
            foreach (MethodInfo m in t.GetMethods(BindingFlags.Instance | BindingFlags.Static |
                                                  BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                sb.AppendLine("    Method: " + Signature(m));
            }
            foreach (ConstructorInfo c in t.GetConstructors(BindingFlags.Instance | BindingFlags.Static |
                                                            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                sb.AppendLine("    Ctor: " + (c.IsStatic ? "static " : "") + BuildParams(t.Name, c.GetParameters()));
            }

            sb.AppendLine();
        }

        File.WriteAllText(outPath, sb.ToString(), Encoding.UTF8);
    }

    private static string Signature(MethodInfo m)
    {
        string acc = m.IsPublic ? "public " : (m.IsAssembly ? "internal " : (m.IsPrivate ? "private " : "protected "));
        if (m.IsStatic) acc += "static ";
        if (m.IsVirtual && !m.IsFinal && !m.DeclaringType.IsInterface) acc += "virtual ";
        if (m.IsAbstract) acc += "abstract ";

        StringBuilder sb = new StringBuilder();
        sb.Append(acc);
        sb.Append(m.ReturnType.Name).Append(' ');
        sb.Append(m.Name).Append('(');
        ParameterInfo[] pars = m.GetParameters();
        for (int i = 0; i < pars.Length; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append(pars[i].ParameterType.Name).Append(' ').Append(pars[i].Name);
        }
        sb.Append(')');
        return sb.ToString();
    }

    private static string BuildParams(string name, ParameterInfo[] pars)
    {
        StringBuilder sb = new StringBuilder(name).Append('(');
        for (int i = 0; i < pars.Length; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append(pars[i].ParameterType.Name).Append(' ').Append(pars[i].Name);
        }
        sb.Append(')');
        return sb.ToString();
    }
}
