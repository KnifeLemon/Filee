// The "AI policy" collection definition, kept after AiPolicyEngineTests went: tests that flip the process-wide
// AiPolicy.DisablesAi still run one at a time under this name.

namespace Filee.Engines.Tests;

[CollectionDefinition("AI policy", DisableParallelization = true)]
public class AiPolicyCollection;
