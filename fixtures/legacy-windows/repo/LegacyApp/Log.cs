using System;

namespace LegacyApp;

public static class Log
{
    public static void Write(string message) => Console.Error.Write(message);
}
