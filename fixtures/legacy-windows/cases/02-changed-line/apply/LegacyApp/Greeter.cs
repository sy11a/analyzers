using Newtonsoft.Json;

namespace LegacyApp;

public sealed class Greeter
{
    private readonly string _name;

    public Greeter(string name) => _name = name;

    public string Greet() => JsonConvert.SerializeObject(_name);

    public int Twice(int value) => value * 2;
}
