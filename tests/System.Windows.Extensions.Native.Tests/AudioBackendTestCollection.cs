using Xunit;

namespace System.Windows.Extensions.Native.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AudioBackendTestCollection
{
    public const string Name = "AudioBackend";
}
