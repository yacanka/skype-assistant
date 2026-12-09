using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace SkypeAssistant
{
    internal static class LyncAssemblies
    {
        private static readonly Dictionary<string, Assembly> Loaded = new Dictionary<string, Assembly>();

        internal static Assembly Resolve(object sender, ResolveEventArgs args)
        {
            var name = new AssemblyName(args.Name);
            if (name.Name != "Microsoft.Lync.Model" && name.Name != "Microsoft.Office.Uc") return null;
            lock (Loaded)
            {
                Assembly assembly;
                if (!Loaded.TryGetValue(name.Name, out assembly))
                {
                    using (var stream = typeof(LyncAssemblies).Assembly.GetManifestResourceStream(name.Name + ".dll"))
                    {
                        if (stream == null) return null;
                        using (var reader = new BinaryReader(stream))
                            assembly = Assembly.Load(reader.ReadBytes(checked((int)stream.Length)));
                    }
                    Loaded.Add(name.Name, assembly);
                }
                return AssemblyName.ReferenceMatchesDefinition(name, assembly.GetName()) ? assembly : null;
            }
        }
    }
}
