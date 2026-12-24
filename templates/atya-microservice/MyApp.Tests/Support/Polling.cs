namespace MyApp.Tests.Support;

/// <summary>Bounded polling for conditions that need real time to pass (hosted services). There is never a fixed sleep.</summary>
public static class Polling
{
    public static async Task UntilAsync(Func<bool> condition, string because, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(20));
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Timed out waiting for: " + because);
            }

            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }
}
