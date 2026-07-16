using Pwr.LanguageServer;

try
{
    return await LanguageServerHost.RunAsync(
        Console.OpenStandardInput(),
        Console.OpenStandardOutput(),
        Console.Error,
        CancellationToken.None);
}
catch (Exception exception)
{
    // stdout is reserved exclusively for LSP frames.
    await Console.Error.WriteLineAsync($"PWR language server stopped safely: {exception}");
    return 1;
}
