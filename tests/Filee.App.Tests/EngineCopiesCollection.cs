// The "Engine copies" collection definition, kept after EngineStatusTests went: tests that point the process-wide
// engine-copy state at a folder of their own still run one at a time under this name.

namespace Filee.App.Tests;

[CollectionDefinition("Engine copies", DisableParallelization = true)]
public sealed class EngineCopiesCollection;
