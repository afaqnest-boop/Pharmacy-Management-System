namespace Pharmacy.Tests;

/// <summary>
/// For tests that race two database writers against short lock timeouts. Task.Run may have to wait seconds for a free
/// pool thread in a full parallel run, which fails the test before the race even starts.
/// </summary>
internal static class OwnThread
{
    public static Task Run(Action work) =>
        Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    public static Task<T> Run<T>(Func<T> work) =>
        Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
}
