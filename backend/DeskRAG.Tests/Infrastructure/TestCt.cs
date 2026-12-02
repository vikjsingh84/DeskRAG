global using static DeskRAG.Tests.Infrastructure.TestCt;

namespace DeskRAG.Tests.Infrastructure;

public static class TestCt
{
    /// <summary>Cancelled when xUnit aborts the test run.</summary>
    public static CancellationToken Ct => TestContext.Current.CancellationToken;
}
