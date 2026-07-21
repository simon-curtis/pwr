namespace Pwr.Language.Runtime;

internal sealed class ScriptThrowException(object? value) : Exception(Format(value))
{
    public object? Value { get; } = value;

    public static string Format(object? value) => value switch
    {
        Exception exception => exception.Message,
        null => "Script terminated by throw.",
        _ => value.ToString() ?? "Script terminated by throw.",
    };
}
