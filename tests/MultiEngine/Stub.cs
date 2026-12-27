using System.Reflection;
public class Stub : DispatchProxy
{
    private Func<MethodInfo, object?[], object?> func = null!;
    public static T Make<T>(Func<MethodInfo, object?[], object?> f) where T : class
    {
        var result = Create<T, Stub>();
        ((Stub)(object)result).func = f;
        return result;
    }
    protected override object? Invoke(MethodInfo? method, object?[]? args) => func(method!, args!);
}
