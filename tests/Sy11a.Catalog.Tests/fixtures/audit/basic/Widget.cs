namespace AuditBasic;

public class Widget
{
    public int Describe() => 42;

#pragma warning disable CA1822
    public int Suppressed() => 7;
#pragma warning restore CA1822

    public static string Text() => @"first
second";

    public static string Show(object value) => value.ToString() ?? string.Empty;

    public static async Task<int> Load(Task<int> task)
    {
        return await task;
    }
}
