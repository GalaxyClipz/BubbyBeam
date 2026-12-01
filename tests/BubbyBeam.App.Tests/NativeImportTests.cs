using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace BubbyBeam.App.Tests;

/// <summary>
/// Guards against a real crash: ToUnicode was imported without CharSet.Unicode, so .NET passed a 1-byte-per-char
/// buffer and Windows wrote 2-byte chars into it. Typing in a framed app corrupted the heap (exit 0xC0000374).
/// </summary>
public class NativeImportTests
{
    [Fact]
    public void Every_import_with_a_text_buffer_is_unicode()
    {
        var bad = new List<string>();
        foreach (var type in typeof(App).Assembly.GetTypes())
            foreach (var m in type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                var imp = m.GetCustomAttribute<DllImportAttribute>();
                if (imp == null) continue;
                bool text = m.GetParameters().Any(p => p.ParameterType == typeof(char[]) || p.ParameterType == typeof(StringBuilder) || p.ParameterType == typeof(string));
                // GetProcAddress only exists as ANSI.
                if (text && imp.CharSet != CharSet.Unicode && m.Name != "GetProcAddress") bad.Add($"{type.Name}.{m.Name}");
            }
        Assert.Empty(bad);
    }
}
