using Pwr.Corpus;

try
{
    return CorpusRunner.Run(CorpusOptions.Parse(args));
}
catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"Corpus runner error: {exception.Message}");
    return 2;
}
