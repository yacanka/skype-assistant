using System.Reflection;

#if DEPLOYED
[assembly: AssemblyVersion("2.0.0.0")]
#else
[assembly: AssemblyVersion("1.0.0.0")]
#endif

public static class FakeDependency
{
    public static string Echo(string input)
    {
        return input;
    }
}
