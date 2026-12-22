// "Clean" and "Shrink" in Filee.Core and Filee.Engines stay on this computer: no method of theirs (detectors, box mapping,
// size presets, OCR providers, the PDF scrub), nor any Filee.Core or Filee.Engines method they call (an interface or
// virtual call followed to every implementation in those two), reaches an HTTP client, a socket, a web request or a name
// lookup. Checked in the compiled IL, so a call added later fails here. What it doesn't see: the App side (the window,
// the shortcut, the clipboard), calls through delegates, and anything outside Filee's own two libraries.

using System.Reflection;
using System.Reflection.Emit;
using Filee.Core.Presets;
using Filee.Core.Redaction;
using Filee.Engines.Ocr;
using Filee.Engines.Pdf;

namespace Filee.Engines.Tests;

public class CleanNoNetworkTests
{
    private static readonly string[] Forbidden =
    [
        "System.Net.Http.", "System.Net.Sockets.Socket", "System.Net.Sockets.TcpClient", "System.Net.Sockets.UdpClient",
        "System.Net.Sockets.NetworkStream", "System.Net.WebRequest", "System.Net.HttpWebRequest", "System.Net.WebClient",
        "System.Net.Dns", "System.Net.WebSockets.", "System.Net.Mail.", "System.Net.NetworkInformation.Ping",
    ];

    /// <summary>The code of Clean and Shrink: whole namespaces, and the types of theirs in shared ones.</summary>
    private static IEnumerable<Type> Roots()
    {
        var core = typeof(CleanTool).Assembly.GetTypes()
            .Where(t => t.Namespace is "Filee.Core.Redaction" or "Filee.Core.Shrink");
        Type[] own =
        [
            typeof(CleanTool), typeof(PdfScrub), typeof(OcrProviders), typeof(WindowsOcr),
            typeof(TesseractOcrProvider), typeof(OcrLineConversion), typeof(BoxMapper),
        ];
        return core.Concat(own).Distinct();
    }

    private static readonly Dictionary<short, OpCode> OpCodesByValue = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => (OpCode)f.GetValue(null)!)
        .ToDictionary(o => o.Value);

    /// <summary>Every member a method's IL refers to (calls, fields, types, tokens).</summary>
    private static IEnumerable<MemberInfo> Referenced(MethodBase method)
    {
        var il = method.GetMethodBody()?.GetILAsByteArray();
        if (il is null)
            yield break;
        var module = method.Module;
        Type[]? typeArgs = method.DeclaringType?.IsGenericType == true ? method.DeclaringType.GetGenericArguments() : null;
        Type[]? methodArgs = method.IsGenericMethod ? method.GetGenericArguments() : null;
        for (var i = 0; i < il.Length;)
        {
            OpCode op;
            if (il[i] == 0xFE)
            {
                op = OpCodesByValue[(short)(0xFE00 | il[i + 1])];
                i += 2;
            }
            else
                op = OpCodesByValue[il[i++]];
            var size = op.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, i),
                _ => 4,
            };
            if (op.OperandType is OperandType.InlineMethod or OperandType.InlineField or OperandType.InlineType or OperandType.InlineTok)
            {
                MemberInfo? member = null;
                try
                {
                    member = module.ResolveMember(BitConverter.ToInt32(il, i), typeArgs, methodArgs);
                }
                catch (ArgumentException)
                {
                }
                if (member is not null)
                    yield return member;
            }
            i += size;
        }
    }

    private static string NameOf(MemberInfo member) => member switch
    {
        Type t => t.FullName ?? t.Name,
        _ => $"{member.DeclaringType?.FullName}.{member.Name}",
    };

    private static bool IsForbidden(MemberInfo member)
    {
        var types = new List<Type?> { member as Type ?? member.DeclaringType };
        if (member is FieldInfo field)
            types.Add(field.FieldType);
        if (member is MethodInfo method)
            types.Add(method.ReturnType);
        return types.OfType<Type>().Any(t => Forbidden.Any(f => (t.FullName ?? "").StartsWith(f, StringComparison.Ordinal)));
    }

    [Fact]
    public void Nothing_clean_or_shrink_runs_touches_the_network()
    {
        var filee = new[] { typeof(CleanTool).Assembly, typeof(PdfScrub).Assembly };
        var seen = new HashSet<MethodBase>();
        var queue = new Queue<(MethodBase Method, string Path)>();
        var implementations = filee.SelectMany(a => a.GetTypes()).Where(t => t is { IsClass: true, IsAbstract: false }).ToList();
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        void Enqueue(Type type, string path)
        {
            foreach (var m in type.GetMethods(all).Cast<MethodBase>().Concat(type.GetConstructors(all)))
                if (seen.Add(m))
                    queue.Enqueue((m, $"{path} → {m.Name}"));
            foreach (var nested in type.GetNestedTypes(all)) // lambdas, iterators and async state machines
                Enqueue(nested, path);
        }
        foreach (var root in Roots())
            Enqueue(root, root.Name);

        var problems = new List<string>();
        while (queue.Count > 0)
        {
            var (method, path) = queue.Dequeue();
            foreach (var member in Referenced(method))
            {
                if (IsForbidden(member))
                {
                    problems.Add($"{path} uses {NameOf(member)}");
                    continue;
                }
                // Follow calls into Filee's own code (the rest is the runtime and the image and PDF libraries); an
                // interface or virtual call to every Filee implementation of it (IOcrProvider.RecognizeAsync …).
                if (member is MethodBase callee && filee.Contains(callee.Module.Assembly) && path.Count(c => c == '→') < 12)
                {
                    if (seen.Add(callee))
                        queue.Enqueue((callee, $"{path} → {callee.DeclaringType?.Name}.{callee.Name}"));
                    if ((callee.IsVirtual || callee.IsAbstract) && callee.DeclaringType is { } declaring)
                    {
                        foreach (var type in implementations.Where(t => t != declaring && declaring.IsAssignableFrom(t)))
                            foreach (var impl in type.GetMethods(all).Where(m => m.Name == callee.Name || m.Name.EndsWith("." + callee.Name, StringComparison.Ordinal)))
                                if (seen.Add(impl))
                                    queue.Enqueue((impl, $"{path} → {type.Name}.{impl.Name}"));
                    }
                }
                if (member is MethodBase async && async.DeclaringType is { } owner && filee.Contains(owner.Assembly))
                    foreach (var nested in owner.GetNestedTypes(all).Where(n => n.Name.Contains(async.Name, StringComparison.Ordinal)))
                        Enqueue(nested, $"{path} → {owner.Name}.{async.Name}");
            }
        }
        Assert.True(seen.Count > 100, $"only {seen.Count} methods were looked at: the walk is broken");
        Assert.True(problems.Count == 0, string.Join("\n", problems.Distinct().Take(20)));
    }

    [Fact]
    public void The_check_finds_a_network_call()
    {
        // The same walk over code that does use HttpClient must complain, or the test above proves nothing.
        var method = typeof(Filee.Engines.Infrastructure.EngineInstaller).GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
            .Concat<MethodBase>(typeof(Filee.Engines.Infrastructure.EngineInstaller).GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance));
        Assert.Contains(method.SelectMany(Referenced), IsForbidden);
    }
}
