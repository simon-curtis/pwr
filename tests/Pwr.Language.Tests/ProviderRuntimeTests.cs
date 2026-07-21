using Pwr.Language.Runtime;
using Pwr.Language.Runtime.Providers;

namespace Pwr.Language.Tests;

public sealed class ProviderRuntimeTests
{
    [Test]
    public async Task DefaultProvidersAndDrivesAreSessionLocal()
    {
        var first = new EvaluationSession();
        var second = new EvaluationSession();

        await Assert.That(first.Providers.GetProviders().Select(provider => provider.Name))
            .Contains("FileSystem").And.Contains("Environment").And.Contains("Variable")
            .And.Contains("Function").And.Contains("Alias").And.Contains("Registry")
            .And.Contains("Certificate");
        first.Providers.SetLocation("FileSystem::" + Path.GetTempPath(), literal: true);
        await Assert.That(first.Providers.GetLocation().ProviderPath)
            .IsNotEqualTo(second.Providers.GetLocation().ProviderPath);
        await Assert.That(Environment.CurrentDirectory).IsNotEqualTo(Path.GetTempPath());
    }

    [Test]
    public async Task FileSystemDriveConstrainsParentTraversalAndWildcards()
    {
        using var fixture = new TemporaryProviderRoot();
        File.WriteAllText(Path.Combine(fixture.Path, "one.txt"), "one");
        File.WriteAllText(Path.Combine(fixture.Path, "two.txt"), "two");
        File.WriteAllText(Path.Combine(fixture.Path, "literal[1].txt"), "brackets");
        var providers = fixture.CreateSession().Providers;

        await Assert.That(providers.ResolvePaths("T:/*.txt").Count).IsEqualTo(3);
        await Assert.That(providers.ResolvePaths("T:/literal[1].txt", literal: true).Count).IsEqualTo(1);
        var exception = Assert.Throws<ProviderException>(() => providers.ResolvePath("T:/../outside", allowNonexistent: true));
        await Assert.That(exception.Error.Id).IsEqualTo("PathOutsideDriveRoot");
    }

    [Test]
    public async Task FileSystemDriveRejectsSymlinkEscapeWhenSupported()
    {
        using var fixture = new TemporaryProviderRoot();
        var outside = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "pwr-provider-outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);
        try
        {
            var link = System.IO.Path.Combine(fixture.Path, "escape");
            try { Directory.CreateSymbolicLink(link, outside); }
            catch (UnauthorizedAccessException) { return; }
            catch (IOException) { return; }
            catch (PlatformNotSupportedException) { return; }
            var providers = fixture.CreateSession().Providers;

            var exception = Assert.Throws<ProviderException>(() => providers.ResolvePath("T:/escape", literal: true));
            await Assert.That(exception.Error.Id).IsEqualTo("PathOutsideDriveRoot");
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }
    }

    [Test]
    public async Task FileContentPropertiesUnicodeAndOrderedFailuresWork()
    {
        using var fixture = new TemporaryProviderRoot();
        var session = fixture.CreateSession();
        var path = "T:/日本語.txt";
        session.Providers.WriteContent(path, ["α", "β"]);

        await Assert.That(session.Providers.ReadContent(path).Cast<string>()).IsEquivalentTo(["α", "β"]);
        await Assert.That(session.Providers.GetProperties(path)["Length"]).IsNotNull();
        var results = session.Providers.GetItems([path, "T:/missing", path]);
        await Assert.That(results.Select(result => result.Succeeded)).IsEquivalentTo([true, false, true]);
        await Assert.That(results[0].Sequence).IsLessThan(results[1].Sequence);
        await Assert.That(results[1].Sequence).IsLessThan(results[2].Sequence);
        await Assert.That(results[1].Error!.Id).IsEqualTo("PathNotFound");
    }

    [Test]
    public async Task EnvironmentAndVariableProvidersReflectLiveState()
    {
        var session = new EvaluationSession();
        var environmentName = "PWR_PROVIDER_" + Guid.NewGuid().ToString("N");
        try
        {
            session.Providers.WriteContent($"Env:{environmentName}", ["live"]);
            session.SetVariableValue("answer", 42L);

            await Assert.That(Environment.GetEnvironmentVariable(environmentName)).IsEqualTo("live");
            await Assert.That(session.Providers.ReadContent("Variable:answer").Single()).IsEqualTo(42L);
        }
        finally
        {
            Environment.SetEnvironmentVariable(environmentName, null);
        }
    }

    [Test]
    public async Task DriveRemovalRejectsCurrentDriveAndCancellationStopsEnumeration()
    {
        using var fixture = new TemporaryProviderRoot();
        var providers = fixture.CreateSession().Providers;
        providers.SetLocation("T:/", literal: true);

        var exception = Assert.Throws<ProviderException>(() => providers.RemoveDrive("T"));
        await Assert.That(exception.Error.Id).IsEqualTo("DriveInUse");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => providers.GetChildren("T:/", cancellationToken: cancellation.Token));
    }

    [Test]
    public async Task NonFilesystemLocationsRetainProviderSyntax()
    {
        var session = new EvaluationSession();
        var location = session.Providers.SetLocation("Env:", literal: true);

        await Assert.That(location.DisplayPath).IsEqualTo("Env:");
        await Assert.That(session.Providers.GetNativeWorkingDirectory()).IsNull();
        await Assert.That(session.Providers.ResolvePath("Variable::LASTEXITCODE").Provider.Name)
            .IsEqualTo("Variable");
    }

    private sealed class TemporaryProviderRoot : IDisposable
    {
        public TemporaryProviderRoot()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pwr-provider-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public EvaluationSession CreateSession()
        {
            var session = new EvaluationSession();
            session.Providers.NewDrive("T", "FileSystem", Path, "Test root", Path);
            return session;
        }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
