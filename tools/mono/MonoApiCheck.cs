using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Mono.Cecil;
using Mono.Cecil.Cil;

// Resolve against the shipped profile only. Cecil's default resolver can otherwise
// silently satisfy a missing reference from the build machine's framework/GAC.
public sealed class MonoApiCheck : IAssemblyResolver
{
    readonly string managed;
    readonly Dictionary<string, AssemblyDefinition> loaded = new Dictionary<string, AssemblyDefinition>();
    readonly SortedSet<string> rows = new SortedSet<string>(StringComparer.Ordinal);
    int failures;

    public MonoApiCheck(string managed) { this.managed = managed; }

    public AssemblyDefinition Resolve(AssemblyNameReference name)
    {
        AssemblyDefinition assembly;
        if (!loaded.TryGetValue(name.Name, out assembly))
        {
            if (Path.GetFileName(name.Name) != name.Name) throw new AssemblyResolutionException(name);
            var file = Path.Combine(managed, name.Name + ".dll");
            if (!File.Exists(file)) throw new AssemblyResolutionException(name);
            assembly = AssemblyDefinition.ReadAssembly(file, new ReaderParameters { AssemblyResolver = this });
            loaded.Add(name.Name, assembly);
        }
        return assembly;
    }
    public AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters) { return Resolve(name); }
    public void Dispose() { foreach (var assembly in loaded.Values) assembly.Dispose(); }

    static bool Framework(TypeReference type)
    {
        string name = type.Scope.Name;
        return name == "mscorlib" || name == "netstandard" || name == "System" ||
            name.StartsWith("System.", StringComparison.Ordinal) || name.StartsWith("Microsoft.", StringComparison.Ordinal) ||
            name.StartsWith("Mono.", StringComparison.Ordinal);
    }

    // A throwing branch in a normal implementation is not a stub.
    static string Stub(MethodDefinition method)
    {
        if (!method.HasBody) return null; // runtime internal calls require an execution test
        string error = null;
        foreach (var ins in method.Body.Instructions)
        {
            if (ins.OpCode.Code == Code.Throw) return error;
            if (ins.OpCode.FlowControl == FlowControl.Return || ins.OpCode.FlowControl == FlowControl.Branch ||
                ins.OpCode.FlowControl == FlowControl.Cond_Branch) return null;
            if (ins.OpCode.Code != Code.Newobj) continue;
            var type = ((MethodReference)ins.Operand).DeclaringType.FullName;
            if (type == "System.NotImplementedException" || type == "System.PlatformNotSupportedException")
                error = type;
        }
        return null;
    }

    // The plugins obtain Assembly from loaded types. Unity Mono dispatches
    // these two virtual calls to RuntimeAssembly, not to the throwing base.
    static bool RuntimeOverride(MethodDefinition method)
    {
        if (!method.IsVirtual || method.DeclaringType.FullName != "System.Reflection.Assembly" ||
            (method.Name != "get_Location" && method.Name != "GetCustomAttributes")) return false;
        var runtime = method.Module.GetType("System.Reflection.RuntimeAssembly");
        return runtime != null && runtime.BaseType.FullName == method.DeclaringType.FullName &&
            runtime.Methods.Any(m => m.Name == method.Name && m.IsVirtual && !m.IsNewSlot &&
                m.ReturnType.FullName == method.ReturnType.FullName &&
                m.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(
                    method.Parameters.Select(p => p.ParameterType.FullName)) && m.HasBody && Stub(m) == null);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr LoadLibraryEx(string name, IntPtr file, uint flags);
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Ansi)]
    static extern IntPtr GetProcAddress(IntPtr handle, string name);
    [DllImport("kernel32.dll")]
    static extern bool FreeLibrary(IntPtr handle);

    static bool Export(PInvokeInfo import)
    {
        // Restrict native validation to Windows system DLLs used by the plugins.
        var name = import.Module.Name.ToLowerInvariant();
        if (name != "kernel32.dll" && name != "advapi32.dll") return false;
        var library = LoadLibraryEx(name, IntPtr.Zero, 0x800); // LOAD_LIBRARY_SEARCH_SYSTEM32
        if (library == IntPtr.Zero) return false;
        try
        {
            string suffix = import.IsNoMangle ? "" : import.IsCharSetUnicode ? "W" : "A";
            return GetProcAddress(library, import.EntryPoint + suffix) != IntPtr.Zero ||
                GetProcAddress(library, import.EntryPoint) != IntPtr.Zero;
        }
        finally { FreeLibrary(library); }
    }

    void Record(string plugin, string kind, string name, string error, string detail = "ok")
    {
        string row = plugin + "\t" + kind + "\t" + (error ?? detail) + "\t" + name;
        if (rows.Add(row) && error != null) { failures++; Console.WriteLine(row); }
    }

    public void Scan(string path)
    {
        using (var module = ModuleDefinition.ReadModule(path, new ReaderParameters { AssemblyResolver = this }))
        {
            string plugin = Path.GetFileName(path);
            foreach (var type in module.GetTypeReferences().Where(Framework))
            {
                try { Record(plugin, "type", type.FullName, type.Resolve() == null ? "missing" : null); }
                catch (AssemblyResolutionException) { Record(plugin, "type", type.FullName, "missing assembly"); }
            }
            foreach (var member in module.GetMemberReferences())
            {
                if (!Framework(member.DeclaringType)) continue;
                var method = member as MethodReference;
                string error, detail = "ok";
                try
                {
                    var definition = member.Resolve();
                    error = definition == null ? "missing" : method == null ? null : Stub((MethodDefinition)definition);
                    if (error != null && definition is MethodDefinition && RuntimeOverride((MethodDefinition)definition))
                    {
                        detail = "RuntimeAssembly override (base " + error + ")";
                        error = null;
                    }
                }
                catch (AssemblyResolutionException) { error = "missing assembly"; }
                Record(plugin, method == null ? "field" : "method", member.FullName, error, detail);
            }
            foreach (var method in module.GetTypes().SelectMany(t => t.Methods).Where(m => m.IsPInvokeImpl))
            {
                var import = method.PInvokeInfo;
                Record(plugin, "native", import.Module.Name + "!" + import.EntryPoint,
                    Export(import) ? null : "missing or unreviewed export");
            }
        }
    }

    public string[] Rows { get { return rows.ToArray(); } }
    public int Failures { get { return failures; } }
}
