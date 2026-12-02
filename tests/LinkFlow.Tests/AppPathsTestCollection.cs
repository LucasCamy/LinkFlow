namespace LinkFlow.Tests;

/// <summary>
/// AppPaths is process-wide. Its temporary-directory tests must not overlap either each other or
/// unrelated readers of configuration/media/log paths. Other collections retain their normal parallelism.
/// </summary>
[CollectionDefinition(AppPathsTestCollection.Name, DisableParallelization = true)]
public sealed class AppPathsTestCollection
{
    public const string Name = "Process-wide AppPaths";
}
